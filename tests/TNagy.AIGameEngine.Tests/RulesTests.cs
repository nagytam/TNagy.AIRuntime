using Microsoft.VisualStudio.TestTools.UnitTesting;
using TNagy.AIGameEngine.Games;

namespace TNagy.AIGameEngine.Tests;

[TestClass]
public class RulesTests
{
    /// <summary>The number of move sequences of a length. Published counts exist for several games.</summary>
    private static long Perft(BoardGame game, int depth)
    {
        if (depth == 1)
        {
            return game.LegalMoves.Count;
        }

        long total = 0;
        foreach (var move in game.LegalMoves)
        {
            var next = game.Clone();
            next.Play(move);
            total += Perft(next, depth - 1);
        }

        return total;
    }

    [TestMethod]
    [DataRow(GameKind.Chess, 3, 8902L)]
    [DataRow(GameKind.Checkers, 5, 7361L)]
    [DataRow(GameKind.Reversi, 5, 1396L)]
    [DataRow(GameKind.Xiangqi, 3, 79666L)]
    [DataRow(GameKind.Shogi, 3, 25470L)]
    [DataRow(GameKind.ConnectFour, 4, 2401L)]
    [DataRow(GameKind.NineMensMorris, 3, 12144L)]
    public void TheMoveCountsMatchTheKnownValues(GameKind kind, int depth, long expected) =>
        Assert.AreEqual(expected, Perft(GameCatalog.Create(kind), depth));

    [TestMethod]
    [DataRow("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1", 2039L)]
    [DataRow("8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1", 191L)]
    public void ChessHandlesCastlingEnPassantAndPins(string fen, long expected) =>
        Assert.AreEqual(expected, Perft(new ChessGame(Position.FromFen(fen)), 2));

    [TestMethod]
    public void EveryGameCanBePlayedToTheEndByRandomMoves()
    {
        foreach (var kind in GameCatalog.All)
        {
            for (var seed = 0; seed < 3; seed++)
            {
                var random = new Random(seed);
                var game = GameCatalog.Create(kind, new Random(seed + 100));
                for (var ply = 0; game.Result == GameResult.Ongoing; ply++)
                {
                    Assert.IsTrue(ply < 3000, $"{kind} did not end.");
                    var legal = game.LegalMoves;
                    Assert.IsTrue(legal.Count > 0, $"{kind} has no legal move but goes on.");
                    Assert.AreEqual(legal.Count, legal.Select(move => move.Notation).Distinct().Count(), $"{kind} has two moves with one name.");
                    var choice = legal[random.Next(legal.Count)];
                    Assert.AreEqual(choice, game.ParseMove(choice.Notation), $"{kind} does not read {choice.Notation}.");
                    var view = game.View;
                    Assert.AreEqual(view.Width * view.Height, view.Cells.Count);
                    game.Play(choice);
                }

                Assert.AreNotEqual(string.Empty, game.Reason);
                Assert.AreEqual(0, game.LegalMoves.Count);
            }
        }
    }

    [TestMethod]
    public void AnIllegalMoveIsRefused()
    {
        var game = GameCatalog.Create(GameKind.Chess);
        Assert.ThrowsExactly<ArgumentException>(() => game.Play("e5"));
        Assert.ThrowsExactly<ArgumentException>(() => game.Play(new GameMove("e4", 0, 1)));
    }

    [TestMethod]
    public void ChessKnowsCheckmate()
    {
        var game = new ChessGame();
        foreach (var move in new[] { "f3", "e5", "g4", "Qh4#" })
        {
            game.Play(move);
        }

        Assert.AreEqual(GameResult.SecondWon, game.Result);
        Assert.AreEqual("checkmate", game.Reason);
    }

    [TestMethod]
    public void GoCapturesAndForbidsTheImmediateRecapture()
    {
        var game = new GoGame();
        foreach (var move in new[] { "B2", "C2", "A1", "D1", "C1", "B1" })
        {
            game.Play(move);
        }

        Assert.AreEqual(1, game.WhiteCaptures);
        Assert.IsNull(game.ParseMove("C1"));
    }

    [TestMethod]
    public void BackgammonUsesAsManyDiceAsItCan()
    {
        var game = new BackgammonGame(new Random(1));
        var side = game.ToMove;
        var dice = game.Dice.Count;

        game.Play(game.LegalMoves[0]);

        Assert.AreEqual(side, game.ToMove);
        Assert.AreEqual(dice - 1, game.Dice.Count);
    }
}
