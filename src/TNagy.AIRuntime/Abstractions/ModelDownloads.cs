namespace TNagy.AIRuntime;

/// <summary>Downloads several models from a provider's library.</summary>
public static class ModelDownloads
{
    /// <summary>
    /// Pulls every model in <paramref name="names"/> that is not already installed, one after another, reporting each model's
    /// progress. Null <paramref name="names"/> means every name the provider lists as available. The download stops at the first
    /// error, including <see cref="InsufficientDiskSpaceException"/>, so a full disk ends the run instead of failing each model.
    /// Each pull keeps the provider's own disk check, so no model is started when its download would not fit.
    /// </summary>
    public static async IAsyncEnumerable<ModelPullEvent> PullAllAsync(
        this ILocalModelProvider provider,
        IEnumerable<string>? names = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var wanted = names is null
            ? await provider.ListAvailableModelsAsync(cancellationToken)
            : names.ToList();
        var installed = (await provider.ListModelsAsync(cancellationToken))
            .Select(model => model.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var name in wanted)
        {
            if (installed.Contains(name) || installed.Contains(name + ":latest"))
            {
                yield return new ModelPullEvent(name, null, Skipped: true);
                continue;
            }

            await foreach (var progress in provider.PullModelAsync(name, cancellationToken))
            {
                yield return new ModelPullEvent(name, progress, Skipped: false);
            }

            installed.Add(name);
        }
    }
}

/// <summary>One step of <see cref="ModelDownloads.PullAllAsync"/>: a progress report for a model, or a skip when it is installed.</summary>
public sealed record ModelPullEvent(string Model, PullProgress? Progress, bool Skipped);
