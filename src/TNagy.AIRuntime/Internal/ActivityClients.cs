using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace TNagy.AIRuntime.Internal;

/// <summary>
/// Chat client returned by the providers. Before each request it resolves the inner client (which makes sure the
/// server for the model is running) and it counts the request as activity for the idle monitor.
/// </summary>
internal sealed class ManagedChatClient(Func<CancellationToken, Task<IChatClient>> resolve, IdleMonitor? idle) : IChatClient
{
    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        using var activity = idle?.Begin();
        var inner = await resolve(cancellationToken);
        return await inner.GetResponseAsync(messages, options, cancellationToken);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var activity = idle?.Begin();
        var inner = await resolve(cancellationToken);
        await foreach (var update in inner.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
}

/// <summary>Embedding generator returned by the providers. Same behavior as <see cref="ManagedChatClient"/>.</summary>
internal sealed class ManagedEmbeddingGenerator(
    Func<CancellationToken, Task<IEmbeddingGenerator<string, Embedding<float>>>> resolve,
    IdleMonitor? idle)
    : IEmbeddingGenerator<string, Embedding<float>>
{
    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        using var activity = idle?.Begin();
        var inner = await resolve(cancellationToken);
        return await inner.GenerateAsync(values, options, cancellationToken);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
}
