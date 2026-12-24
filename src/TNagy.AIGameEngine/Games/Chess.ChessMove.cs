namespace TNagy.AIGameEngine.Games;

/// <summary>
/// A move from one square to another. Squares are numbered 0 (a1) to 63 (h8), rank by rank. The promotion is the lower
/// case letter of the piece the pawn becomes (q, r, b or n), or '\0' when no piece is promoted.
/// </summary>
public readonly record struct ChessMove(int From, int To, char Promotion = '\0')
{
    /// <summary>The move in long algebraic notation, such as e2e4 or e7e8q.</summary>
    public string Uci => SquareName(From) + SquareName(To) + (Promotion == '\0' ? string.Empty : Promotion.ToString());

    public static string SquareName(int square) => $"{(char)('a' + square % 8)}{square / 8 + 1}";

    /// <summary>The square of a name such as e4, or null when the text is not a square.</summary>
    public static int? ParseSquare(string text)
    {
        if (text is not { Length: 2 } || text[0] is < 'a' or > 'h' || text[1] is < '1' or > '8')
        {
            return null;
        }

        return (text[1] - '1') * 8 + (text[0] - 'a');
    }
}
