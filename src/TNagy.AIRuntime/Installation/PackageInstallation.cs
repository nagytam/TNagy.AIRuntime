using Microsoft.Extensions.Logging;
using TNagy.AIRuntime.Internal;

namespace TNagy.AIRuntime;

/// <summary>Installs a platform's executable with the first package manager that can do it.</summary>
internal static class PackageInstallation
{
    /// <param name="displayName">Name used in messages, for example "Ollama".</param>
    /// <param name="locate">Finds the executable after an install attempt. Null when it is still missing.</param>
    /// <param name="managers">Package managers in preference order.</param>
    /// <param name="packageIds">Package id per package manager name.</param>
    /// <param name="manualHint">Sentence that tells the user how to install by hand.</param>
    /// <param name="logger">Receives the progress and failures of each package manager.</param>
    /// <param name="cancellationToken">Cancels the install attempts.</param>
    public static async Task<InstallResult> InstallAsync(
        string displayName,
        Func<string?> locate,
        IReadOnlyList<IPackageManager> managers,
        IDictionary<string, string> packageIds,
        string manualHint,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var attempts = new List<string>();
        foreach (var manager in managers)
        {
            if (!manager.IsSupportedOnCurrentPlatform || !packageIds.TryGetValue(manager.Name, out var packageId))
            {
                continue;
            }

            if (!await manager.IsAvailableAsync(cancellationToken))
            {
                attempts.Add($"{manager.Name} is not available");
                continue;
            }

            logger.LogInformation("Installing {Package} with {Manager} ({PackageId})", displayName, manager.Name, packageId);
            ProcessResult result;
            try
            {
                result = await manager.InstallAsync(packageId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "{Manager} failed to start while installing {Package}", manager.Name, displayName);
                attempts.Add($"{manager.Name} failed to start: {ex.Message}");
                continue;
            }

            if (!result.Succeeded)
            {
                logger.LogWarning("{Manager} exited with code {ExitCode} while installing {Package}", manager.Name, result.ExitCode, displayName);
                attempts.Add($"{manager.Name} exited with code {result.ExitCode}: {Shorten(result.StandardError, result.StandardOutput)}");
                continue;
            }

            var installed = locate();
            if (installed is not null)
            {
                logger.LogInformation("Installed {Package} at {Path}", displayName, installed);
                return new InstallResult(true, manager.Name, $"Installed {displayName} with {manager.Name} ({packageId}).", installed);
            }

            attempts.Add($"{manager.Name} reported success but {displayName} was not found; open a new terminal or set the executable path explicitly");
        }

        var message = attempts.Count == 0
            ? $"No supported package manager is available on {PlatformInfo.OperatingSystemName}. {manualHint}"
            : $"Could not install {displayName}: " + string.Join("; ", attempts);
        logger.LogWarning("{Package} is not installed: {Message}", displayName, message);
        return new InstallResult(false, null, message, null);
    }

    private static string Shorten(string primary, string fallback)
    {
        var text = (string.IsNullOrWhiteSpace(primary) ? fallback : primary).Trim();
        return text.Length > 300 ? text[..300] + "…" : text;
    }
}
