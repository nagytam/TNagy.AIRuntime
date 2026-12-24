using System.Text;
using System.Text.RegularExpressions;

namespace TNagy.AIGameEngine.Games;

/// <summary>
/// Standard algebraic notation: writing a move the way players do (Nbd2, exd5, O-O, e8=Q+), and reading the move a model
/// answered with. Reading is tolerant: case, the capture sign, check signs, the 0 for O and a sentence around the move are
/// all accepted, as long as the move itself names exactly one legal move.
/// </summary>
public static partial class ChessNotation
{
    /// <summary>Writes a move in standard notation, with the check or mate sign. The legal moves settle the disambiguation.</summary>
    public static string San(Position position, ChessMove move, IReadOnlyList<ChessMove>? legal = null)
    {
        ArgumentNullException.ThrowIfNull(position);
        var piece = position[move.From];
        var kind = char.ToUpperInvariant(piece);
        string body;
        if (kind == 'K' && Math.Abs(move.To - move.From) == 2)
        {
            body = move.To > move.From ? "O-O" : "O-O-O";
        }
        else if (kind == 'P')
        {
            body = PawnBody(position, move);
        }
        else
        {
            body = PieceBody(position, move, kind, legal ?? position.LegalMoves());
        }

        var after = position.Play(move);
        if (!after.IsInCheck(after.WhiteToMove))
        {
            return body;
        }

        return after.LegalMoves().Count == 0 ? body + "#" : body + "+";
    }

    /// <summary>
    /// The legal move a text names, or null. The whole text is tried first; then each word of it, so an answer such as
    /// "I will play Nf3" still reads. Both UCI (g1f3) and standard notation are accepted.
    /// </summary>
    public static ChessMove? Parse(Position position, string? text, IReadOnlyList<ChessMove> legal)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(legal);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var names = legal.Select(move => ReadableAs(position, move, legal)).ToList();
        var whole = Find(names, Key(text)) ?? Loose(names, Key(text));
        if (whole is not null)
        {
            return whole;
        }

        Match? previous = null;
        foreach (Match word in Word().Matches(text))
        {
            var key = Key(word.Value);
            if (PieceOf(previous?.Value) is { } piece && ChessMove.ParseSquare(key) is not null)
            {
                // "Knight c6" names the knight's move, never the pawn move to c6.
                if (Find(names, piece + key) is { } named)
                {
                    return named;
                }
            }
            else if ((Find(names, key) ?? Loose(names, key)) is { } found)
            {
                return found;
            }

            previous = word;
        }

        return null;
    }

    private sealed record Candidate(ChessMove Move, string[] Keys, char Piece);

    /// <summary>The keys a move is read by: its standard notation, its long notation, and for a piece its letter with the long notation (Ng8f6).</summary>
    private static Candidate ReadableAs(Position position, ChessMove move, IReadOnlyList<ChessMove> legal)
    {
        var piece = char.ToLowerInvariant(position[move.From]);
        var keys = new List<string> { Key(San(position, move, legal)), Key(move.Uci) };
        if (piece != 'p')
        {
            keys.Add(Key(piece + move.Uci));
        }

        return new Candidate(move, keys.ToArray(), piece);
    }

    /// <summary>
    /// A piece move written with extra disambiguation the legal notation does not need (Nbc6 for Nc6). It is read only when
    /// exactly one legal move of that piece reaches the square, so an ambiguous answer is still rejected.
    /// </summary>
    private static ChessMove? Loose(IEnumerable<Candidate> names, string key)
    {
        if (key.Length is < 3 or > 5 || key[0] is not ('n' or 'b' or 'r' or 'q' or 'k'))
        {
            return null;
        }

        var square = key[^2..];
        var reaching = names.Where(candidate => candidate.Piece == key[0] && ChessMove.SquareName(candidate.Move.To) == square).ToList();
        return reaching.Count == 1 ? reaching[0].Move : null;
    }

    /// <summary>The piece letter a piece name stands for, such as n for "knight", or null when the word is not a piece name.</summary>
    private static char? PieceOf(string? word) => word?.ToLowerInvariant() switch
    {
        "knight" => 'n',
        "bishop" => 'b',
        "rook" => 'r',
        "queen" => 'q',
        "king" => 'k',
        _ => null,
    };

    /// <summary>The letters and digits of a move, lower case, with O written as 0 removed: "O-O" and "0-0" both give "oo".</summary>
    public static string Key(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).Select(c => c == '0' ? 'o' : c).ToArray());

    [GeneratedRegex(@"[A-Za-z0-9][A-Za-z0-9=+#\-]*")]
    private static partial Regex Word();

    private static ChessMove? Find(IEnumerable<Candidate> names, string key)
    {
        if (key.Length == 0)
        {
            return null;
        }

        // A key that names two legal moves, such as Nd2 when two knights reach d2, does not name a move.
        var found = names.Where(candidate => candidate.Keys.Contains(key)).Select(candidate => candidate.Move).Distinct().ToList();
        return found.Count == 1 ? found[0] : null;
    }

    private static string PawnBody(Position position, ChessMove move)
    {
        var text = new StringBuilder();
        var capture = position[move.To] != Position.Empty || move.To == position.EnPassant;
        if (capture)
        {
            text.Append((char)('a' + move.From % 8)).Append('x');
        }

        text.Append(ChessMove.SquareName(move.To));
        if (move.Promotion != '\0')
        {
            text.Append('=').Append(char.ToUpperInvariant(move.Promotion));
        }

        return text.ToString();
    }

    private static string PieceBody(Position position, ChessMove move, char kind, IReadOnlyList<ChessMove> legal)
    {
        var piece = position[move.From];
        var text = new StringBuilder().Append(kind);
        var rivals = legal
            .Where(other => other.To == move.To && other.From != move.From && position[other.From] == piece)
            .Select(other => other.From)
            .ToList();
        if (rivals.Count > 0)
        {
            var sameFile = rivals.Any(square => square % 8 == move.From % 8);
            var sameRank = rivals.Any(square => square / 8 == move.From / 8);
            if (!sameFile)
            {
                text.Append((char)('a' + move.From % 8));
            }
            else if (!sameRank)
            {
                text.Append(move.From / 8 + 1);
            }
            else
            {
                text.Append(ChessMove.SquareName(move.From));
            }
        }

        if (position[move.To] != Position.Empty)
        {
            text.Append('x');
        }

        text.Append(ChessMove.SquareName(move.To));
        return text.ToString();
    }
}
