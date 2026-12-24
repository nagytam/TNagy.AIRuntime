using Microsoft.VisualStudio.TestTools.UnitTesting;
using TNagy.AIGameEngine.Games;

namespace TNagy.AIGameEngine.Tests;

[TestClass]
public class NotationTests
{
    [TestMethod]
    public void PawnAndKnightMovesAreWrittenAsPlayersWriteThem()
    {
        var start = Position.Start;
        var legal = start.LegalMoves();

        Assert.AreEqual("e4", ChessNotation.San(start, ChessTestHelpers.Move("e2e4"), legal));
        Assert.AreEqual("Nf3", ChessNotation.San(start, ChessTestHelpers.Move("g1f3"), legal));
    }

    [TestMethod]
    public void CapturesAndPromotionsAreMarked()
    {
        var capture = Position.FromFen("4k3/8/8/3p4/4P3/8/8/4K3 w - - 0 1");
        Assert.AreEqual("exd5", ChessNotation.San(capture, ChessTestHelpers.Move("e4d5")));

        var promotion = Position.FromFen("4k3/P7/8/8/8/8/8/4K3 w - - 0 1");
        Assert.AreEqual("a8=Q+", ChessNotation.San(promotion, ChessTestHelpers.Move("a7a8q")));
    }

    [TestMethod]
    public void RookDisambiguationUsesTheFileWhenTheFilesDiffer()
    {
        var position = Position.FromFen("4k3/8/8/8/8/8/8/R6R w - - 0 1");

        Assert.AreEqual("Rad1", ChessNotation.San(position, ChessTestHelpers.Move("a1d1")));
        Assert.AreEqual("Rhd1", ChessNotation.San(position, ChessTestHelpers.Move("h1d1")));
    }

    [TestMethod]
    public void CheckAndMateSignsAreAdded()
    {
        var game = ChessTestHelpers.Play(["f2f3", "e7e5", "g2g4"]);

        Assert.AreEqual("Qh4#", ChessNotation.San(game.Current, ChessTestHelpers.Move("d8h4")));
    }

    [TestMethod]
    public void CastlingIsWrittenAsOOAndOOO()
    {
        var position = Position.FromFen("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1");

        Assert.AreEqual("O-O", ChessNotation.San(position, ChessTestHelpers.Move("e1g1")));
        Assert.AreEqual("O-O-O", ChessNotation.San(position, ChessTestHelpers.Move("e1c1")));
    }

    [TestMethod]
    [DataRow("e2e4", "e2e4")]
    [DataRow("e4", "e2e4")]
    [DataRow("Nf3", "g1f3")]
    [DataRow("nf3", "g1f3")]
    [DataRow("g1f3", "g1f3")]
    [DataRow("I would play Nf3, a sound developing move.", "g1f3")]
    [DataRow("Nf3.", "g1f3")]
    public void ReadsTheMoveInTheAnswerTolerantly(string answer, string expectedUci)
    {
        var start = Position.Start;
        var move = ChessNotation.Parse(start, answer, start.LegalMoves());

        Assert.AreEqual(ChessTestHelpers.Move(expectedUci), move);
    }

    [TestMethod]
    [DataRow("Knight c6", "b8c6")]
    [DataRow("Nbc6", "b8c6")]
    [DataRow("Ng8-f6", "g8f6")]
    public void ReadsAPieceMoveTheWayItIsNamed(string answer, string expectedUci)
    {
        var position = Position.FromFen("rnbqkbnr/pppp1ppp/8/4p3/4P3/5N2/PPPP1PPP/RNBQKB1R b KQkq - 1 2");

        Assert.AreEqual(ChessTestHelpers.Move(expectedUci), ChessNotation.Parse(position, answer, position.LegalMoves()));
    }

    [TestMethod]
    public void AnAmbiguousDisambiguationIsNotAMove()
    {
        // Both knights reach d2 when the other knight is written with the file b; "Nd2" alone is ambiguous too.
        var position = Position.FromFen("4k3/8/8/8/8/8/8/1N3N1K w - - 0 1");

        Assert.IsNull(ChessNotation.Parse(position, "Nd2", position.LegalMoves()));
    }

    [TestMethod]
    public void ReadsCastlingWithZeros()
    {
        var position = Position.FromFen("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1");

        Assert.AreEqual(ChessTestHelpers.Move("e1g1"), ChessNotation.Parse(position, "0-0", position.LegalMoves()));
    }

    [TestMethod]
    public void AnIllegalOrEmptyAnswerIsNotAMove()
    {
        var start = Position.Start;

        Assert.IsNull(ChessNotation.Parse(start, "Nf6", start.LegalMoves()));
        Assert.IsNull(ChessNotation.Parse(start, "   ", start.LegalMoves()));
        Assert.IsNull(ChessNotation.Parse(start, null, start.LegalMoves()));
    }
}
