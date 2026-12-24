using Microsoft.VisualStudio.TestTools.UnitTesting;
using TNagy.AIGameEngine.Games;

namespace TNagy.AIGameEngine.Tests;

[TestClass]
public class GoRulesTests
{
    private static GoGame Play(params string[] moves)
    {
        var game = new GoGame();
        foreach (var move in moves)
        {
            game.Play(move);
        }

        return game;
    }

    [TestMethod]
    public void AnEmptyBoardOffersEveryPointAndAPass() =>
        Assert.AreEqual(GoGame.Size * GoGame.Size + 1, new GoGame().LegalMoves.Count);

    [TestMethod]
    public void ASurroundedStoneIsCapturedAndCounted()
    {
        var game = Play("A2", "A1", "D5", "H8", "B1");

        Assert.AreEqual(1, game.BlackCaptures);
        Assert.AreEqual(0, game.WhiteCaptures);
    }

    [TestMethod]
    public void AStoneWithNoLibertyIsIllegalUnlessItCaptures() =>
        Assert.IsNull(Play("H8", "A2", "H7", "B1").ParseMove("A1"));

    [TestMethod]
    public void RecapturingAtOnceIsIllegal()
    {
        var game = Play("F4", "C4", "E5", "D5", "E3", "D3", "I9", "E4", "D4");

        Assert.AreEqual(1, game.BlackCaptures);
        Assert.IsNull(game.ParseMove("E4"));
    }

    [TestMethod]
    public void TwoPassesEndTheGameAndTheEmptyBoardGoesToWhiteOnKomi()
    {
        var game = Play("pass", "pass");

        Assert.AreEqual(GameResult.SecondWon, game.Result);
        StringAssert.StartsWith(game.Reason, "two passes");
    }

    [TestMethod]
    public void CoordinatesAreReadFromTheFirstWordThatNamesALegalMove()
    {
        var game = new GoGame();

        Assert.AreEqual("D4", game.ParseMove("D4.")?.Notation);
        Assert.AreEqual("E5", game.ParseMove("I play e5")?.Notation);
        Assert.IsNull(game.ParseMove("Nf3"));
        Assert.IsNull(game.ParseMove("J9"));
    }
}
