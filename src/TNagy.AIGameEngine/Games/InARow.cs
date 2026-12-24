namespace TNagy.AIGameEngine.Games;

/// <summary>A game won by lining up stones of one side.</summary>
public abstract class InARowGame : BoardGame
{
    private protected char[] Board;
    private bool _won;

    private protected InARowGame(int width, int height, int length)
    {
        Width = width;
        Height = height;
        Length = length;
        Board = Enumerable.Repeat('.', width * height).ToArray();
    }

    private protected int Width { get; }

    private protected int Height { get; }

    private protected int Length { get; }

    protected override void Apply(GameMove move)
    {
        var stone = ToMove == Side.First ? 'X' : 'O';
        Board[move.To] = stone;
        _won = new (int X, int Y)[] { (1, 0), (0, 1), (1, 1), (1, -1) }
            .Any(step => 1 + Run(move.To, step.X, step.Y, stone) + Run(move.To, -step.X, -step.Y, stone) >= Length);
        ToMove = Other(ToMove);
    }

    protected override Verdict? Judge()
    {
        if (_won)
        {
            return Verdict.Win(Other(ToMove), $"{Length} in a row");
        }

        return Board.Contains('.') ? null : Verdict.Draw("the board is full");
    }

    protected override void Detach() => Board = (char[])Board.Clone();

    private int Run(int cell, int x, int y, char stone)
    {
        var count = 0;
        for (var next = Grid.Step(cell, x, y, Width, Height); next >= 0 && Board[next] == stone; next = Grid.Step(next, x, y, Width, Height))
        {
            count++;
        }

        return count;
    }
}

/// <summary>Freestyle gomoku on 15 × 15: five or more in a row wins.</summary>
public sealed class GomokuGame() : InARowGame(15, 15, 5)
{
    public override string Name => "Gomoku";

    public override string Rules => "Freestyle gomoku on 15 x 15. Sides place one stone in turn; five or more in a row wins.";

    public override string MoveFormat => "Write an empty point such as h8 (columns a to o, rows 1 to 15 from the bottom).";

    public override string SideName(Side side) => side == Side.First ? "Black" : "White";

    public override BoardView View => new(Width, Height, BoardStyle.Points, Enumerable.Range(0, Board.Length)
        .Select(cell => Grid.Stone(Grid.Name(cell, Width, Height), Board[cell], 'X', 'O', "●", "○", "black stone", "white stone"))
        .ToList());

    public override string Extra() => "X is Black, O is White.";

    protected override IReadOnlyList<GameMove> GenerateMoves() => Enumerable.Range(0, Board.Length)
        .Where(cell => Board[cell] == '.')
        .Select(cell => new GameMove(Grid.Name(cell, Width, Height), To: cell))
        .ToList();
}

/// <summary>Connect Four on 7 columns and 6 rows.</summary>
public sealed class ConnectFourGame() : InARowGame(7, 6, 4)
{
    public override string Name => "Connect Four";

    public override string Rules => "Connect Four on 7 columns and 6 rows. A disc falls to the lowest free place; four in a row wins.";

    public override string MoveFormat => "Write the column number, 1 to 7.";

    public override string SideName(Side side) => side == Side.First ? "Red" : "Yellow";

    public override BoardView View => new(Width, Height, BoardStyle.Slots, Enumerable.Range(0, Board.Length)
        .Select(cell => Grid.Stone(Grid.Name(cell, Width, Height), Board[cell], 'X', 'O', "●", "●", "red disc", "yellow disc"))
        .ToList());

    public override string Extra() => "X is Red, O is Yellow. Columns are numbered 1 to 7 from the left.";

    protected override IReadOnlyList<GameMove> GenerateMoves()
    {
        var moves = new List<GameMove>();
        for (var column = 0; column < Width; column++)
        {
            for (var row = Height - 1; row >= 0; row--)
            {
                if (Board[row * Width + column] == '.')
                {
                    moves.Add(new GameMove($"{column + 1}", To: row * Width + column));
                    break;
                }
            }
        }

        return moves;
    }
}
