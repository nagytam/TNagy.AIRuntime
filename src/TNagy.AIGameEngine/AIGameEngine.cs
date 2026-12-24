using System.Text;
using Microsoft.Extensions.AI;

namespace TNagy.AIGameEngine;

public sealed class AIGameEngineOptions
{
    /// <summary>How often the model is asked for one move before the engine gives up.</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>Passed to the model with every request.</summary>
    public ChatOptions? ChatOptions { get; init; }
}

/// <summary>
/// The outcome of asking for a move. <see cref="Move"/> is always one of the game's legal moves, or null when the model
/// named none in all its attempts.
/// </summary>
public sealed record AIMoveResult(GameMove? Move, int IllegalAttempts, IReadOnlyList<string> Replies)
{
    public bool Success => Move is not null;
}

/// <summary>
/// Describes a game's rules and current position to an AI model, asks for the next move and checks the answer against the
/// rules. An answer that is not a legal move is sent back with the legal moves. The engine never plays the move itself.
/// </summary>
public sealed class AIGameEngine
{
    private const int HistoryShown = 80;
    private readonly IChatClient _client;
    private readonly AIGameEngineOptions _options;

    public AIGameEngine(IChatClient client, AIGameEngineOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        _options = options ?? new AIGameEngineOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxAttempts, 1, nameof(options));
    }

    public async Task<AIMoveResult> NextMoveAsync(BoardGame game, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (game.LegalMoves.Count == 0)
        {
            throw new InvalidOperationException("The game is over.");
        }

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, SystemPrompt(game)),
            new(ChatRole.User, Question(game)),
        };
        var replies = new List<string>();
        var plies = game.History.Count;
        while (replies.Count < _options.MaxAttempts)
        {
            var response = await _client.GetResponseAsync(messages, _options.ChatOptions, cancellationToken).ConfigureAwait(false);
            if (game.History.Count != plies || game.Result != GameResult.Ongoing)
            {
                throw new InvalidOperationException("The game changed while the model was asked for a move.");
            }

            var reply = response.Text;
            var move = game.ParseMove(reply);
            if (move is not null)
            {
                var illegal = replies.Count;
                replies.Add(reply);
                return new AIMoveResult(move, illegal, replies);
            }

            replies.Add(reply);
            messages.Add(new ChatMessage(ChatRole.Assistant, reply));
            messages.Add(new ChatMessage(ChatRole.User, Retry(game, reply)));
        }

        return new AIMoveResult(null, replies.Count, replies);
    }

    /// <summary>The instructions: the game, its rules and the form of the answer.</summary>
    public static string SystemPrompt(BoardGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return $"You are a {game.Name} player in a tournament. Rules: {game.Rules} " +
            $"Reply with one legal move and nothing else. {game.MoveFormat} " +
            "The move must be one of the legal moves listed. Play for strength.";
    }

    /// <summary>The question for one move. It carries the whole position, so nothing is left for the model to remember.</summary>
    public static string Question(BoardGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return $"You play {game.SideName(game.ToMove)}.\n{game.Describe()}\n" +
            $"Moves so far: {Played(game)}\n" +
            $"Legal moves: {Legal(game)}\n" +
            "Your move:";
    }

    private static string Retry(BoardGame game, string reply)
    {
        var shown = reply.ReplaceLineEndings(" ").Trim();
        if (shown.Length > 80)
        {
            shown = string.Concat(shown.AsSpan(0, 80), "…");
        }

        return $"\"{shown}\" is not a legal move in this position. Reply with one move from the legal moves: {Legal(game)}.";
    }

    private static string Legal(BoardGame game) => string.Join(", ", game.LegalMoves.Select(move => move.Notation));

    private static string Played(BoardGame game)
    {
        if (game.History.Count == 0)
        {
            return "none";
        }

        var text = new StringBuilder(game.History.Count > HistoryShown ? "… " : string.Empty);
        Side? previous = null;
        foreach (var played in game.History.Skip(Math.Max(0, game.History.Count - HistoryShown)))
        {
            if (played.Side != previous)
            {
                text.Append(previous is null ? string.Empty : "; ").Append(game.SideName(played.Side)).Append(':');
                previous = played.Side;
            }

            text.Append(' ').Append(played.Notation);
        }

        return text.ToString();
    }
}
