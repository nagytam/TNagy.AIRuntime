namespace TNagy.AIGameEngine.Games;

/// <summary>
/// Nine men's morris. Nine pieces are placed, then moved along the lines; a side with three pieces may jump anywhere.
/// Closing a mill removes an opposing piece, one that is not in a mill unless all are. Removing is a step of its own.
/// </summary>
public sealed class NineMensMorrisGame : BoardGame
{
    private static readonly string[] Points =
    [
        "a7", "d7", "g7", "b6", "d6", "f6", "c5", "d5", "e5", "a4", "b4", "c4",
        "e4", "f4", "g4", "c3", "d3", "e3", "b2", "d2", "f2", "a1", "d1", "g1",
    ];

    private static readonly int[][] Mills = new[]
    {
        "a7 d7 g7", "b6 d6 f6", "c5 d5 e5", "a4 b4 c4", "e4 f4 g4", "c3 d3 e3", "b2 d2 f2", "a1 d1 g1",
        "a7 a4 a1", "b6 b4 b2", "c5 c4 c3", "d7 d6 d5", "d3 d2 d1", "e5 e4 e3", "f6 f4 f2", "g7 g4 g1",
    }.Select(line => line.Split(' ').Select(point => Array.IndexOf(Points, point)).ToArray()).ToArray();

    private const int QuietLimit = 100;

    private char[] _board = Enumerable.Repeat('.', 24).ToArray();
    private int[] _toPlace = [9, 9];
    private bool _removing;
    private int _quiet;
    private Dictionary<string, int> _seen = new(StringComparer.Ordinal);

    public override string Name => "Nine Men's Morris";

    public override string Rules =>
        "Nine men's morris. Each side places nine pieces, then moves one along a line to an empty neighbour; a side down to " +
        "three pieces may jump to any empty point. Three in a line is a mill and removes an opposing piece not in a mill " +
        "(any piece when all are in mills). A side with two pieces or no move loses.";

    public override string MoveFormat => "Write d2 to place, d2-d3 to move, or xg7 to remove the piece on g7 after a mill.";

    public override BoardView View => new(7, 7, BoardStyle.Points, Enumerable.Range(0, 49).Select(Cell).ToList());

    public override string Extra() =>
        $"W is White, B is Black, + an empty point. Pieces still to place: White {_toPlace[0]}, Black {_toPlace[1]}." +
        (_removing ? " You closed a mill: remove an opposing piece." : string.Empty);

    protected override IReadOnlyList<GameMove> GenerateMoves()
    {
        var mine = Piece(ToMove);
        if (_removing)
        {
            var theirs = Enumerable.Range(0, 24).Where(point => _board[point] == Piece(Other(ToMove))).ToList();
            var free = theirs.Where(point => !InMill(point)).ToList();
            return (free.Count > 0 ? free : theirs).Select(point => new GameMove("x" + Points[point], To: CellOf(point))).ToList();
        }

        var empty = Enumerable.Range(0, 24).Where(point => _board[point] == '.').ToList();
        if (_toPlace[(int)ToMove] > 0)
        {
            return empty.Select(point => new GameMove(Points[point], To: CellOf(point))).ToList();
        }

        var pieces = Enumerable.Range(0, 24).Where(point => _board[point] == mine).ToList();
        return pieces
            .SelectMany(from => empty
                .Where(to => pieces.Count == 3 || Adjacent(from, to))
                .Select(to => new GameMove($"{Points[from]}-{Points[to]}", CellOf(from), CellOf(to))))
            .ToList();
    }

    protected override void Apply(GameMove move)
    {
        if (_removing)
        {
            _board[PointOf(move.To)] = '.';
            _removing = false;
            _quiet = 0;
            _seen.Clear();
            ToMove = Other(ToMove);
            return;
        }

        if (move.From >= 0)
        {
            _board[PointOf(move.From)] = '.';
            _quiet++;
        }
        else
        {
            _toPlace[(int)ToMove]--;
        }

        var to = PointOf(move.To);
        _board[to] = Piece(ToMove);
        if (InMill(to) && _board.Contains(Piece(Other(ToMove))))
        {
            _removing = true;
            return;
        }

        ToMove = Other(ToMove);
        if (_toPlace[0] + _toPlace[1] == 0)
        {
            var key = new string(_board) + ToMove;
            _seen[key] = _seen.GetValueOrDefault(key) + 1;
        }
    }

    protected override Verdict? Judge()
    {
        if (_removing)
        {
            return null;
        }

        if (_toPlace[(int)ToMove] == 0 && _board.Count(piece => piece == Piece(ToMove)) < 3)
        {
            return Verdict.Win(Other(ToMove), "only two pieces left");
        }

        if (GenerateMoves().Count == 0)
        {
            return Verdict.Win(Other(ToMove), "no move left");
        }

        if (_quiet >= QuietLimit)
        {
            return Verdict.Draw("50 moves without a mill");
        }

        return _seen.GetValueOrDefault(new string(_board) + ToMove) >= 3 ? Verdict.Draw("threefold repetition") : null;
    }

    protected override void Detach()
    {
        _board = (char[])_board.Clone();
        _toPlace = (int[])_toPlace.Clone();
        _seen = new(_seen, StringComparer.Ordinal);
    }

    private static char Piece(Side side) => side == Side.First ? 'W' : 'B';

    private static int CellOf(int point) => (7 - (Points[point][1] - '0')) * 7 + (Points[point][0] - 'a');

    private static int PointOf(int cell) => Array.IndexOf(Points, Grid.Name(cell, 7, 7));

    private static bool Adjacent(int from, int to) =>
        Mills.Any(mill => Math.Abs(Array.IndexOf(mill, from) - Array.IndexOf(mill, to)) == 1 && mill.Contains(from) && mill.Contains(to));

    private bool InMill(int point) => Mills.Any(mill => mill.Contains(point) && mill.All(other => _board[other] == _board[point]));

    private BoardCell Cell(int cell)
    {
        var name = Grid.Name(cell, 7, 7);
        var point = Array.IndexOf(Points, name);
        if (point < 0)
        {
            return new(name, " ", string.Empty, null, string.Empty, false);
        }

        var stone = Grid.Stone(name, _board[point], 'W', 'B', "○", "●", "white piece", "black piece");
        return stone.Owner is null ? stone with { Code = "+" } : stone;
    }
}
