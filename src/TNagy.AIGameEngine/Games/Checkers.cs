namespace TNagy.AIGameEngine.Games;

/// <summary>
/// English draughts (American checkers). Black moves first, captures are compulsory, a jump that can continue must, and a
/// man that is crowned ends its turn. Squares are numbered 1 to 32 as usual. A multiple jump is played one jump at a time.
/// </summary>
public sealed class CheckersGame : BoardGame
{
    private const int QuietLimit = 80;
    private const int MoveLimitPlies = 300;

    private char[] _board = Setup();
    private int _jumping = -1;
    private int _quiet;
    private Dictionary<string, int> _seen = new(StringComparer.Ordinal);

    public override string Name => "Checkers";

    public override string Rules =>
        "English draughts on the dark squares, numbered 1 to 32 from Black's side. Men move and capture diagonally forward, " +
        "kings both ways, one square at a time. Capturing is compulsory and a jump that can continue must. A side with no " +
        "move loses. 40 moves each without a capture or a man moving, or a threefold repetition, draw.";

    public override string MoveFormat => "Write from-to, such as 11-15, or fromxto for a capture, such as 15x22.";

    public override string SideName(Side side) => side == Side.First ? "Black" : "Red";

    public override BoardView View => new(8, 8, BoardStyle.Squares, Enumerable.Range(0, 64).Select(Cell).ToList());

    public override string Extra() => "b is a Black man, B a Black king, r a Red man, R a Red king.";

    protected override IReadOnlyList<GameMove> GenerateMoves()
    {
        var jumps = new List<GameMove>();
        var steps = new List<GameMove>();
        for (var cell = 0; cell < 64; cell++)
        {
            if (!Owns(cell, ToMove) || (_jumping >= 0 && cell != _jumping))
            {
                continue;
            }

            foreach (var (x, y) in Directions(_board[cell]))
            {
                var next = Grid.Step(cell, x, y, 8, 8);
                if (next < 0)
                {
                    continue;
                }

                if (_board[next] == '.')
                {
                    steps.Add(new GameMove($"{Number(cell)}-{Number(next)}", cell, next));
                }
                else if (Owns(next, Other(ToMove)) && Grid.Step(next, x, y, 8, 8) is var land and >= 0 && _board[land] == '.')
                {
                    jumps.Add(new GameMove($"{Number(cell)}x{Number(land)}", cell, land));
                }
            }
        }

        return jumps.Count > 0 ? jumps : steps;
    }

    protected override void Apply(GameMove move)
    {
        var piece = _board[move.From];
        var man = char.IsLower(piece);
        var jump = Math.Abs(move.From / 8 - move.To / 8) == 2;
        _board[move.From] = '.';
        _board[move.To] = piece;
        if (jump)
        {
            _board[(move.From + move.To) / 2] = '.';
        }

        var crowned = man && move.To / 8 == (ToMove == Side.First ? 7 : 0);
        if (crowned)
        {
            _board[move.To] = char.ToUpperInvariant(piece);
        }

        _quiet = jump || man ? 0 : _quiet + 1;
        if (jump && !crowned && CanJump(move.To))
        {
            _jumping = move.To;
            return;
        }

        _jumping = -1;
        ToMove = Other(ToMove);
        var key = new string(_board) + ToMove;
        _seen[key] = _seen.GetValueOrDefault(key) + 1;
    }

    protected override Verdict? Judge()
    {
        if (LegalMovesNow().Count == 0)
        {
            return Verdict.Win(Other(ToMove), "no move left");
        }

        if (_quiet >= QuietLimit)
        {
            return Verdict.Draw("40 moves without progress");
        }

        if (_jumping < 0 && _seen.GetValueOrDefault(new string(_board) + ToMove) >= 3)
        {
            return Verdict.Draw("threefold repetition");
        }

        return History.Count >= MoveLimitPlies ? Verdict.Draw("move limit") : null;
    }

    protected override void Detach()
    {
        _board = (char[])_board.Clone();
        _seen = new(_seen, StringComparer.Ordinal);
    }

    private IReadOnlyList<GameMove> LegalMovesNow() => GenerateMoves();

    private bool CanJump(int cell) => Directions(_board[cell]).Any(step =>
    {
        var next = Grid.Step(cell, step.X, step.Y, 8, 8);
        return next >= 0 && Owns(next, Other(ToMove)) && Grid.Step(next, step.X, step.Y, 8, 8) is var land and >= 0 && _board[land] == '.';
    });

    private bool Owns(int cell, Side side) => char.ToLowerInvariant(_board[cell]) == (side == Side.First ? 'b' : 'r');

    private static IEnumerable<(int X, int Y)> Directions(char piece) => piece switch
    {
        'b' => [(-1, 1), (1, 1)],
        'r' => [(-1, -1), (1, -1)],
        _ => Grid.Diagonal,
    };

    private static bool Dark(int cell) => (cell / 8 + cell % 8) % 2 == 1;

    private static int Number(int cell) => cell / 2 + 1;

    private static char[] Setup() => Enumerable.Range(0, 64)
        .Select(cell => !Dark(cell) ? '.' : cell < 24 ? 'b' : cell >= 40 ? 'r' : '.')
        .ToArray();

    private BoardCell Cell(int cell)
    {
        var name = Dark(cell) ? Number(cell).ToString() : $"-{cell}";
        var piece = _board[cell];
        if (piece == '.')
        {
            return new(name, ".", string.Empty, null, Dark(cell) ? $"square {name}" : "light square", Dark(cell));
        }

        var side = char.ToLowerInvariant(piece) == 'b' ? Side.First : Side.Second;
        var king = char.IsUpper(piece);
        return new(name, piece.ToString(), king ? "♛" : "●", side, $"square {name}, {SideName(side)} {(king ? "king" : "man")}");
    }
}
