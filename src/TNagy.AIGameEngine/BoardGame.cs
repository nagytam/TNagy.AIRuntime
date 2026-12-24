using System.Text;

namespace TNagy.AIGameEngine;

/// <summary>One of the two players. <see cref="First"/> moves first; what it is called depends on the game.</summary>
public enum Side
{
    First,
    Second,
}

public enum GameResult
{
    Ongoing,
    FirstWon,
    SecondWon,
    Draw,
}

/// <summary>
/// One step of a turn. <see cref="Notation"/> names it and is unique among the legal moves. <see cref="From"/> and
/// <see cref="To"/> are cells of the <see cref="BoardView"/>, or -1 when the step does not start or end on the board
/// (a placement, a drop, a pass, a bearing off). <see cref="Promotion"/> is the piece a pawn or a shogi piece becomes.
/// </summary>
public readonly record struct GameMove(string Notation, int From = -1, int To = -1, char Promotion = '\0')
{
    public override string ToString() => Notation;
}

/// <summary>A move that was played and the side that played it. A turn may consist of several steps of one side.</summary>
public sealed record PlayedMove(Side Side, string Notation, GameMove Move);

/// <summary>How a board is meant to be drawn.</summary>
public enum BoardStyle
{
    /// <summary>Chequered squares, pieces on the squares.</summary>
    Squares,

    /// <summary>Pieces on the crossings of lines.</summary>
    Points,

    /// <summary>A plain grid of holes, or lanes.</summary>
    Slots,
}

/// <summary>One cell of a board. <see cref="Text"/> is what to draw; <see cref="Code"/> is what a text diagram shows.</summary>
public sealed record BoardCell(string Name, string Code, string Text, Side? Owner, string Description, bool Playable = true);

/// <summary>A board as rows of cells, the top row first. Cell numbers in <see cref="GameMove"/> index <see cref="Cells"/>.</summary>
public sealed record BoardView(int Width, int Height, BoardStyle Style, IReadOnlyList<BoardCell> Cells);

/// <summary>The end of a game and why.</summary>
public readonly record struct Verdict(GameResult Result, string Reason)
{
    public static Verdict Win(Side winner, string reason) => new(winner == Side.First ? GameResult.FirstWon : GameResult.SecondWon, reason);

    public static Verdict Draw(string reason) => new(GameResult.Draw, reason);
}

/// <summary>
/// A game in progress: the rules, the position, the moves played and the result. Only a legal move can be played, so a
/// game never holds an illegal position. Derive from it to add a game.
/// </summary>
public abstract class BoardGame
{
    private List<PlayedMove> _history = [];
    private IReadOnlyList<GameMove>? _legal;

    /// <summary>The name of the game, such as Chess.</summary>
    public abstract string Name { get; }

    /// <summary>The rules in a few sentences, as they are told to an AI model.</summary>
    public abstract string Rules { get; }

    /// <summary>How a move is written, with an example.</summary>
    public abstract string MoveFormat { get; }

    public virtual string SideName(Side side) => side == Side.First ? "White" : "Black";

    public Side ToMove { get; protected set; } = Side.First;

    public GameResult Result { get; private set; }

    /// <summary>Why the game ended, or empty while it runs.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>The side that forfeited, or null when none did.</summary>
    public Side? Forfeited { get; private set; }

    public IReadOnlyList<PlayedMove> History => _history;

    /// <summary>The moves the side to move may play. Empty once the game is over.</summary>
    public IReadOnlyList<GameMove> LegalMoves => Result != GameResult.Ongoing ? [] : _legal ??= GenerateMoves();

    public abstract BoardView View { get; }

    protected static Side Other(Side side) => side == Side.First ? Side.Second : Side.First;

    /// <summary>Plays a legal move and returns its notation.</summary>
    public string Play(GameMove move)
    {
        if (Result != GameResult.Ongoing)
        {
            throw new InvalidOperationException("The game is over.");
        }

        if (!LegalMoves.Contains(move))
        {
            throw new ArgumentException($"{move.Notation} is not a legal move in this position.", nameof(move));
        }

        var side = ToMove;
        var notation = Notate(move);
        Apply(move);
        _history.Add(new PlayedMove(side, notation, move));
        _legal = null;
        Conclude();
        return notation;
    }

    /// <summary>Ends the game when the position is decided. A game that starts from a given position calls it too.</summary>
    protected void Conclude()
    {
        if (Judge() is { } verdict)
        {
            Result = verdict.Result;
            Reason = verdict.Reason;
            _legal = null;
        }
    }

    /// <summary>Plays the legal move a text names, or throws.</summary>
    public string Play(string text) =>
        Play(ParseMove(text) ?? throw new ArgumentException($"{text} is not a legal move in this position.", nameof(text)));

    /// <summary>Ends the game because a side could not play a legal move, or gave up.</summary>
    public void Forfeit(Side side, string reason)
    {
        if (Result != GameResult.Ongoing)
        {
            throw new InvalidOperationException("The game is over.");
        }

        var verdict = Verdict.Win(Other(side), reason);
        Result = verdict.Result;
        Reason = verdict.Reason;
        Forfeited = side;
    }

    /// <summary>
    /// The legal move a reply names, or null. The whole text is tried first, then each word of it in order, so a reply
    /// such as "I play D4." is understood. Nothing but a legal move is ever returned.
    /// </summary>
    public virtual GameMove? ParseMove(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var keys = new Dictionary<string, GameMove?>(StringComparer.Ordinal);
        foreach (var move in LegalMoves)
        {
            var exact = Key(move.Notation);
            keys[exact] = move;

            // The separator may be left out when that still names one move only.
            var loose = exact.Replace("-", string.Empty, StringComparison.Ordinal);
            if (loose != exact)
            {
                keys[loose] = keys.TryGetValue(loose, out var other) && other != move ? null : move;
            }
        }

        if (keys.TryGetValue(Key(text), out var whole) && whole is not null)
        {
            return whole;
        }

        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (keys.TryGetValue(Key(word), out var found) && found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static string Key(string text) =>
        text.Trim().Trim('.', ',', ';', ':', '!', '?', '"', '\'', '`', '(', ')', '[', ']').ToLowerInvariant();

    /// <summary>The position as text: whose turn it is, the board and anything beside the board.</summary>
    public virtual string Describe()
    {
        var view = View;
        var width = view.Cells.Max(cell => cell.Code.Length);
        var text = new StringBuilder();
        text.Append(SideName(ToMove)).Append(" to move.\n");
        for (var row = 0; row < view.Height; row++)
        {
            var cells = view.Cells.Skip(row * view.Width).Take(view.Width).ToList();
            var label = cells.FirstOrDefault(cell => cell.Playable)?.Name ?? string.Empty;
            text.Append(string.Join(' ', cells.Select(cell => cell.Code.PadRight(width)))).Append("   row of ").Append(label).Append('\n');
        }

        text.Append("Cell names, row by row: ");
        text.Append(string.Join(" | ", view.Cells.Chunk(view.Width).Select(row => string.Join(' ', row.Select(cell => cell.Playable ? cell.Name : "-")))));
        var side = Extra();
        return side.Length == 0 ? text.ToString() : text.Append('\n').Append(side).ToString();
    }

    /// <summary>What a player must know beside the board, such as dice or pieces in hand.</summary>
    public virtual string Extra() => string.Empty;

    /// <summary>An independent copy, so a move can be tried without changing this game.</summary>
    public BoardGame Clone()
    {
        var copy = (BoardGame)MemberwiseClone();
        copy._history = [.. _history];
        copy.Detach();
        return copy;
    }

    /// <summary>Copies the mutable state of a clone, so it shares nothing with the original.</summary>
    protected abstract void Detach();

    protected abstract IReadOnlyList<GameMove> GenerateMoves();

    /// <summary>Changes the position by a legal move and sets who moves next.</summary>
    protected abstract void Apply(GameMove move);

    /// <summary>The verdict after the last move, or null while the game goes on.</summary>
    protected abstract Verdict? Judge();

    /// <summary>The notation a move is recorded with, computed before it is applied.</summary>
    protected virtual string Notate(GameMove move) => move.Notation;
}
