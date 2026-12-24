using TNagy.AIGameEngine.Games;

namespace TNagy.AIGameEngine;

public enum GameKind
{
    Chess,
    Go,
    Checkers,
    Reversi,
    Gomoku,
    ConnectFour,
    NineMensMorris,
    Backgammon,
    Xiangqi,
    Shogi,
}

/// <summary>The games the engine knows.</summary>
public static class GameCatalog
{
    public static IReadOnlyList<GameKind> All { get; } = Enum.GetValues<GameKind>();

    /// <summary>A new game. The random source is used by games with dice, so a seeded one replays a game.</summary>
    public static BoardGame Create(GameKind kind, Random? random = null) => kind switch
    {
        GameKind.Chess => new ChessGame(),
        GameKind.Go => new GoGame(),
        GameKind.Checkers => new CheckersGame(),
        GameKind.Reversi => new ReversiGame(),
        GameKind.Gomoku => new GomokuGame(),
        GameKind.ConnectFour => new ConnectFourGame(),
        GameKind.NineMensMorris => new NineMensMorrisGame(),
        GameKind.Backgammon => new BackgammonGame(random),
        GameKind.Xiangqi => new XiangqiGame(),
        GameKind.Shogi => new ShogiGame(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
