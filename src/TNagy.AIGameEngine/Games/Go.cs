using System.Globalization;

namespace TNagy.AIGameEngine.Games;

/// <summary>
/// Go on a 9 × 9 board. Black moves first. A group without liberties is removed. A move may not be suicide and may not
/// recreate an earlier position (superko). Two passes or the move limit end the game, scored by area with komi.
/// </summary>
public sealed class GoGame : BoardGame
{
    public const int Size = 9;
    public const double Komi = 7.5;
    public const int MoveLimitPlies = 200;

    private const string Columns = "ABCDEFGHI";
    private const char Empty = '.';
    private const char Black = 'X';
    private const char White = 'O';

    private char[] _board = Enumerable.Repeat(Empty, Size * Size).ToArray();
    private HashSet<string> _seen;
    private int _passes;

    public GoGame() => _seen = new(StringComparer.Ordinal) { new string(_board) };

    public override string Name => "Go";

    public override string Rules =>
        "Go on a 9 x 9 board, area scoring with 7.5 komi for White. A group without liberties is captured. Suicide and " +
        "repeating an earlier position are forbidden. Two passes in a row end the game. Pass only when the game is settled.";

    public override string MoveFormat => "Write a point such as D4 (columns A to I from the left, rows 1 to 9 from the bottom), or pass.";

    public override string SideName(Side side) => side == Side.First ? "Black" : "White";

    /// <summary>The stones each side has captured.</summary>
    public int BlackCaptures { get; private set; }

    public int WhiteCaptures { get; private set; }

    public override BoardView View => new(Size, Size, BoardStyle.Points, Enumerable.Range(0, Size * Size)
        .Select(cell => Grid.Stone(PointName(cell), _board[cell], Black, White, "●", "○", "black stone", "white stone"))
        .ToList());

    public override string Extra() => $"X is a Black stone, O a White stone. Stones captured: Black has taken {BlackCaptures}, White has taken {WhiteCaptures}.";

    protected override IReadOnlyList<GameMove> GenerateMoves()
    {
        var legal = new List<GameMove>();
        for (var cell = 0; cell < _board.Length; cell++)
        {
            if (_board[cell] == Empty && TryPlace(cell, out var after, out _) && !_seen.Contains(new string(after)))
            {
                legal.Add(new GameMove(PointName(cell), To: cell));
            }
        }

        legal.Add(new GameMove("pass"));
        return legal;
    }

    protected override void Apply(GameMove move)
    {
        if (move.To < 0)
        {
            _passes++;
        }
        else
        {
            _passes = 0;
            TryPlace(move.To, out var after, out var captured);
            _board = after;
            _seen.Add(new string(after));
            if (ToMove == Side.First)
            {
                BlackCaptures += captured;
            }
            else
            {
                WhiteCaptures += captured;
            }
        }

        ToMove = Other(ToMove);
    }

    protected override Verdict? Judge()
    {
        if (_passes < 2 && History.Count < MoveLimitPlies)
        {
            return null;
        }

        var (black, white) = Area();
        var margin = black - (white + Komi);
        var reason = string.Create(CultureInfo.InvariantCulture,
            $"{(_passes >= 2 ? "two passes" : "move limit")}, area scoring: Black {black}, White {white} plus komi {Komi}");
        return margin > 0 ? Verdict.Win(Side.First, reason) : Verdict.Win(Side.Second, reason);
    }

    protected override void Detach()
    {
        _board = (char[])_board.Clone();
        _seen = new HashSet<string>(_seen, StringComparer.Ordinal);
    }

    private static string PointName(int cell) => $"{Columns[cell % Size]}{Size - cell / Size}";

    private static IEnumerable<int> Neighbours(int cell) =>
        Grid.Orthogonal.Select(step => Grid.Step(cell, step.X, step.Y, Size, Size)).Where(next => next >= 0);

    private bool TryPlace(int cell, out char[] board, out int captured)
    {
        board = (char[])_board.Clone();
        captured = 0;
        var color = ToMove == Side.First ? Black : White;
        var opponent = ToMove == Side.First ? White : Black;
        board[cell] = color;
        foreach (var neighbour in Neighbours(cell))
        {
            if (board[neighbour] == opponent && Group(board, neighbour) is { HasLiberty: false } dead)
            {
                foreach (var stone in dead.Stones)
                {
                    board[stone] = Empty;
                }

                captured += dead.Stones.Count;
            }
        }

        return Group(board, cell).HasLiberty;
    }

    private static (List<int> Stones, bool HasLiberty) Group(char[] board, int start)
    {
        var stones = new List<int> { start };
        var seen = new HashSet<int> { start };
        var liberty = false;
        for (var index = 0; index < stones.Count; index++)
        {
            foreach (var next in Neighbours(stones[index]))
            {
                if (board[next] == Empty)
                {
                    liberty = true;
                }
                else if (board[next] == board[start] && seen.Add(next))
                {
                    stones.Add(next);
                }
            }
        }

        return (stones, liberty);
    }

    /// <summary>The area of each side: its stones and the empty regions that touch only its stones.</summary>
    private (int Black, int White) Area()
    {
        var black = _board.Count(point => point == Black);
        var white = _board.Count(point => point == White);
        var seen = new HashSet<int>();
        for (var cell = 0; cell < _board.Length; cell++)
        {
            if (_board[cell] != Empty || !seen.Add(cell))
            {
                continue;
            }

            var region = new List<int> { cell };
            var touches = new HashSet<char>();
            for (var index = 0; index < region.Count; index++)
            {
                foreach (var next in Neighbours(region[index]))
                {
                    if (_board[next] != Empty)
                    {
                        touches.Add(_board[next]);
                    }
                    else if (seen.Add(next))
                    {
                        region.Add(next);
                    }
                }
            }

            if (touches.Count == 1)
            {
                if (touches.Contains(Black))
                {
                    black += region.Count;
                }
                else
                {
                    white += region.Count;
                }
            }
        }

        return (black, white);
    }
}
