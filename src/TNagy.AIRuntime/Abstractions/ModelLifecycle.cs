namespace TNagy.AIRuntime;

/// <summary>A model that is currently loaded in memory by a platform server.</summary>
/// <param name="Name">Model name as the platform knows it.</param>
/// <param name="SizeBytes">Size of the model files.</param>
/// <param name="SizeVramBytes">Bytes held in GPU memory, when the platform reports it.</param>
/// <param name="ExpiresAt">When the platform unloads the model automatically, when it reports it.</param>
/// <param name="SystemMemoryBytes">Bytes of system memory the model uses (the server process or the non-GPU part), when known.</param>
public sealed record LoadedModelInfo(string Name, long SizeBytes, long? SizeVramBytes, DateTimeOffset? ExpiresAt, long? SystemMemoryBytes = null);

/// <summary>
/// Space of the volume that holds a platform's model files. <see cref="ModelBytes"/> is the size of the model files in the
/// directory; <see cref="PartialDownloadBytes"/> is the part of it that belongs to unfinished downloads.
/// </summary>
public sealed record StorageInfo(string Path, long TotalBytes, long FreeBytes, long ModelBytes = 0, long PartialDownloadBytes = 0);

/// <summary>System memory. <see cref="AvailableBytes"/> is null where the platform does not report it.</summary>
public sealed record SystemMemoryInfo(long TotalBytes, long? AvailableBytes);

/// <summary>
/// Optional capability of a platform: loading and unloading models in memory, checking disk space for model files,
/// and stopping or restarting the server. Implemented by the built-in Ollama and llama.cpp providers.
/// </summary>
public interface IModelLifecycle
{
    /// <summary>Lists the models that are loaded in memory right now.</summary>
    Task<IReadOnlyList<LoadedModelInfo>> ListLoadedModelsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads a model into memory so the first request does not pay the load time. Starts the server when needed.
    /// <paramref name="keepAlive"/> is how long the model stays loaded after the last request; null uses the platform default.
    /// Platforms that do not support it ignore the value.
    /// </summary>
    Task LoadModelAsync(string model, TimeSpan? keepAlive = null, CancellationToken cancellationToken = default);

    /// <summary>Unloads a model from memory. Does nothing when the model is not loaded.</summary>
    Task UnloadModelAsync(string model, CancellationToken cancellationToken = default);

    /// <summary>Reports disk space of the volume that holds model files, and how much the model files take.</summary>
    Task<StorageInfo> GetStorageInfoAsync(CancellationToken cancellationToken = default);

    /// <summary>Reports the system memory total and what is available, to judge whether a model fits.</summary>
    Task<SystemMemoryInfo> GetMemoryInfoAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops the server process this library started, which also unloads all models. Returns false when no such process is running.
    /// A server that was not started by this library is never stopped.
    /// </summary>
    Task<bool> StopAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops and starts the server this library started. Throws when the server is running but was started outside this library,
    /// because the library cannot restart it.
    /// </summary>
    Task RestartAsync(CancellationToken cancellationToken = default);
}
