using Microsoft.Extensions.AI;

namespace TNagy.AIRuntime;

/// <summary>
/// A local AI platform: it can be checked, installed, started, and used to manage and run models.
/// Model access goes through Microsoft.Extensions.AI (<see cref="IChatClient"/> and <see cref="IEmbeddingGenerator{TInput,TEmbedding}"/>).
/// Implement this interface to add another platform, for example a native Windows or macOS offering.
/// </summary>
public interface ILocalModelProvider
{
    /// <summary>Stable identifier, for example "ollama".</summary>
    string Id { get; }

    /// <summary>Human readable name, for example "Ollama".</summary>
    string DisplayName { get; }

    /// <summary>Reports whether the platform is installed and whether its server responds. Does not install or start anything.</summary>
    Task<ProviderStatus> GetStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>Installs the platform using the local package managers. Succeeds without action if it is already installed.</summary>
    Task<InstallResult> InstallAsync(CancellationToken cancellationToken = default);

    /// <summary>Makes sure the platform server is reachable, starting it when it is installed and auto-start is enabled.</summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>Lists the models the platform offers.</summary>
    Task<IReadOnlyList<LocalModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default);

    /// <summary>Downloads a model, reporting progress until completion. Platforms that cannot download models throw <see cref="LocalAIException"/>.</summary>
    IAsyncEnumerable<PullProgress> PullModelAsync(string model, CancellationToken cancellationToken = default);

    /// <summary>Removes a model from local storage.</summary>
    Task DeleteModelAsync(string model, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a chat client for a model, for chat completions and streaming. Tool calls are not run by the client: the
    /// application handles them. <paramref name="options"/> sets the reasoning effort, the retries and the fallback without tools.
    /// </summary>
    IChatClient CreateChatClient(string model, ChatClientOptions? options = null);

    /// <summary>Creates an embedding generator for a model.</summary>
    IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(string model);
}
