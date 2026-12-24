namespace TNagy.AIGameEngine.Games;

/// <summary>
/// Shogi (Japanese chess) with drops and promotion. Black (sente) moves first. A dropped pawn may not give mate, and two
/// unpromoted pawns may not share a file. A position seen four times is a draw, unless one side gave check with every move
/// in between, which loses. Entering-king scoring is not implemented; the move limit draws.
/// </summary>
public sealed class ShogiGame : BoardGame
{
    private const int N = 9;
    private const int MoveLimitPlies = 512;
    private const string HandKinds = "RBGSNLP";

    private State _state = State.Start();
    private List<(string Key, bool Check)> _seen = [];

    public ShogiGame() => _seen.Add((_state.Key(Side.First), false));

    public override string Name => "Shogi";

    public override string Rules =>
        "Standard shogi with drops and promotion in the far three ranks. Captured pieces go to your hand and may be dropped. " +
        "No two unpromoted pawns on one file, and no mate by a pawn drop. Checkmate wins. Perpetual check loses; other " +
        "fourfold repetition draws.";

    public override string MoveFormat =>
        "Write USI notation: 7g7f to move, 8h2b+ to promote, P*5e to drop (files 9 to 1 from the left, ranks a to i from the top).";

    public override string SideName(Side side) => side == Side.First ? "Black" : "White";

    public override BoardView View => new(N, N, BoardStyle.Squares, Enumerable.Range(0, N * N).Select(Cell).ToList());

    /// <summary>The pieces a side holds, such as "P2 B1".</summary>
    public string Hand(Side side)
    {
        var held = HandKinds.Where((_, index) => _state.Hands[(int)side][index] > 0)
            .Select(kind => $"{kind}{_state.Hands[(int)side][HandKinds.IndexOf(kind)]}")
            .ToList();
        return held.Count == 0 ? "none" : string.Join(' ', held);
    }

    public override string Extra() =>
        "Upper case is Black (moves up), lower case White; + marks a promoted piece. " +
        $"In hand: Black {Hand(Side.First)}; White {Hand(Side.Second)}.";

    protected override IReadOnlyList<GameMove> GenerateMoves() => Moves(_state, ToMove, checkPawnMate: true);

    protected override void Apply(GameMove move)
    {
        _state = _state.Play(move, ToMove);
        ToMove = Other(ToMove);
        _seen.Add((_state.Key(ToMove), _state.InCheck(ToMove)));
    }

    protected override Verdict? Judge()
    {
        if (GenerateMoves().Count == 0)
        {
            return Verdict.Win(Other(ToMove), _state.InCheck(ToMove) ? "checkmate" : "no move left");
        }

        var key = _seen[^1].Key;
        if (_seen.Count(entry => entry.Key == key) >= 4)
        {
            var first = _seen.FindIndex(entry => entry.Key == key);
            bool AllChecks(int parity) => Enumerable.Range(first + 1, _seen.Count - first - 1)
                .Where(index => (_seen.Count - 1 - index) % 2 == parity)
                .All(index => _seen[index].Check);
            var lastMover = AllChecks(0);
            if (lastMover != AllChecks(1))
            {
                return Verdict.Win(lastMover ? ToMove : Other(ToMove), "perpetual check");
            }

            return Verdict.Draw("repetition");
        }

        return History.Count >= MoveLimitPlies ? Verdict.Draw("move limit") : null;
    }

    protected override void Detach() => _seen = [.. _seen];

    private static string Square(int cell) => $"{N - cell % N}{(char)('a' + cell / N)}";

    private static List<GameMove> Moves(State state, Side side, bool checkPawnMate)
    {
        var moves = new List<GameMove>();
        var forward = side == Side.First ? -1 : 1;

        // How many ranks a cell is from the far edge, and whether it is in the promotion zone.
        int Depth(int cell) => side == Side.First ? cell / N : N - 1 - cell / N;

        void Add(GameMove move)
        {
            if (!state.Play(move, side).InCheck(side))
            {
                moves.Add(move);
            }
        }

        for (var from = 0; from < N * N; from++)
        {
            var piece = state.Board[from];
            if (!piece.Is(side))
            {
                continue;
            }

            foreach (var to in state.Targets(from))
            {
                if (state.Board[to].Is(side))
                {
                    continue;
                }

                var name = Square(from) + Square(to);
                var canPromote = !piece.Promoted && piece.Kind is not ('K' or 'G') && (Depth(from) < 3 || Depth(to) < 3);
                var mustPromote = !piece.Promoted
                    && ((piece.Kind is 'P' or 'L' && Depth(to) == 0) || (piece.Kind == 'N' && Depth(to) < 2));
                if (canPromote)
                {
                    Add(new GameMove(name + "+", from, to, '+'));
                }

                if (!mustPromote)
                {
                    Add(new GameMove(name, from, to));
                }
            }
        }

        for (var index = 0; index < HandKinds.Length; index++)
        {
            if (state.Hands[(int)side][index] == 0)
            {
                continue;
            }

            var kind = HandKinds[index];
            for (var to = 0; to < N * N; to++)
            {
                if (state.Board[to].Kind != '\0'
                    || (kind is 'P' or 'L' && Depth(to) == 0)
                    || (kind == 'N' && Depth(to) < 2)
                    || (kind == 'P' && state.HasPawnOnFile(to % N, side)))
                {
                    continue;
                }

                var move = new GameMove($"{kind}*{Square(to)}", To: to);
                if (kind == 'P' && checkPawnMate)
                {
                    var ahead = Grid.Step(to, 0, forward, N, N);
                    if (ahead >= 0 && state.Board[ahead].Kind == 'K' && state.Board[ahead].Is(Other(side))
                        && Moves(state.Play(move, side), Other(side), checkPawnMate: false).Count == 0)
                    {
                        continue;
                    }
                }

                Add(move);
            }
        }

        return moves;
    }

    private BoardCell Cell(int cell)
    {
        var name = Square(cell);
        var piece = _state.Board[cell];
        if (piece.Kind == '\0')
        {
            return new(name, ".", string.Empty, null, name);
        }

        var (plain, promoted, word) = piece.Kind switch
        {
            'K' => ("玉", "玉", "king"),
            'R' => ("飛", "龍", "rook"),
            'B' => ("角", "馬", "bishop"),
            'G' => ("金", "金", "gold"),
            'S' => ("銀", "全", "silver"),
            'N' => ("桂", "圭", "knight"),
            'L' => ("香", "杏", "lance"),
            _ => ("歩", "と", "pawn"),
        };
        var letter = piece.Owner == Side.First ? piece.Kind : char.ToLowerInvariant(piece.Kind);
        return new(name, (piece.Promoted ? "+" : string.Empty) + letter, piece.Promoted ? promoted : plain, piece.Owner,
            $"{name}, {SideName(piece.Owner)} {(piece.Promoted ? "promoted " : string.Empty)}{word}");
    }

    private readonly record struct Piece(char Kind, Side Owner, bool Promoted)
    {
        public bool Is(Side side) => Kind != '\0' && Owner == side;
    }

    /// <summary>A position. It is never changed; a move makes a new one.</summary>
    private sealed record State(Piece[] Board, int[][] Hands)
    {
        public static State Start()
        {
            var board = new Piece[N * N];
            const string back = "LNSGKGSNL";
            for (var file = 0; file < N; file++)
            {
                board[file] = new(back[file], Side.Second, false);
                board[18 + file] = new('P', Side.Second, false);
                board[54 + file] = new('P', Side.First, false);
                board[72 + file] = new(back[file], Side.First, false);
            }

            board[10] = new('R', Side.Second, false);
            board[16] = new('B', Side.Second, false);
            board[64] = new('B', Side.First, false);
            board[70] = new('R', Side.First, false);
            return new State(board, [new int[HandKinds.Length], new int[HandKinds.Length]]);
        }

        public State Play(GameMove move, Side side)
        {
            var board = (Piece[])Board.Clone();
            int[][] hands = [(int[])Hands[0].Clone(), (int[])Hands[1].Clone()];
            if (move.From < 0)
            {
                var kind = move.Notation[0];
                hands[(int)side][HandKinds.IndexOf(kind)]--;
                board[move.To] = new(kind, side, false);
            }
            else
            {
                var taken = board[move.To];
                if (taken.Kind is not ('\0' or 'K'))
                {
                    hands[(int)side][HandKinds.IndexOf(taken.Kind)]++;
                }

                var piece = board[move.From];
                board[move.To] = piece with { Promoted = piece.Promoted || move.Promotion == '+' };
                board[move.From] = default;
            }

            return new State(board, hands);
        }

        public bool HasPawnOnFile(int file, Side side) =>
            Enumerable.Range(0, N).Any(rank => Board[rank * N + file] is { Kind: 'P', Promoted: false } pawn && pawn.Owner == side);

        public bool InCheck(Side side)
        {
            var king = Array.FindIndex(Board, piece => piece.Kind == 'K' && piece.Owner == side);
            return king >= 0 && Enumerable.Range(0, N * N).Any(from => Board[from].Is(Other(side)) && Targets(from).Contains(king));
        }

        /// <summary>The squares a piece attacks, whatever stands on them.</summary>
        public IEnumerable<int> Targets(int from)
        {
            var piece = Board[from];
            var f = piece.Owner == Side.First ? -1 : 1;
            (int X, int Y)[] gold = [(-1, f), (0, f), (1, f), (-1, 0), (1, 0), (0, -f)];
            (int X, int Y)[] steps = [];
            (int X, int Y)[] slides = [];
            switch (piece.Kind)
            {
                case 'K':
                    steps = Grid.All;
                    break;
                case 'R':
                    slides = Grid.Orthogonal;
                    steps = piece.Promoted ? Grid.Diagonal : [];
                    break;
                case 'B':
                    slides = Grid.Diagonal;
                    steps = piece.Promoted ? Grid.Orthogonal : [];
                    break;
                case var _ when piece.Promoted || piece.Kind == 'G':
                    steps = gold;
                    break;
                case 'S':
                    steps = [(-1, f), (0, f), (1, f), (-1, -f), (1, -f)];
                    break;
                case 'N':
                    steps = [(-1, 2 * f), (1, 2 * f)];
                    break;
                case 'L':
                    slides = [(0, f)];
                    break;
                default:
                    steps = [(0, f)];
                    break;
            }

            foreach (var (x, y) in steps)
            {
                if (Grid.Step(from, x, y, N, N) is var to and >= 0)
                {
                    yield return to;
                }
            }

            foreach (var (x, y) in slides)
            {
                for (var to = Grid.Step(from, x, y, N, N); to >= 0; to = Grid.Step(to, x, y, N, N))
                {
                    yield return to;
                    if (Board[to].Kind != '\0')
                    {
                        break;
                    }
                }
            }
        }

        public string Key(Side toMove) =>
            string.Concat(Board.Select(p => p.Kind == '\0' ? "." : $"{(p.Promoted ? "+" : "")}{(p.Owner == Side.First ? p.Kind : char.ToLowerInvariant(p.Kind))}"))
            + string.Join(',', Hands[0]) + "/" + string.Join(',', Hands[1]) + toMove;
    }
}
