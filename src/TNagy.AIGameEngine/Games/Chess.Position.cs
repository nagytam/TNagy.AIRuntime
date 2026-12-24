using System.Text;

namespace TNagy.AIGameEngine.Games;

/// <summary>
/// A chess position: the board, the side to move and the rights a FEN text holds. A position never changes; a move makes
/// a new one. Pieces are letters, upper case for White and lower case for Black, and '.' is an empty square.
/// </summary>
public sealed class Position
{
    public const string StartFen = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1";
    public const char Empty = '.';
    public const int WhiteKingSide = 1;
    public const int WhiteQueenSide = 2;
    public const int BlackKingSide = 4;
    public const int BlackQueenSide = 8;

    private const string PieceLetters = "PNBRQKpnbrqk";
    private readonly char[] _board;

    private Position(char[] board, bool whiteToMove, int castling, int enPassant, int halfmoveClock, int fullmoveNumber)
    {
        _board = board;
        WhiteToMove = whiteToMove;
        Castling = castling;
        EnPassant = enPassant;
        HalfmoveClock = halfmoveClock;
        FullmoveNumber = fullmoveNumber;
    }

    public bool WhiteToMove { get; }

    /// <summary>The castling rights as flags: <see cref="WhiteKingSide"/> and the other three constants.</summary>
    public int Castling { get; }

    /// <summary>The square a pawn may capture on en passant, or -1.</summary>
    public int EnPassant { get; }

    public int HalfmoveClock { get; }

    public int FullmoveNumber { get; }

    public char this[int square] => _board[square];

    public static Position Start => FromFen(StartFen);

    /// <summary>The position with its position key: the board, the side to move, the castling rights and en passant.</summary>
    public string Key => string.Join(' ', ToFen().Split(' ').Take(4));

    public static Position FromFen(string fen)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fen);
        var fields = fen.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 4)
        {
            throw new ArgumentException("A FEN text has at least four fields.", nameof(fen));
        }

        var board = ParseBoard(fields[0]);
        var whiteToMove = fields[1] switch
        {
            "w" => true,
            "b" => false,
            _ => throw new ArgumentException("The side to move must be w or b.", nameof(fen)),
        };
        var enPassant = fields[3] == "-"
            ? -1
            : ChessMove.ParseSquare(fields[3]) ?? throw new ArgumentException("The en passant square is not a square.", nameof(fen));
        var halfmove = fields.Length > 4 && int.TryParse(fields[4], out var clock) ? clock : 0;
        var fullmove = fields.Length > 5 && int.TryParse(fields[5], out var number) ? number : 1;
        return new Position(board, whiteToMove, ParseCastling(fields[2]), enPassant, halfmove, fullmove);
    }

    public string ToFen()
    {
        var text = new StringBuilder();
        for (var rank = 7; rank >= 0; rank--)
        {
            var empty = 0;
            for (var file = 0; file < 8; file++)
            {
                var piece = _board[rank * 8 + file];
                if (piece == Empty)
                {
                    empty++;
                    continue;
                }

                if (empty > 0)
                {
                    text.Append(empty);
                    empty = 0;
                }

                text.Append(piece);
            }

            if (empty > 0)
            {
                text.Append(empty);
            }

            if (rank > 0)
            {
                text.Append('/');
            }
        }

        text.Append(' ').Append(WhiteToMove ? 'w' : 'b').Append(' ').Append(CastlingText());
        text.Append(' ').Append(EnPassant < 0 ? "-" : ChessMove.SquareName(EnPassant));
        text.Append(' ').Append(HalfmoveClock).Append(' ').Append(FullmoveNumber);
        return text.ToString();
    }

    /// <summary>The square of the king of one side, or -1 when that side has no king.</summary>
    public int KingSquare(bool white)
    {
        var king = white ? 'K' : 'k';
        for (var square = 0; square < 64; square++)
        {
            if (_board[square] == king)
            {
                return square;
            }
        }

        return -1;
    }

    public bool IsInCheck(bool white)
    {
        var king = KingSquare(white);
        return king >= 0 && IsAttacked(king, !white);
    }

    /// <summary>True when a piece of the given colour attacks the square.</summary>
    public bool IsAttacked(int square, bool byWhite)
    {
        var pawnRankStep = byWhite ? -1 : 1;
        var pawn = byWhite ? 'P' : 'p';
        if (new[] { -1, 1 }.Any(file => PieceAt(Geometry.Offset(square, file, pawnRankStep), pawn)))
        {
            return true;
        }

        var knight = byWhite ? 'N' : 'n';
        var king = byWhite ? 'K' : 'k';
        if (Geometry.KnightJumps.Any(jump => PieceAt(Geometry.Offset(square, jump.File, jump.Rank), knight))
            || Geometry.KingSteps.Any(step => PieceAt(Geometry.Offset(square, step.File, step.Rank), king)))
        {
            return true;
        }

        var rook = byWhite ? 'R' : 'r';
        var bishop = byWhite ? 'B' : 'b';
        var queen = byWhite ? 'Q' : 'q';
        return Geometry.Orthogonal.Any(step => RayHits(square, step, rook, queen))
            || Geometry.Diagonal.Any(step => RayHits(square, step, bishop, queen));
    }

    /// <summary>The position after a move. The move must be legal; <see cref="ChessGame"/> checks that.</summary>
    public Position Play(ChessMove move)
    {
        var board = (char[])_board.Clone();
        var piece = board[move.From];
        var captured = board[move.To];
        var white = WhiteToMove;
        var kind = char.ToUpperInvariant(piece);
        var pawnMove = kind == 'P';
        var enPassantCapture = pawnMove && move.To == EnPassant && captured == Empty && move.From % 8 != move.To % 8;
        if (enPassantCapture)
        {
            board[move.To - (white ? 8 : -8)] = Empty;
        }

        if (kind == 'K' && Math.Abs(move.To - move.From) == 2)
        {
            MoveCastlingRook(board, move);
        }

        board[move.From] = Empty;
        board[move.To] = piece;
        if (move.Promotion != '\0')
        {
            board[move.To] = white ? char.ToUpperInvariant(move.Promotion) : move.Promotion;
        }
        var enPassant = pawnMove && Math.Abs(move.To - move.From) == 16 ? (move.From + move.To) / 2 : -1;
        var halfmove = pawnMove || captured != Empty ? 0 : HalfmoveClock + 1;
        return new Position(board, !white, UpdatedCastling(piece, move), enPassant, halfmove, FullmoveNumber + (white ? 0 : 1));
    }

    public IReadOnlyList<ChessMove> LegalMoves() => MoveGenerator.Legal(this);

    private bool PieceAt(int square, char piece) => square >= 0 && _board[square] == piece;

    private bool RayHits(int square, (int File, int Rank) step, char first, char second)
    {
        for (var from = Geometry.Offset(square, step.File, step.Rank); from >= 0; from = Geometry.Offset(from, step.File, step.Rank))
        {
            var piece = _board[from];
            if (piece != Empty)
            {
                return piece == first || piece == second;
            }
        }

        return false;
    }

    private int UpdatedCastling(char piece, ChessMove move)
    {
        var rights = piece switch
        {
            'K' => Castling & ~(WhiteKingSide | WhiteQueenSide),
            'k' => Castling & ~(BlackKingSide | BlackQueenSide),
            _ => Castling,
        };
        return RemoveRightsAt(RemoveRightsAt(rights, move.From), move.To);
    }

    private static int RemoveRightsAt(int rights, int square) => square switch
    {
        0 => rights & ~WhiteQueenSide,
        7 => rights & ~WhiteKingSide,
        56 => rights & ~BlackQueenSide,
        63 => rights & ~BlackKingSide,
        _ => rights,
    };

    private static void MoveCastlingRook(char[] board, ChessMove move)
    {
        var rookFrom = move.To > move.From ? move.From + 3 : move.From - 4;
        var rookTo = (move.From + move.To) / 2;
        board[rookTo] = board[rookFrom];
        board[rookFrom] = Empty;
    }

    private string CastlingText()
    {
        var text = new StringBuilder();
        if ((Castling & WhiteKingSide) != 0) text.Append('K');
        if ((Castling & WhiteQueenSide) != 0) text.Append('Q');
        if ((Castling & BlackKingSide) != 0) text.Append('k');
        if ((Castling & BlackQueenSide) != 0) text.Append('q');
        return text.Length == 0 ? "-" : text.ToString();
    }

    private static char[] ParseBoard(string text)
    {
        var ranks = text.Split('/');
        if (ranks.Length != 8)
        {
            throw new ArgumentException("A FEN board has eight ranks.", nameof(text));
        }

        var board = new char[64];
        Array.Fill(board, Empty);
        for (var row = 0; row < 8; row++)
        {
            var rankBase = (7 - row) * 8;
            var file = 0;
            foreach (var symbol in ranks[row])
            {
                if (symbol is >= '1' and <= '8')
                {
                    file += symbol - '0';
                }
                else if (PieceLetters.Contains(symbol) && file < 8)
                {
                    board[rankBase + file] = symbol;
                    file++;
                }
                else
                {
                    throw new ArgumentException("The FEN board has a symbol that is not a piece or an empty count.", nameof(text));
                }
            }

            if (file != 8)
            {
                throw new ArgumentException("A FEN rank does not have eight files.", nameof(text));
            }
        }

        return board;
    }

    private static int ParseCastling(string text)
    {
        var rights = 0;
        if (text == "-")
        {
            return rights;
        }

        foreach (var symbol in text)
        {
            rights |= symbol switch
            {
                'K' => WhiteKingSide,
                'Q' => WhiteQueenSide,
                'k' => BlackKingSide,
                'q' => BlackQueenSide,
                _ => throw new ArgumentException("The castling rights must be K, Q, k, q or -.", nameof(text)),
            };
        }

        return rights;
    }
}

/// <summary>The directions of the pieces and the squares a step reaches, shared by the attack test and the move generator.</summary>
internal static class Geometry
{
    public static readonly (int File, int Rank)[] KnightJumps = [(1, 2), (2, 1), (2, -1), (1, -2), (-1, -2), (-2, -1), (-2, 1), (-1, 2)];
    public static readonly (int File, int Rank)[] KingSteps = [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];
    public static readonly (int File, int Rank)[] Orthogonal = [(1, 0), (-1, 0), (0, 1), (0, -1)];
    public static readonly (int File, int Rank)[] Diagonal = [(1, 1), (1, -1), (-1, 1), (-1, -1)];
    public static readonly (int File, int Rank)[] Queen = [.. Orthogonal, .. Diagonal];

    /// <summary>The square moved by a file and a rank step, or -1 when that leaves the board.</summary>
    public static int Offset(int square, int file, int rank)
    {
        var newFile = square % 8 + file;
        var newRank = square / 8 + rank;
        return newFile is >= 0 and < 8 && newRank is >= 0 and < 8 ? newRank * 8 + newFile : -1;
    }
}
