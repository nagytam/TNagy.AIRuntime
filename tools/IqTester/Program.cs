using System.Text.Json;
using IqTester;
using TNagy.AIRuntime;
using TNagy.AIRuntime.Ollama;
using TNagy.AIRuntime.Benchmarks.Iq;

var options = CommandLine.Parse(args);
if (options is null)
{
    Console.Error.WriteLine(CommandLine.Usage);
    return 2;
}

using var runtime = LocalAIRuntime.CreateBuilder()
    .AddOllama(o =>
    {
        // A pinned release is downloaded from GitHub; otherwise the package manager (winget, apt or Homebrew) installs it.
        if (options.OllamaVersion is not null)
        {
            o.Download = new OllamaDownloadOptions(options.OllamaVersion);
        }

        // Downloaded models are kept in the cache folder. The library checks free disk space there before each pull.
        o.ModelsDirectory = options.CacheDir;
    })
    .AddLlamaCpp()
    .AddLlamafile()
    .AddMlxLm()
    .AddDockerModelRunner()
    .Build();

if (options.InstallOllama)
{
    try
    {
        // Installs Ollama when it is missing and starts its server. An Ollama that is already installed is used as it is.
        var ollama = await runtime.EnsureReadyAsync("ollama");
        var status = await ollama.GetStatusAsync();
        Console.WriteLine($"Ollama ready: installed={status.IsInstalled} running={status.IsRunning} version={status.Version ?? "unknown"}");
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine($"Ollama could not be installed or started: {exception.Message}");
        return 1;
    }
}

var ollamaProvider = runtime.GetProvider("ollama");

// Keeps the cache and Ollama's store in step with links: cached models become visible to Ollama, and models only in the store move into the cache.
var store = ModelStore.DefaultStore;
var sync = ModelStore.Sync(options.CacheDir, store, ConsoleLog.Line);
ConsoleLog.Line($"model store {store}: {sync.LinkedFromCache} linked from the cache, {sync.MovedToCache} moved into the cache, {sync.CopiedToCache} copied into the cache, {sync.BytesCopied / 1_000_000_000.0:0.0} GB copied");
foreach (var problem in sync.Problems)
{
    ConsoleLog.Line($"store problem: {problem}");
}
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};

if (options.ListAvailable)
{
    var available = await ollamaProvider.ListAvailableModelsAsync();
    Console.WriteLine($"{available.Count} models in the Ollama library:");
    foreach (var name in available)
    {
        Console.WriteLine($"  {name}");
    }

    return 0;
}

if (options.PullTestDelete)
{
    var installed = (await ollamaProvider.ListModelsAsync()).Select(model => model.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var requested = options.PullAll ? await ollamaProvider.ListAvailableModelsAsync() : options.PullNames;
    var work = new List<string>();
    var kept = 0;
    foreach (var name in requested.Distinct(StringComparer.Ordinal))
    {
        if (installed.Contains(name) || installed.Contains(name + ":latest"))
        {
            kept++;
        }
        else
        {
            work.Add(name);
        }
    }

    ConsoleLog.Line($"{work.Count} model(s) to pull, test and delete, up to {options.Parallel} at a time; {kept} installed model(s) kept.");
    var lifecycle = runtime.GetLifecycle("ollama");
    var cache = new CacheGuard(options.CacheDir, options.MaxCacheBytes);
    ConsoleLog.Line($"cache {cache.Directory}: {Gb(cache.Used())} of {Gb(cache.MaxBytes)} used");
    var run = new PullTestDeleteRun(ollamaProvider, lifecycle, options, options.OutputPath);
    await run.RunAsync(work, cancel.Token);
    Console.WriteLine($"\nResults written to {Path.GetFullPath(options.OutputPath)}");
    return 0;
}

if (options.PullAll || options.PullNames.Count > 0)
{
    // Downloads only, one model at a time. A model that cannot be pulled (for example one that needs a backend this machine lacks)
    // is recorded and the next one is pulled. Run the test afterwards on the models that were pulled.
    var names = options.PullAll ? await ollamaProvider.ListAvailableModelsAsync() : options.PullNames;
    var installedNow = (await ollamaProvider.ListModelsAsync()).Select(model => model.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var cache = new CacheGuard(options.CacheDir, options.MaxCacheBytes);
    var pulled = 0;
    var skipped = 0;
    var failedNames = new List<string>();
    foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
    {
        if (cancel.IsCancellationRequested)
        {
            break;
        }

        if (installedNow.Contains(name) || installedNow.Contains(name + ":latest"))
        {
            skipped++;
            continue;
        }

        var download = new DownloadProgress($"{ollamaProvider.DisplayName} | {name}");
        try
        {
            await foreach (var report in ollamaProvider.PullModelAsync(name, cancel.Token))
            {
                download.Report(report);
                if (cache.Used() > cache.MaxBytes)
                {
                    download.Finish();
                    Console.Error.WriteLine($"\nStopped: the model cache {options.CacheDir} reached its maximum of {Gb(cache.MaxBytes)}.");
                    return 1;
                }
            }

            download.Finish();
            pulled++;
            ConsoleLog.Line($"pulled {name}");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            download.Finish();
            Console.Error.WriteLine("\nStopped by the user. Models already pulled are kept.");
            return 1;
        }
        catch (InsufficientDiskSpaceException exception)
        {
            download.Finish();
            Console.Error.WriteLine($"\nStopped: not enough disk space for {name}. Needed {exception.RequiredBytes:N0} bytes, free {exception.FreeBytes:N0}.");
            return 1;
        }
        catch (Exception exception)
        {
            download.Finish();
            failedNames.Add(name);
            ConsoleLog.Line($"failed {name}: {exception.Message}");
        }
    }

    Console.WriteLine($"\nPulled {pulled} model(s); {skipped} skipped because already installed; {failedNames.Count} failed: {string.Join(", ", failedNames)}");
    return 0;
}

var models = new List<(ILocalModelProvider Provider, LocalModelInfo Model)>();
var unavailable = new List<string>();
foreach (var provider in runtime.Providers)
{
    var status = await provider.GetStatusAsync();
    if (!status.IsInstalled && !status.IsRunning)
    {
        continue;
    }

    try
    {
        foreach (var model in await provider.ListModelsAsync())
        {
            models.Add((provider, model));
        }
    }
    catch (Exception exception)
    {
        unavailable.Add($"{provider.DisplayName}: {exception.Message}");
    }
}

models = models
    .Where(entry => options.Models.Count == 0 || options.Models.Any(filter =>
        entry.Model.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
    .ToList();

Console.WriteLine($"{IqBank.Items.Count} questions, average estimated human accuracy {AverageHuman():P1} (score 100).");
Console.WriteLine($"Models found: {models.Count}");
foreach (var (provider, model) in models)
{
    Console.WriteLine($"  {provider.DisplayName,-8} {model.Name,-28} {model.ParameterSize,-8} {model.Quantization,-8} {model.SizeBytes / 1_000_000_000.0,6:0.0} GB");
}

foreach (var note in unavailable)
{
    Console.WriteLine($"Provider not listed: {note}");
}

if (options.ListOnly)
{
    return 0;
}

if (models.Count == 0)
{
    Console.Error.WriteLine("No model to test. Start a provider and pull a model first.");
    return 1;
}

var results = new List<IqModelResult>();
var total = Math.Min(options.Limit, IqBank.Items.Count);
foreach (var (provider, model) in models)
{
    if (cancel.IsCancellationRequested)
    {
        break;
    }

    Console.WriteLine($"\n{provider.DisplayName} {model.Name}");
    var progress = new ConsoleProgress($"{provider.DisplayName} | {model.Name}", total);
    IqModelResult result;
    try
    {
        result = await IqRunner.RunAsync(
            provider,
            model,
            options.QuestionTimeout,
            options.Limit,
            (_, correct) => progress.Report(correct),
            cancel.Token);
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
    {
        progress.Finish();
        break;
    }
    catch (Exception exception)
    {
        // One model that cannot run (for example one that needs a backend this machine lacks) is recorded and the run goes on.
        result = IqRunner.Failed(provider, model, TimeSpan.Zero, $"Could not run: {exception.Message}");
    }

    progress.Finish();
    results.Add(result);
    Console.WriteLine(result.Score is null
        ? $"  Could not be scored: {result.Note}"
        : $"  IQ {IqScore.Shown(result.Score)}  right {result.Correct} of {result.Total}  no clear letter {result.Total - result.Answered}  time {result.Took:hh\\:mm\\:ss}");

    try
    {
        await runtime.GetLifecycle(provider.Id).UnloadModelAsync(model.Name);
    }
    catch (Exception exception)
    {
        Console.WriteLine($"  Could not unload: {exception.Message}");
    }
}

var ranked = results.Where(result => result.Score is not null)
    .OrderByDescending(result => result.Score!.Iq)
    .ThenByDescending(result => result.Correct)
    .ToList();
var failed = results.Where(result => result.Score is null).ToList();

Console.WriteLine();
Console.WriteLine("Rank  IQ       Right    Model");
for (var rank = 0; rank < ranked.Count; rank++)
{
    var result = ranked[rank];
    Console.WriteLine($"{rank + 1,4}  {IqScore.Shown(result.Score!),-8} {result.Correct,3} of {result.Total,-4} {result.Provider} {result.Model}");
}

var document = new ResultFile(
    DateTimeOffset.Now,
    IqBank.Items.Count,
    IqAreas.Names,
    AverageHuman(),
    ranked,
    failed);
var json = JsonSerializer.Serialize(document, ResultJson.Options);
var outputPath = Path.GetFullPath(options.OutputPath);
Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
await File.WriteAllTextAsync(outputPath, json);
Console.WriteLine($"\nResults written to {outputPath}");
return 0;

static string Gb(long bytes) => $"{bytes / 1_000_000_000.0:0.0} GB";

static double AverageHuman() => IqBank.Items.Average(item => item.HumanAccuracy);
