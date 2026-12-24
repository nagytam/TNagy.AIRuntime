using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace TNagy.AIGameEngine.Tests;

[TestClass]
public class AIGameEngineTests
{
    private sealed class ScriptedClient(params string[] replies) : IChatClient
    {
        private readonly Queue<string> _replies = new(replies);

        public List<List<ChatMessage>> Calls { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls.Add(messages.ToList());
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, _replies.Count > 0 ? _replies.Dequeue() : "nonsense")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    [TestMethod]
    public async Task TheModelGetsTheRulesTheStateAndTheLegalMoves()
    {
        var client = new ScriptedClient("I play Nf3.");
        var game = GameCatalog.Create(GameKind.Chess);

        var result = await new AIGameEngine(client).NextMoveAsync(game);

        Assert.AreEqual("Nf3", result.Move?.Notation);
        StringAssert.Contains(client.Calls[0][0].Text, "Checkmate wins");
        StringAssert.Contains(client.Calls[0][1].Text, "FEN: rnbqkbnr");
        StringAssert.Contains(client.Calls[0][1].Text, "Legal moves:");
        Assert.AreEqual(0, game.History.Count, "The engine does not play the move itself.");
    }

    [TestMethod]
    public async Task AnIllegalAnswerIsSentBackAndOnlyALegalMoveIsReturned()
    {
        var client = new ScriptedClient("Ke2", "e4");

        var result = await new AIGameEngine(client).NextMoveAsync(GameCatalog.Create(GameKind.Chess));

        Assert.AreEqual("e4", result.Move?.Notation);
        Assert.AreEqual(1, result.IllegalAttempts);
        StringAssert.Contains(client.Calls[1][^1].Text, "\"Ke2\" is not a legal move");
    }

    [TestMethod]
    public async Task AModelThatNeverNamesALegalMoveGivesNone()
    {
        var client = new ScriptedClient();

        var result = await new AIGameEngine(client).NextMoveAsync(GameCatalog.Create(GameKind.Go));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(3, result.IllegalAttempts);
        Assert.AreEqual(3, client.Calls.Count);
    }

    [TestMethod]
    public async Task EveryGameDescribesItself()
    {
        foreach (var kind in GameCatalog.All)
        {
            var game = GameCatalog.Create(kind, new Random(1));
            var client = new ScriptedClient(game.LegalMoves[0].Notation);

            var result = await new AIGameEngine(client).NextMoveAsync(game);

            Assert.AreEqual(game.LegalMoves[0], result.Move, kind.ToString());
        }
    }
}
