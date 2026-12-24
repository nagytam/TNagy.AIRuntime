using Microsoft.VisualStudio.TestTools.UnitTesting;
using TNagy.AIGameEngine.Games;

namespace TNagy.AIGameEngine.Tests;

[TestClass]
public class ChessRulesTests
{
    /// <summary>"Kiwipete": a position that exercises castling, en passant and promotion in the move counts.</summary>
    private const string Kiwipete = "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";

    [TestMethod]
    [DataRow(Position.StartFen, 1, 20)]
    [DataRow(Position.StartFen, 2, 400)]
    [DataRow(Position.StartFen, 3, 8902)]
    [DataRow(Kiwipete, 1, 48)]
    [DataRow(Kiwipete, 2, 2039)]
    public void PerftMatchesKnownCounts(string fen, int depth, long expected) =>
        Assert.AreEqual(expected, Perft(Position.FromFen(fen), depth));

    [TestMethod]
    public void FenRoundTripKeepsEveryField()
    {
        Assert.AreEqual(Position.StartFen, Position.FromFen(Position.StartFen).ToFen());
        Assert.AreEqual(Kiwipete, Position.FromFen(Kiwipete).ToFen());
    }

    [TestMethod]
    public void FoolsMateIsCheckmate()
    {
        var game = ChessTestHelpers.Play(["f2f3", "e7e5", "g2g4", "d8h4"]);

        Assert.AreEqual(GameResult.SecondWon, game.Result);
        Assert.AreEqual("checkmate", game.Reason);
        Assert.AreEqual("Qh4#", game.History[^1].Notation);
    }

    [TestMethod]
    public void BareKingWithNoMovesIsStalemate()
    {
        var game = new ChessGame(Position.FromFen("7k/5Q2/6K1/8/8/8/8/8 b - - 0 1"));

        Assert.AreEqual(GameResult.Draw, game.Result);
        Assert.AreEqual("stalemate", game.Reason);
    }

    [TestMethod]
    public void CapturingTheLastBishopLeavesKnightAgainstKingADraw()
    {
        var game = ChessTestHelpers.Play(["e1d2"], Position.FromFen("4k3/8/8/8/8/8/3b4/4K2N w - - 0 1"));

        Assert.AreEqual(GameResult.Draw, game.Result);
        Assert.AreEqual("insufficient material", game.Reason);
    }

    [TestMethod]
    public void HundredHalfmovesWithoutCaptureOrPawnMoveIsADraw()
    {
        var game = ChessTestHelpers.Play(["a1a2"], Position.FromFen("4k3/8/8/8/8/8/8/R3K3 w - - 99 80"));

        Assert.AreEqual(GameResult.Draw, game.Result);
        Assert.AreEqual("fifty-move rule", game.Reason);
    }

    [TestMethod]
    public void ThirdRepetitionOfAPositionIsADraw()
    {
        var cycle = new[] { "g1f3", "g8f6", "f3g1", "f6g8" };
        var game = ChessTestHelpers.Play([.. cycle, .. cycle]);

        Assert.AreEqual(GameResult.Draw, game.Result);
        Assert.AreEqual("threefold repetition", game.Reason);
    }

    [TestMethod]
    public void KingSideCastlingMovesTheRook()
    {
        var game = ChessTestHelpers.Play(["e1g1"], Position.FromFen("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1"));

        Assert.AreEqual('R', game.Current[5]);
        Assert.AreEqual('K', game.Current[6]);
        Assert.AreEqual(Position.Empty, game.Current[7]);
        Assert.AreEqual("O-O", game.History[0].Notation);
    }

    [TestMethod]
    public void CastlingThroughAnAttackedSquareIsIllegal()
    {
        var legal = Position.FromFen("r3k2r/8/8/8/8/8/5r2/R3K2R w KQkq - 0 1").LegalMoves();

        Assert.IsFalse(legal.Contains(ChessTestHelpers.Move("e1g1")));
        Assert.IsTrue(legal.Contains(ChessTestHelpers.Move("e1c1")));
    }

    [TestMethod]
    public void EnPassantCaptureRemovesThePawnBehind()
    {
        var position = Position.FromFen("4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1");
        var game = ChessTestHelpers.Play(["e5d6"], position);

        Assert.AreEqual("exd6", game.History[0].Notation);
        Assert.AreEqual(Position.Empty, game.Current[ChessMove.ParseSquare("d5")!.Value]);
    }

    [TestMethod]
    public void PawnPromotionOffersEveryPiece()
    {
        var legal = Position.FromFen("4k3/P7/8/8/8/8/8/4K3 w - - 0 1").LegalMoves();

        foreach (var piece in "qrbn")
        {
            Assert.IsTrue(legal.Contains(ChessTestHelpers.Move("a7a8" + piece)));
        }
    }

    [TestMethod]
    public void PinnedPieceCannotLeaveTheKingInCheck()
    {
        // The bishop on e2 is pinned by the rook on e8 against the king on e1.
        var legal = Position.FromFen("4r1k1/8/8/8/8/8/4B3/4K3 w - - 0 1").LegalMoves();

        Assert.IsFalse(legal.Any(move => move.From == ChessTestHelpers.Move("e2d3").From));
    }

    private static long Perft(Position position, int depth)
    {
        if (depth == 0)
        {
            return 1;
        }

        var moves = position.LegalMoves();
        if (depth == 1)
        {
            return moves.Count;
        }

        long total = 0;
        foreach (var move in moves)
        {
            total += Perft(position.Play(move), depth - 1);
        }

        return total;
    }
}
