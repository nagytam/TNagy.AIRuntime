using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace TNagy.AIRuntime.MlxLm;

/// <summary>
/// Removes chat-template control tokens such as <c>&lt;|im_end|&gt;</c> from the text that mlx_lm.server returns. The server
/// passes the tokenizer's special tokens through as text, so without this they reach the caller.
/// </summary>
internal sealed class SpecialTokenChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    /// <summary>A control token: an angle bracket, a pipe, a name, a pipe and a closing angle bracket.</summary>
    private static readonly Regex ControlToken = new(@"<\|[A-Za-z0-9_]+\|>", RegexOptions.CultureInvariant);

    /// <summary>The longest control token we would hold back while a streamed one is still arriving.</summary>
    private const int MaxHeldLength = 64;

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        foreach (var message in response.Messages)
        {
            foreach (var text in message.Contents.OfType<TextContent>())
            {
                text.Text = Clean(text.Text);
            }
        }

        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // A control token can arrive split across updates, so the tail that might still become one is held back.
        var held = new StringBuilder();
        ChatResponseUpdate? last = null;

        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            last = update;
            var texts = update.Contents.OfType<TextContent>().ToList();
            if (texts.Count == 0)
            {
                yield return update;
                continue;
            }

            held.Append(string.Concat(texts.Select(t => t.Text)));
            var emit = TakeReady(held);
            texts[0].Text = emit;
            for (int i = 1; i < texts.Count; i++)
            {
                texts[i].Text = string.Empty;
            }

            yield return update;
        }

        if (held.Length > 0)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, Clean(held.ToString()))
            {
                ResponseId = last?.ResponseId,
                MessageId = last?.MessageId,
                ModelId = last?.ModelId,
            };
        }
    }

    /// <summary>Removes complete control tokens and returns the text that can be sent now. Keeps a possible token prefix in <paramref name="held"/>.</summary>
    private static string TakeReady(StringBuilder held)
    {
        var cleaned = Clean(held.ToString());
        held.Clear();

        int cut = cleaned.Length;
        int open = cleaned.LastIndexOf('<');
        if (open >= 0 && cleaned.Length - open <= MaxHeldLength && cleaned.IndexOf('>', open) < 0)
        {
            cut = open;
        }

        held.Append(cleaned, cut, cleaned.Length - cut);
        return cleaned[..cut];
    }

    private static string Clean(string text) => ControlToken.Replace(text, string.Empty);
}
