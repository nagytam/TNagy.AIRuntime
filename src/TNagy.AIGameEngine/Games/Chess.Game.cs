namespace TNagy.AIGameEngine.Games;

/// <summary>
/// Chess with castling, en passant and promotion. It ends by checkmate, stalemate, the fifty-move rule, threefold
/// repetition, insufficient material, or the move limit, which is adjudicated as a draw.
/// </summary>
public sealed class ChessGame : BoardGame
{
    /// <summary>The longest game in plies.</summary>
    public const int MoveLimitPlies = 300;

    private List<Position> _positions;
    private IReadOnlyList<ChessMove> _chessLegal;

    public ChessGame(Position? start = null)
    {
        _positions = [start ?? Position.Start];
        _chessLegal = Current.LegalMoves();
        ToMove = Current.WhiteToMove ? Side.First : Side.Second;
        Conclude();
    }

    public Position Current => _positions[^1];

    public override string Name => "Chess";

    public override string Rules =>
        "Standard FIDE chess, including castling, en passant and promotion. Checkmate wins; stalemate, the fifty-move rule, " +
        "threefold repetition and insufficient material draw.";

    public override string MoveFormat => "Write it in standard algebraic notation, for example e4, Nf3, O-O, exd5 or e8=Q.";

    /// <summary>The cell of the <see cref="View"/> that shows a square (0 is a1), and the other way round.</summary>
    public static int Flip(int square) => (7 - square / 8) * 8 + square % 8;

    public override BoardView View => new(8, 8, BoardStyle.Squares, Enumerable.Range(0, 64).Select(Cell).ToList());

    public override string Extra() =>
        $"FEN: {Current.ToFen()}\nMaterial (pawn 1, knight 3, bishop 3, rook 5, queen 9): White {Material(true)}, Black {Material(false)}.\n" +
        $"Captures you can make: {Captures()}";

    public override GameMove? ParseMove(string? text) =>
        LegalMoves.Count > 0 && ChessNotation.Parse(Current, text, _chessLegal) is { } move ? ToGameMove(move) : null;

    /// <summary>True when the side to move is in check.</summary>
    public bool InCheck => Current.IsInCheck(Current.WhiteToMove);

    protected override IReadOnlyList<GameMove> GenerateMoves() => _chessLegal.Select(ToGameMove).ToList();

    protected override void Apply(GameMove move)
    {
        var chess = new ChessMove(Flip(move.From), Flip(move.To), move.Promotion);
        _positions.Add(Current.Play(chess));
        _chessLegal = Current.LegalMoves();
        ToMove = Current.WhiteToMove ? Side.First : Side.Second;
    }

    protected override Verdict? Judge()
    {
        var position = Current;
        if (_chessLegal.Count == 0)
        {
            return position.IsInCheck(position.WhiteToMove)
                ? Verdict.Win(Other(ToMove), "checkmate")
                : Verdict.Draw("stalemate");
        }

        if (position.HalfmoveClock >= 100)
        {
            return Verdict.Draw("fifty-move rule");
        }

        if (InsufficientMaterial(position))
        {
            return Verdict.Draw("insufficient material");
        }

        var key = position.Key;
        if (_positions.Count(earlier => earlier.Key == key) >= 3)
        {
            return Verdict.Draw("threefold repetition");
        }

        return History.Count >= MoveLimitPlies ? Verdict.Draw("move limit") : null;
    }

    protected override void Detach() => _positions = [.. _positions];

    private GameMove ToGameMove(ChessMove move) =>
        new(ChessNotation.San(Current, move, _chessLegal), Flip(move.From), Flip(move.To), move.Promotion);

    private BoardCell Cell(int index)
    {
        var square = Flip(index);
        var piece = Current[square];
        var name = ChessMove.SquareName(square);
        if (piece == Position.Empty)
        {
            return new(name, ".", string.Empty, null, name);
        }

        var side = char.IsUpper(piece) ? Side.First : Side.Second;
        var kind = char.ToUpperInvariant(piece);
        var (symbol, word) = kind switch
        {
            'K' => (side == Side.First ? "♔" : "♚", "king"),
            'Q' => (side == Side.First ? "♕" : "♛", "queen"),
            'R' => (side == Side.First ? "♖" : "♜", "rook"),
            'B' => (side == Side.First ? "♗" : "♝", "bishop"),
            'N' => (side == Side.First ? "♘" : "♞", "knight"),
            _ => (side == Side.First ? "♙" : "♟", "pawn"),
        };
        return new(name, piece.ToString(), symbol, side, $"{name}, {(side == Side.First ? "white" : "black")} {word}");
    }

    private static int Value(char piece) => char.ToUpperInvariant(piece) switch
    {
        'P' => 1,
        'N' or 'B' => 3,
        'R' => 5,
        'Q' => 9,
        _ => 0,
    };

    private int Material(bool white) => Enumerable.Range(0, 64)
        .Select(square => Current[square])
        .Where(piece => piece != Position.Empty && char.IsUpper(piece) == white)
        .Sum(Value);

    /// <summary>The legal moves that take a piece, with the value taken, so the best captures stand out.</summary>
    private string Captures()
    {
        var captures = new List<string>();
        foreach (var move in _chessLegal)
        {
            var taken = Current[move.To];
            var enPassant = move.To == Current.EnPassant && taken == Position.Empty && char.ToUpperInvariant(Current[move.From]) == 'P';
            if (taken != Position.Empty || enPassant)
            {
                captures.Add($"{ChessNotation.San(Current, move, _chessLegal)} (takes {(enPassant ? 1 : Value(taken))})");
            }
        }

        return captures.Count == 0 ? "none" : string.Join(", ", captures);
    }

    private static bool InsufficientMaterial(Position position)
    {
        var pieces = new List<char>();
        for (var square = 0; square < 64; square++)
        {
            if (position[square] is var piece and not (Position.Empty or 'K' or 'k'))
            {
                pieces.Add(piece);
            }
        }

        return pieces.Count == 0 || (pieces.Count == 1 && pieces[0] is 'N' or 'B' or 'n' or 'b');
    }
}
