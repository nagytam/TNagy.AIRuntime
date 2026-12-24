using TNagy.AIGameEngine.Games;

namespace TNagy.AIGameEngine.Tests;

internal static class ChessTestHelpers
{
    /// <summary>A move in long algebraic notation, such as e2e4 or a7a8q.</summary>
    public static ChessMove Move(string uci) =>
        new(ChessMove.ParseSquare(uci[..2])!.Value, ChessMove.ParseSquare(uci.Substring(2, 2))!.Value, uci.Length > 4 ? uci[4] : '\0');

    /// <summary>Plays the moves in order on a new game from the given position.</summary>
    public static ChessGame Play(string[] uciMoves, Position? start = null)
    {
        var game = new ChessGame(start);
        foreach (var uci in uciMoves)
        {
            var move = Move(uci);
            game.Play(game.LegalMoves.Single(candidate =>
                candidate.From == ChessGame.Flip(move.From) && candidate.To == ChessGame.Flip(move.To) && candidate.Promotion == move.Promotion));
        }

        return game;
    }
}
