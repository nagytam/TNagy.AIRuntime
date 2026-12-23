using System.Text.Json;
using TNagy.AIRuntime;

using TNagy.AIRuntime.Benchmarks.Iq;

namespace IqTester;

/// <summary>
/// Pulls each model on its own, tests it and deletes it again, to test models that do not all fit on the disk at once. Up to
/// <see cref="CommandLine.Parallel"/> models run together. A new one starts only when the free disk and the free memory are at
/// least the configured minimums; when nothing else is running, it starts anyway and the pull's own disk check decides. Only
/// models pulled by this run are kept in the cache, and a model that cannot be pulled is recorded and skipped, not treated as fatal.
/// </summary>
internal sealed class PullTestDeleteRun(ILocalModelProvider provider, IModelLifecycle lifecycle, CommandLine options, string outputPath)
{
    private readonly object _gate = new();
    private readonly object _fileGate = new();
    private readonly List<IqModelResult> _results = [];
    private readonly CacheGuard _cache = new(options.CacheDir, options.MaxCacheBytes);
    private int _active;

    /// <summary>Runs the work list; returns when every started model has been tested and kept.</summary>
    public async Task RunAsync(IReadOnlyList<string> work, CancellationToken cancellationToken)
    {
        using var slots = new SemaphoreSlim(options.Parallel);
        var running = new List<Task>();
        try
        {
            foreach (var name in work)
            {
                await slots.WaitAsync(cancellationToken);
                if (!await WaitForRoomAsync(cancellationToken))
                {
                    break;
                }

                running.Add(TestOneAsync(name, cancellationToken).ContinueWith(_ => slots.Release(), TaskScheduler.Default));
            }
        }
        catch (OperationCanceledException)
        {
            ConsoleLog.Line("Stopping: no further models are started; models in progress are finished and kept.");
        }
        finally
        {
            await Task.WhenAll(running);
        }

        WriteResults();
    }

    /// <summary>Waits until a model may start. Returns false when the run must stop: the cache is full and nothing is running to free it.</summary>
    private async Task<bool> WaitForRoomAsync(CancellationToken cancellationToken)
    {
        var announced = false;
        while (true)
        {
            if (_cache.Full)
            {
                if (Volatile.Read(ref _active) == 0)
                {
                    ConsoleLog.Line($"stopping: the model cache {_cache.Directory} is full ({Format(_cache.Used())} of {Format(_cache.MaxBytes)}) and nothing is running");
                    return false;
                }

                if (!announced)
                {
                    ConsoleLog.Line($"waiting: the model cache is full ({Format(_cache.Used())} of {Format(_cache.MaxBytes)})");
                    announced = true;
                }

                await Task.Delay(TimeSpan.FromSeconds(20), cancellationToken);
                continue;
            }

            if (Volatile.Read(ref _active) == 0)
            {
                return true;
            }

            var storage = await lifecycle.GetStorageInfoAsync(cancellationToken);
            var memory = await lifecycle.GetMemoryInfoAsync(cancellationToken);
            var diskOk = storage.FreeBytes >= Gigabytes(options.MinFreeGb);
            var memoryOk = memory.AvailableBytes is not { } available || available >= Gigabytes(options.MinRamGb);
            if (diskOk && memoryOk)
            {
                return true;
            }

            if (!announced)
            {
                ConsoleLog.Line(
                    $"waiting for room: free disk {Format(storage.FreeBytes)} (need {options.MinFreeGb:0.#} GB), " +
                    $"free memory {Format(memory.AvailableBytes)} (need {options.MinRamGb:0.#} GB)");
                announced = true;
            }

            await Task.Delay(TimeSpan.FromSeconds(20), cancellationToken);
        }
    }

    private async Task TestOneAsync(string name, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _active);
        string? installedName = null;
        try
        {
            ConsoleLog.Line($"pull   {name}");
            var download = new DownloadProgress($"{provider.DisplayName} | {name}");
            using var pullCancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var overflow = false;
            await foreach (var report in provider.PullModelAsync(name, pullCancel.Token))
            {
                download.Report(report);
                if (_cache.Used() > _cache.MaxBytes)
                {
                    overflow = true;
                    break;
                }
            }

            download.Finish();
            if (overflow)
            {
                Record(Failed(name, $"the model cache would exceed its maximum of {Format(_cache.MaxBytes)}"));
                ConsoleLog.Line($"skip   {name}: the model cache is full");
                return;
            }

            var found = (await provider.ListModelsAsync(cancellationToken))
                .FirstOrDefault(model => model.Name == name || model.Name == name + ":latest");
            if (found is null)
            {
                Record(Failed(name, "pulled, but Ollama does not list it"));
                ConsoleLog.Line($"fail   {name}: pulled, but not listed");
                return;
            }

            installedName = found.Name;
            ConsoleLog.Line($"test   {found.Name}");
            var total = Math.Min(options.Limit, IqBank.Items.Count);
            var progress = new ConsoleProgress($"{provider.DisplayName} | {found.Name}", total);
            var result = await IqRunner.RunAsync(
                provider,
                found,
                options.QuestionTimeout,
                options.Limit,
                (_, correct) => progress.Report(correct),
                cancellationToken);
            progress.Finish();

            Record(result);
            ConsoleLog.Line(result.Score is null
                ? $"done   {found.Name}: not scored ({result.Note})"
                : $"done   {found.Name}: IQ {IqScore.Shown(result.Score)}, right {result.Correct} of {result.Total}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ConsoleLog.Line($"stop   {name}");
        }
        catch (InsufficientDiskSpaceException exception)
        {
            Record(Failed(name, $"not enough disk space to pull it (needs {Format(exception.RequiredBytes)}, free {Format(exception.FreeBytes)})"));
            ConsoleLog.Line($"skip   {name}: not enough disk space");
        }
        catch (Exception exception)
        {
            Record(Failed(name, exception.Message));
            ConsoleLog.Line($"fail   {name}: {exception.Message}");
        }
        finally
        {
            KeepInCache(name);
            Interlocked.Decrement(ref _active);
        }
    }

    /// <summary>
    /// Keeps what this run pulled: the model's files are copied into the cache and the Ollama store keeps links to the copies,
    /// so the model stays available and takes no space on the store's disk. A pull that failed has nothing to keep.
    /// </summary>
    private void KeepInCache(string name)
    {
        try
        {
            var result = ModelStore.Sync(options.CacheDir, ModelStore.DefaultStore, ConsoleLog.Line);
            foreach (var problem in result.Problems)
            {
                ConsoleLog.Line($"store problem: {problem}");
            }

            ConsoleLog.Line($"kept {name} in the cache, linked from the store");
        }
        catch (Exception exception)
        {
            ConsoleLog.Line($"could not keep {name} in the cache: {exception.Message}");
        }
    }

    private void Record(IqModelResult result)
    {
        lock (_gate)
        {
            _results.Add(result);
        }

        WriteResults();
    }

    private void WriteResults()
    {
        lock (_fileGate)
        {
            List<IqModelResult> snapshot;
            lock (_gate)
            {
                snapshot = _results.ToList();
            }

            var ranked = snapshot.Where(result => result.Score is not null)
                .OrderByDescending(result => result.Score!.Iq)
                .ThenByDescending(result => result.Correct)
                .ToList();
            var failed = snapshot.Where(result => result.Score is null).ToList();
            var document = new ResultFile(
                DateTimeOffset.Now,
                IqBank.Items.Count,
                IqAreas.Names,
                IqBank.Items.Average(item => item.HumanAccuracy),
                ranked,
                failed);

            var full = Path.GetFullPath(outputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, JsonSerializer.Serialize(document, ResultJson.Options));
        }
    }

    private IqModelResult Failed(string name, string note) =>
        new(provider.DisplayName, name, 0, null, null, null, 0, 0, 0, null, [], TimeSpan.Zero, note, []);

    private static long Gigabytes(double gb) => (long)(gb * 1_000_000_000);

    private static string Format(long? bytes) => bytes is { } value ? Format(value) : "unknown";

    private static string Format(long bytes) => $"{bytes / 1_000_000_000.0:0.0} GB";
}
