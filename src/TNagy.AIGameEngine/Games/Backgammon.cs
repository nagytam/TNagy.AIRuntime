namespace TNagy.AIGameEngine.Games;

/// <summary>
/// Backgammon, a single game without the doubling cube. White moves from point 24 to 1, Black the other way. A turn is
/// played one die at a time; only steps that allow as many dice as possible to be used are legal.
/// </summary>
public sealed class BackgammonGame : BoardGame
{
    private const int MoveLimitPlies = 1500;
    private const int Bar = 25;

    private readonly Random _random;

    // Checkers per point as each side counts them: 1 to 24 (24 is farthest from home), 25 the bar, 0 borne off.
    private int[][] _points = [Setup(), Setup()];
    private List<int> _dice = [];

    public BackgammonGame(Random? random = null)
    {
        _random = random ?? Random.Shared;
        int first, second;
        do
        {
            first = Die();
            second = Die();
        }
        while (first == second);

        // The higher die starts and plays both.
        ToMove = first > second ? Side.First : Side.Second;
        _dice = [first, second];
    }

    public override string Name => "Backgammon";

    public override string Rules =>
        "Backgammon without the doubling cube. Each side moves its checkers toward point 1 as that side numbers the points, " +
        "one die per step; doubles give four steps. A point with two or more opposing checkers is closed; a single one is " +
        "hit to the bar and must re-enter first. Both dice must be used if possible. Bearing off starts when all checkers " +
        "are on points 1 to 6. The first side to bear off all fifteen wins.";

    public override string MoveFormat => "Write one step as from/to in your own point numbers, such as 24/18, bar/20 or 6/off.";

    /// <summary>The dice not yet used this turn.</summary>
    public IReadOnlyList<int> Dice => _dice;

    public int OnBar(Side side) => _points[(int)side][Bar];

    public int BorneOff(Side side) => _points[(int)side][0];

    public override BoardView View => new(12, 2, BoardStyle.Slots, Enumerable.Range(0, 24).Select(Cell).ToList());

    public override string Extra() =>
        $"Dice to use: {string.Join(' ', _dice)}. Bar: White {OnBar(Side.First)}, Black {OnBar(Side.Second)}. " +
        $"Borne off: White {BorneOff(Side.First)}, Black {BorneOff(Side.Second)}.";

    public override string Describe()
    {
        var mine = _points[(int)ToMove];
        var theirs = _points[1 - (int)ToMove];
        string List(int[] points, bool mirrored) => string.Join(", ", Enumerable.Range(1, 24).Reverse()
            .Where(point => points[mirrored ? 25 - point : point] > 0)
            .Select(point => $"{points[mirrored ? 25 - point : point]} on {point}"));
        return $"{SideName(ToMove)} to move. Points are numbered as you move, from 24 down to 1.\n" +
            $"Your checkers: {List(mine, false)}.\nOpposing checkers: {List(theirs, true)}.\n{Extra()}";
    }

    protected override IReadOnlyList<GameMove> GenerateMoves()
    {
        var mine = _points[(int)ToMove];
        var theirs = _points[1 - (int)ToMove];
        var steps = Steps(mine, theirs, _dice).ToList();
        if (steps.Count == 0)
        {
            return [new GameMove("no move")];
        }

        var reach = steps.Select(step => 1 + Depth(step, mine, theirs, _dice)).ToList();
        var most = reach.Max();
        var best = steps.Where((_, index) => reach[index] == most).ToList();

        // When only one of two different dice can be used, it must be the larger one.
        if (most == 1 && best.Any(step => step.Die == _dice.Max()))
        {
            best = best.Where(step => step.Die == _dice.Max()).ToList();
        }

        return best
            .GroupBy(step => (step.From, step.To))
            .Select(group => new GameMove(
                $"{(group.Key.From == Bar ? "bar" : group.Key.From)}/{(group.Key.To == 0 ? "off" : group.Key.To)}",
                group.Key.From == Bar ? -1 : CellOf(ToMove, group.Key.From),
                group.Key.To == 0 ? -1 : CellOf(ToMove, group.Key.To)))
            .ToList();
    }

    protected override void Apply(GameMove move)
    {
        if (move.Notation != "no move")
        {
            var parts = move.Notation.Split('/');
            var from = parts[0] == "bar" ? Bar : int.Parse(parts[0]);
            var to = parts[1] == "off" ? 0 : int.Parse(parts[1]);
            var mine = _points[(int)ToMove];
            var theirs = _points[1 - (int)ToMove];

            // The exact die when there is one, otherwise the larger die that bears off.
            var die = _dice.Contains(from - to) ? from - to : _dice.Where(value => value > from).Max();
            Move(mine, theirs, from, to);
            _dice.Remove(die);
            if (_dice.Count > 0 && mine[0] < 15)
            {
                return;
            }
        }

        ToMove = Other(ToMove);
        var (first, second) = (Die(), Die());
        _dice = first == second ? [first, first, first, first] : [first, second];
    }

    protected override Verdict? Judge()
    {
        foreach (var side in new[] { Side.First, Side.Second })
        {
            if (BorneOff(side) == 15)
            {
                return Verdict.Win(side, "all checkers borne off");
            }
        }

        return History.Count >= MoveLimitPlies ? Verdict.Draw("move limit") : null;
    }

    protected override void Detach()
    {
        _points = [(int[])_points[0].Clone(), (int[])_points[1].Clone()];
        _dice = [.. _dice];
    }

    private int Die() => _random.Next(1, 7);

    private static int[] Setup()
    {
        var points = new int[26];
        points[24] = 2;
        points[13] = 5;
        points[8] = 3;
        points[6] = 5;
        return points;
    }

    private static IEnumerable<(int From, int To, int Die)> Steps(int[] mine, int[] theirs, IReadOnlyList<int> dice)
    {
        var highest = Enumerable.Range(1, 25).LastOrDefault(point => mine[point] > 0);
        foreach (var die in dice.Distinct())
        {
            for (var from = mine[Bar] > 0 ? Bar : 1; from <= Bar; from++)
            {
                if (mine[from] == 0)
                {
                    continue;
                }

                var to = from - die;
                if (to >= 1)
                {
                    if (theirs[25 - to] < 2)
                    {
                        yield return (from, to, die);
                    }
                }
                else if (highest <= 6 && (to == 0 || from == highest))
                {
                    yield return (from, 0, die);
                }
            }
        }
    }

    /// <summary>The most dice that can still be used after a step.</summary>
    private static int Depth((int From, int To, int Die) step, int[] mine, int[] theirs, IReadOnlyList<int> dice)
    {
        var nextMine = (int[])mine.Clone();
        var nextTheirs = (int[])theirs.Clone();
        Move(nextMine, nextTheirs, step.From, step.To);
        var rest = dice.ToList();
        rest.Remove(step.Die);
        var best = 0;
        foreach (var next in Steps(nextMine, nextTheirs, rest))
        {
            best = Math.Max(best, 1 + Depth(next, nextMine, nextTheirs, rest));
            if (best == rest.Count)
            {
                break;
            }
        }

        return best;
    }

    private static void Move(int[] mine, int[] theirs, int from, int to)
    {
        mine[from]--;
        mine[to]++;
        if (to > 0 && theirs[25 - to] == 1)
        {
            theirs[25 - to] = 0;
            theirs[Bar]++;
        }
    }

    // The top row shows White's points 13 to 24, the bottom row 12 down to 1.
    private static int PointOfCell(int cell) => cell < 12 ? 13 + cell : 12 - (cell - 12);

    private static int CellOf(Side side, int point)
    {
        var white = side == Side.First ? point : 25 - point;
        return white >= 13 ? white - 13 : 12 + (12 - white);
    }

    private BoardCell Cell(int cell)
    {
        var point = PointOfCell(cell);
        var white = _points[0][point];
        var black = _points[1][25 - point];
        var name = point.ToString();
        if (white > 0)
        {
            return new(name, $"W{white}", $"○{white}", Side.First, $"point {point}, {white} white");
        }

        return black > 0
            ? new(name, $"B{black}", $"●{black}", Side.Second, $"point {point}, {black} black")
            : new(name, ".", string.Empty, null, $"point {point}");
    }
}
