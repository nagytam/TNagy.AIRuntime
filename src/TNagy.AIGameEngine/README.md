# TNagy.AIGameEngine

Board game rules and an engine that asks an AI model for the next move and returns only legal moves.

Games: Chess, Go (9×9), Checkers, Reversi, Gomoku, Connect Four, Nine Men's Morris, Backgammon, Xiangqi and Shogi.
The package depends only on `Microsoft.Extensions.AI.Abstractions`, so it also runs in Blazor WebAssembly.

```csharp
var game = GameCatalog.Create(GameKind.Chess);
var engine = new TNagy.AIGameEngine.AIGameEngine(chatClient); // any IChatClient

while (game.Result == GameResult.Ongoing)
{
    var answer = await engine.NextMoveAsync(game);
    if (answer.Move is not { } move)
    {
        game.Forfeit(game.ToMove, "no legal move");
        break;
    }

    game.Play(move);
}
```

For every move the model gets the rules, the current position, the moves played and the legal moves. An answer that
names no legal move is sent back with the legal moves, up to `AIGameEngineOptions.MaxAttempts` times (3 by default).
`AIMoveResult.Move` is always one of `game.LegalMoves`, or null.

With a local model from `TNagy.AIRuntime`, pass its `IChatClient` to the engine.

Rule notes: a turn with several parts (a multiple jump, a removal after a mill, each die in backgammon) is played one
step at a time by the same side. Backgammon has no doubling cube or gammon scoring. Shogi has no entering-king scoring.
Gomoku is freestyle.
