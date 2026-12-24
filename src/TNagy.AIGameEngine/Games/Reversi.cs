namespace TNagy.AIGameEngine.Games;

/// <summary>Reversi (Othello). Black moves first. A side that cannot flip a disc passes; the most discs wins.</summary>
public sealed class ReversiGame : BoardGame
{
    private char[] _board = Setup();

    public override string Name => "Reversi";

    public override string Rules =>
        "Reversi (Othello) on 8 x 8. A disc must be placed so that it encloses a line of the opponent's discs, which flip. " +
        "A side with no such move passes. When neither side can move, the side with more discs wins. Corners are strong.";

    public override string MoveFormat => "Write a square such as d3, or pass when that is the only move.";

    public override string SideName(Side side) => side == Side.First ? "Black" : "White";

    public int Count(Side side) => _board.Count(disc => disc == Disc(side));

    public override BoardView View => new(8, 8, BoardStyle.Slots, Enumerable.Range(0, 64)
        .Select(cell => Grid.Stone(Grid.Name(cell, 8, 8), _board[cell], 'X', 'O', "●", "○", "black disc", "white disc"))
        .ToList());

    public override string Extra() => $"X is Black, O is White. Discs: Black {Count(Side.First)}, White {Count(Side.Second)}.";

    protected override IReadOnlyList<GameMove> GenerateMoves()
    {
        var moves = Placements(ToMove).Select(cell => new GameMove(Grid.Name(cell, 8, 8), To: cell)).ToList();
        return moves.Count > 0 ? moves : [new GameMove("pass")];
    }

    protected override void Apply(GameMove move)
    {
        if (move.To >= 0)
        {
            foreach (var cell in Flips(move.To, ToMove))
            {
                _board[cell] = Disc(ToMove);
            }

            _board[move.To] = Disc(ToMove);
        }

        ToMove = Other(ToMove);
    }

    protected override Verdict? Judge()
    {
        if (Placements(Side.First).Any() || Placements(Side.Second).Any())
        {
            return null;
        }

        int black = Count(Side.First), white = Count(Side.Second);
        var reason = $"Black {black}, White {white}";
        return black == white ? Verdict.Draw(reason) : Verdict.Win(black > white ? Side.First : Side.Second, reason);
    }

    protected override void Detach() => _board = (char[])_board.Clone();

    private static char Disc(Side side) => side == Side.First ? 'X' : 'O';

    private static char[] Setup()
    {
        var board = Enumerable.Repeat('.', 64).ToArray();
        board[27] = board[36] = 'O';
        board[28] = board[35] = 'X';
        return board;
    }

    private IEnumerable<int> Placements(Side side) =>
        Enumerable.Range(0, 64).Where(cell => _board[cell] == '.' && Flips(cell, side).Count > 0);

    private List<int> Flips(int cell, Side side)
    {
        var flips = new List<int>();
        foreach (var (x, y) in Grid.All)
        {
            var line = new List<int>();
            var next = Grid.Step(cell, x, y, 8, 8);
            while (next >= 0 && _board[next] == Disc(Other(side)))
            {
                line.Add(next);
                next = Grid.Step(next, x, y, 8, 8);
            }

            if (next >= 0 && _board[next] == Disc(side))
            {
                flips.AddRange(line);
            }
        }

        return flips;
    }
}
