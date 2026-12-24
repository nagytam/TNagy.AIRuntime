namespace TNagy.AIGameEngine.Games;

/// <summary>
/// Xiangqi (Chinese chess). Red moves first. A side without a legal move loses. A position seen three times is a draw,
/// unless one side gave check with every move in between, which loses.
/// </summary>
public sealed class XiangqiGame : BoardGame
{
    private const int W = 9;
    private const int H = 10;
    private const int QuietLimit = 120;
    private const int MoveLimitPlies = 300;

    private char[] _board = Setup();
    private List<(string Key, bool Check)> _seen = [];
    private int _quiet;

    public XiangqiGame() => _seen.Add((new string(_board) + Side.First, false));

    public override string Name => "Xiangqi";

    public override string Rules =>
        "Xiangqi (Chinese chess). General and advisors stay in the palace; the elephant moves two diagonally and may not " +
        "cross the river; the horse can be blocked at its leg; the chariot moves like a rook; the cannon moves like a rook " +
        "but captures only by jumping one piece; soldiers gain sideways moves after the river. The generals may not face " +
        "each other. Checkmate or stalemate wins. Perpetual check loses.";

    public override string MoveFormat => "Write from and to square, such as h2e2 (files a to i, ranks 0 to 9 from Red's side).";

    public override string SideName(Side side) => side == Side.First ? "Red" : "Black";

    public override BoardView View => new(W, H, BoardStyle.Points, Enumerable.Range(0, W * H).Select(Cell).ToList());

    public override string Extra() =>
        "Upper case is Red, lower case Black: K general, A advisor, B elephant, N horse, R chariot, C cannon, P soldier.";

    protected override IReadOnlyList<GameMove> GenerateMoves()
    {
        var moves = new List<GameMove>();
        for (var from = 0; from < W * H; from++)
        {
            if (!Owns(_board[from], ToMove))
            {
                continue;
            }

            foreach (var to in Targets(_board, from))
            {
                if (!Owns(_board[to], ToMove) && !InCheck(Moved(from, to), ToMove))
                {
                    moves.Add(new GameMove(Square(from) + Square(to), from, to));
                }
            }
        }

        return moves;
    }

    protected override void Apply(GameMove move)
    {
        _quiet = _board[move.To] == '.' ? _quiet + 1 : 0;
        _board = Moved(move.From, move.To);
        ToMove = Other(ToMove);
        _seen.Add((new string(_board) + ToMove, InCheck(_board, ToMove)));
    }

    protected override Verdict? Judge()
    {
        if (GenerateMoves().Count == 0)
        {
            return Verdict.Win(Other(ToMove), InCheck(_board, ToMove) ? "checkmate" : "stalemate");
        }

        var key = _seen[^1].Key;
        if (_seen.Count(entry => entry.Key == key) >= 3)
        {
            // The checks each side gave since the position first appeared: entry i follows a move of the side that is
            // not to move in it, so the entries alternate between the two sides.
            var first = _seen.FindIndex(entry => entry.Key == key);
            bool AllChecks(int parity) => Enumerable.Range(first + 1, _seen.Count - first - 1)
                .Where(index => (_seen.Count - 1 - index) % 2 == parity)
                .All(index => _seen[index].Check);
            var lastMover = AllChecks(0);
            var other = AllChecks(1);
            if (lastMover != other)
            {
                return Verdict.Win(lastMover ? ToMove : Other(ToMove), "perpetual check");
            }

            return Verdict.Draw("repetition");
        }

        if (_quiet >= QuietLimit)
        {
            return Verdict.Draw("60 moves without a capture");
        }

        return History.Count >= MoveLimitPlies ? Verdict.Draw("move limit") : null;
    }

    protected override void Detach()
    {
        _board = (char[])_board.Clone();
        _seen = [.. _seen];
    }

    private static string Square(int cell) => $"{(char)('a' + cell % W)}{H - 1 - cell / W}";

    private static bool Owns(char piece, Side side) => piece != '.' && char.IsUpper(piece) == (side == Side.First);

    private static char[] Setup() =>
        ("rnbakabnr" + "........." + ".c.....c." + "p.p.p.p.p" + "........." +
         "........." + "P.P.P.P.P" + ".C.....C." + "........." + "RNBAKABNR").ToCharArray();

    private char[] Moved(int from, int to)
    {
        var board = (char[])_board.Clone();
        board[to] = board[from];
        board[from] = '.';
        return board;
    }

    private static bool InCheck(char[] board, Side side)
    {
        var king = Array.IndexOf(board, side == Side.First ? 'K' : 'k');
        for (var from = 0; from < board.Length; from++)
        {
            if (Owns(board[from], Other(side)) && Targets(board, from).Contains(king))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The squares a piece reaches or attacks, whatever stands on them.</summary>
    private static IEnumerable<int> Targets(char[] board, int from)
    {
        var piece = board[from];
        var red = char.IsUpper(piece);
        int Step(int cell, int x, int y) => Grid.Step(cell, x, y, W, H);
        bool Palace(int cell) => cell % W is >= 3 and <= 5 && (red ? cell / W >= 7 : cell / W <= 2);
        bool OwnHalf(int cell) => red ? cell / W >= 5 : cell / W <= 4;
        switch (char.ToUpperInvariant(piece))
        {
            case 'K':
                foreach (var (x, y) in Grid.Orthogonal)
                {
                    if (Step(from, x, y) is var to and >= 0 && Palace(to))
                    {
                        yield return to;
                    }
                }

                // The flying general: a general attacks the other along an open file.
                for (var to = Step(from, 0, red ? -1 : 1); to >= 0; to = Step(to, 0, red ? -1 : 1))
                {
                    if (board[to] != '.')
                    {
                        if (char.ToUpperInvariant(board[to]) == 'K')
                        {
                            yield return to;
                        }

                        break;
                    }
                }

                break;
            case 'A':
                foreach (var (x, y) in Grid.Diagonal)
                {
                    if (Step(from, x, y) is var to and >= 0 && Palace(to))
                    {
                        yield return to;
                    }
                }

                break;
            case 'B':
                foreach (var (x, y) in Grid.Diagonal)
                {
                    if (Step(from, x, y) is var eye and >= 0 && board[eye] == '.' && Step(eye, x, y) is var to and >= 0 && OwnHalf(to))
                    {
                        yield return to;
                    }
                }

                break;
            case 'N':
                foreach (var (x, y) in Grid.Orthogonal)
                {
                    if (Step(from, x, y) is var leg and >= 0 && board[leg] == '.')
                    {
                        foreach (var side in new[] { -1, 1 })
                        {
                            var to = Step(leg, x == 0 ? side : x, y == 0 ? side : y);
                            if (to >= 0)
                            {
                                yield return to;
                            }
                        }
                    }
                }

                break;
            case 'R':
            case 'C':
                var cannon = char.ToUpperInvariant(piece) == 'C';
                foreach (var (x, y) in Grid.Orthogonal)
                {
                    var screen = false;
                    for (var to = Step(from, x, y); to >= 0; to = Step(to, x, y))
                    {
                        if (!cannon)
                        {
                            yield return to;
                            if (board[to] != '.')
                            {
                                break;
                            }
                        }
                        else if (!screen)
                        {
                            if (board[to] == '.')
                            {
                                yield return to;
                            }
                            else
                            {
                                screen = true;
                            }
                        }
                        else if (board[to] != '.')
                        {
                            yield return to;
                            break;
                        }
                    }
                }

                break;
            default:
                if (Step(from, 0, red ? -1 : 1) is var ahead and >= 0)
                {
                    yield return ahead;
                }

                if (!OwnHalf(from))
                {
                    foreach (var x in new[] { -1, 1 })
                    {
                        if (Step(from, x, 0) is var to and >= 0)
                        {
                            yield return to;
                        }
                    }
                }

                break;
        }
    }

    private BoardCell Cell(int cell)
    {
        var name = Square(cell);
        var piece = _board[cell];
        if (piece == '.')
        {
            return new(name, ".", string.Empty, null, name);
        }

        var side = char.IsUpper(piece) ? Side.First : Side.Second;
        var (red, black, word) = char.ToUpperInvariant(piece) switch
        {
            'K' => ("帥", "將", "general"),
            'A' => ("仕", "士", "advisor"),
            'B' => ("相", "象", "elephant"),
            'N' => ("傌", "馬", "horse"),
            'R' => ("俥", "車", "chariot"),
            'C' => ("炮", "砲", "cannon"),
            _ => ("兵", "卒", "soldier"),
        };
        return new(name, piece.ToString(), side == Side.First ? red : black, side, $"{name}, {SideName(side)} {word}");
    }
}
