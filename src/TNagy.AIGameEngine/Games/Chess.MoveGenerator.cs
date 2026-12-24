namespace TNagy.AIGameEngine.Games;

/// <summary>
/// Generates the legal moves of a position: the moves the rules allow, which do not leave the own king in check.
/// Castling, en passant and promotion are included.
/// </summary>
internal static class MoveGenerator
{
    private const string PromotionPieces = "qrbn";

    public static IReadOnlyList<ChessMove> Legal(Position position)
    {
        ArgumentNullException.ThrowIfNull(position);
        var white = position.WhiteToMove;
        return Pseudo(position).Where(move => !position.Play(move).IsInCheck(white)).ToList();
    }

    private static List<ChessMove> Pseudo(Position position)
    {
        var moves = new List<ChessMove>();
        for (var square = 0; square < 64; square++)
        {
            var piece = position[square];
            if (piece == Position.Empty || char.IsUpper(piece) != position.WhiteToMove)
            {
                continue;
            }

            switch (char.ToUpperInvariant(piece))
            {
                case 'P':
                    Pawn(position, square, moves);
                    break;
                case 'N':
                    Steps(position, square, Geometry.KnightJumps, moves);
                    break;
                case 'B':
                    Slides(position, square, Geometry.Diagonal, moves);
                    break;
                case 'R':
                    Slides(position, square, Geometry.Orthogonal, moves);
                    break;
                case 'Q':
                    Slides(position, square, Geometry.Queen, moves);
                    break;
                case 'K':
                    Steps(position, square, Geometry.KingSteps, moves);
                    Castling(position, square, moves);
                    break;
            }
        }

        return moves;
    }

    /// <summary>A square the piece on the mover's side may move to: empty, or held by an enemy piece.</summary>
    private static bool CanLand(Position position, int target) =>
        position[target] == Position.Empty || char.IsUpper(position[target]) != position.WhiteToMove;

    private static void Steps(Position position, int square, (int File, int Rank)[] offsets, List<ChessMove> moves)
    {
        foreach (var (file, rank) in offsets)
        {
            var target = Geometry.Offset(square, file, rank);
            if (target >= 0 && CanLand(position, target))
            {
                moves.Add(new ChessMove(square, target));
            }
        }
    }

    private static void Slides(Position position, int square, (int File, int Rank)[] directions, List<ChessMove> moves)
    {
        foreach (var (file, rank) in directions)
        {
            for (var target = Geometry.Offset(square, file, rank); target >= 0; target = Geometry.Offset(target, file, rank))
            {
                if (!CanLand(position, target))
                {
                    break;
                }

                moves.Add(new ChessMove(square, target));
                if (position[target] != Position.Empty)
                {
                    break;
                }
            }
        }
    }

    private static void Pawn(Position position, int square, List<ChessMove> moves)
    {
        var white = position.WhiteToMove;
        var direction = white ? 1 : -1;
        var startRank = white ? 1 : 6;
        var one = Geometry.Offset(square, 0, direction);
        if (one >= 0 && position[one] == Position.Empty)
        {
            AddPawnMove(square, one, white, moves);
            var two = Geometry.Offset(one, 0, direction);
            if (square / 8 == startRank && two >= 0 && position[two] == Position.Empty)
            {
                moves.Add(new ChessMove(square, two));
            }
        }

        foreach (var file in new[] { -1, 1 })
        {
            var target = Geometry.Offset(square, file, direction);
            if (target < 0)
            {
                continue;
            }

            var enemy = position[target] != Position.Empty && char.IsUpper(position[target]) != white;
            if (enemy || target == position.EnPassant)
            {
                AddPawnMove(square, target, white, moves);
            }
        }
    }

    private static void AddPawnMove(int from, int to, bool white, List<ChessMove> moves)
    {
        var lastRank = white ? 7 : 0;
        if (to / 8 != lastRank)
        {
            moves.Add(new ChessMove(from, to));
            return;
        }

        foreach (var promotion in PromotionPieces)
        {
            moves.Add(new ChessMove(from, to, promotion));
        }
    }

    /// <summary>Castling needs the right, empty squares between king and rook, and a king that is not in check or passes an attacked square.</summary>
    private static void Castling(Position position, int king, List<ChessMove> moves)
    {
        var white = position.WhiteToMove;
        var home = white ? 4 : 60;
        if (king != home || position.IsInCheck(white))
        {
            return;
        }

        var rook = white ? 'R' : 'r';
        var kingSide = white ? Position.WhiteKingSide : Position.BlackKingSide;
        var queenSide = white ? Position.WhiteQueenSide : Position.BlackQueenSide;
        if ((position.Castling & kingSide) != 0
            && position[home + 1] == Position.Empty
            && position[home + 2] == Position.Empty
            && position[home + 3] == rook
            && !position.IsAttacked(home + 1, !white))
        {
            moves.Add(new ChessMove(home, home + 2));
        }

        if ((position.Castling & queenSide) != 0
            && position[home - 1] == Position.Empty
            && position[home - 2] == Position.Empty
            && position[home - 3] == Position.Empty
            && position[home - 4] == rook
            && !position.IsAttacked(home - 1, !white))
        {
            moves.Add(new ChessMove(home, home - 2));
        }
    }
}
