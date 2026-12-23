using Microsoft.Extensions.AI;
using TNagy.AIRuntime;

namespace TNagy.AIRuntime.Benchmarks.Iq;

/// <summary>One question sent to a model and what came back. <see cref="Choice"/> is null when no option was named.</summary>
public sealed record IqExchange(int Question, string? Reply, int? Choice, bool Correct, string Outcome);

/// <summary>The result of one model: its IQ estimate, its profile by area and the communication behind it.</summary>
public sealed record IqModelResult(
    string Provider,
    string Model,
    long SizeBytes,
    string? Family,
    string? ParameterSize,
    string? Quantization,
    int Answered,
    int Correct,
    int Total,
    IqResult? Score,
    IReadOnlyList<IqAreaScore> Areas,
    TimeSpan Took,
    string? Note,
    IReadOnlyList<IqExchange> Exchanges);

/// <summary>
/// Asks a model every question of the bank, one at a time, and scores its answers. The model gets a system prompt and the
/// question with lettered options, and is asked to reply with the letter only. A reply without a letter, a timeout and a
/// failed request all count as wrong. Reasoning is switched off, so the answer is the model's first reply, as a person
/// answering quickly would give it.
/// </summary>
public static class IqRunner
{
    /// <summary>The instruction that asks the model for one letter and nothing else.</summary>
    public const string SystemPrompt = "You are taking an IQ test. Reply with the letter of the one correct option and nothing else.";

    /// <summary>Consecutive failed requests (not timeouts) after which a model is treated as unable to take the test.</summary>
    private const int MaxConsecutiveFailures = 3;

    /// <summary>The question as the model is asked it: its number, its text, and its lettered options.</summary>
    public static string Question(int index)
    {
        var item = IqBank.Items[index];
        var options = string.Join("\n", item.Options.Select((option, position) => $"{IqBank.Letter(position)}) {option}"));
        return $"Question {index + 1} of {IqBank.Items.Count}.\n{item.Question}\n{options}\nAnswer with the letter of the correct option.";
    }

    /// <summary>Asks the model every question and scores its letter answers, stopping after three failures in a row.</summary>
    public static async Task<IqModelResult> RunAsync(
        ILocalModelProvider provider,
        LocalModelInfo model,
        TimeSpan questionTimeout,
        int limit,
        Action<int, bool> progress,
        CancellationToken cancellationToken)
    {
        var questions = Math.Min(limit, IqBank.Items.Count);
        var exchanges = new List<IqExchange>();
        var marks = new List<bool>();
        var answered = 0;
        var consecutiveFailures = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string? note = null;

        IChatClient chat;
        try
        {
            chat = provider.CreateChatClient(model.Name, new ChatClientOptions { ReasoningEffort = ReasoningEffort.None });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Failed(provider, model, clock.Elapsed, "Could not create a chat client: " + exception.Message);
        }

        for (var index = 0; index < questions; index++)
        {
            var item = IqBank.Items[index];
            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, SystemPrompt),
                new(ChatRole.User, Question(index)),
            };

            string? reply = null;
            string outcome;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(questionTimeout);
                var response = await chat.GetResponseAsync(
                    messages,
                    new ChatOptions { Temperature = 0, MaxOutputTokens = 32 },
                    timeout.Token);
                reply = response.Text;
                consecutiveFailures = 0;
                outcome = "Answered";
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                consecutiveFailures = 0;
                outcome = "Timed out";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                consecutiveFailures++;
                outcome = "Failed: " + exception.Message;
                if (consecutiveFailures >= MaxConsecutiveFailures)
                {
                    note = $"Stopped after {MaxConsecutiveFailures} failed requests in a row; last error: {exception.Message}";
                    exchanges.Add(new IqExchange(index + 1, null, null, false, outcome));
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }

            var choice = IqAnswer.Parse(reply, item.Options.Count);
            if (choice is not null)
            {
                answered++;
            }

            var correct = choice == item.Answer;
            marks.Add(correct);
            exchanges.Add(new IqExchange(
                index + 1,
                reply,
                choice,
                correct,
                choice is null && outcome == "Answered" ? "No option named" : outcome));
            progress(index + 1, correct);
        }

        clock.Stop();
        if (marks.Count == 0)
        {
            return Failed(provider, model, clock.Elapsed, note ?? "No question was answered.");
        }

        var items = IqBank.Items.Take(marks.Count).ToList();
        var score = IqScore.Estimate(items, marks);
        return new IqModelResult(
            provider.DisplayName,
            model.Name,
            model.SizeBytes,
            model.Family,
            model.ParameterSize,
            model.Quantization,
            answered,
            marks.Count(right => right),
            marks.Count,
            score,
            IqAreas.Profile(items, marks),
            clock.Elapsed,
            note ?? (marks.Count < questions ? "Test ended early" : null),
            exchanges);
    }

    /// <summary>A result that records a model which could not be scored, with the reason.</summary>
    public static IqModelResult Failed(ILocalModelProvider provider, LocalModelInfo model, TimeSpan took, string note) =>
        new(provider.DisplayName, model.Name, model.SizeBytes, model.Family, model.ParameterSize, model.Quantization,
            0, 0, 0, null, [], took, note, []);
}
