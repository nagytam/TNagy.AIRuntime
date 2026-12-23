using System.ClientModel;
using System.Net;
using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using TNagy.AIRuntime.Ollama;
using TNagy.AIRuntime.OpenAICompatible;

namespace TNagy.AIRuntime.Tests;

/// <summary>Chat completion answered by the fake server.</summary>
internal static class Completions
{
    public const string Text = """
        {"id":"c1","object":"chat.completion","created":0,"model":"m",
         "choices":[{"index":0,"message":{"role":"assistant","content":"hi"},"finish_reason":"stop"}],
         "usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}
        """;

    /// <summary>The same answer as a server-sent event stream, for requests with "stream": true.</summary>
    public const string Stream = """
        data: {"id":"c1","object":"chat.completion.chunk","created":0,"model":"m","choices":[{"index":0,"delta":{"role":"assistant","content":"hi"},"finish_reason":null}]}

        data: {"id":"c1","object":"chat.completion.chunk","created":0,"model":"m","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

        data: [DONE]


        """;

    /// <summary>A success answer in the form the request asked for.</summary>
    public static HttpResponseMessage Answer(HttpRequestMessage request)
    {
        if (request.Content!.ReadAsStringAsync().GetAwaiter().GetResult().Contains("\"stream\":true"))
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Stream, System.Text.Encoding.UTF8, "text/event-stream") };
        }

        return FakeHandler.Json(Text);
    }

    public static AIFunction Tool() => AIFunctionFactory.Create(() => "noon", "get_time", "Returns the time");
}

[TestClass]
public class ChatClientOptionsTests
{
    /// <summary>Ollama-style server: answers the version, and every chat request with tools is refused with <paramref name="refusal"/>.</summary>
    private static FakeHandler RefusesTools(HttpStatusCode refusal) => FakeHandler.OllamaWith(r =>
        r.RequestUri!.AbsolutePath == "/v1/chat/completions"
            ? (r.Content!.ReadAsStringAsync().GetAwaiter().GetResult().Contains("\"tools\"")
                ? FakeHandler.Json("""{"error":"refused"}""", refusal)
                : Completions.Answer(r))
            : null);

    private static OllamaProvider Ollama(HttpMessageHandler handler) =>
        new(new OllamaOptions { AutoStartServer = false, ExecutablePath = "/tnagy/missing/ollama" }, httpClient: new HttpClient(handler));

    private static int ChatRequests(FakeHandler handler) =>
        handler.Requests.Count(r => r == "POST /v1/chat/completions");

    [TestMethod]
    [DataRow(HttpStatusCode.BadRequest)]
    [DataRow(HttpStatusCode.InternalServerError)]
    public async Task Ollama_sends_the_request_again_without_tools_on_400_and_500(HttpStatusCode refusal)
    {
        var handler = RefusesTools(refusal);
        using var provider = Ollama(handler);
        var chat = provider.CreateChatClient("m");

        var response = await chat.GetResponseAsync("hello", new ChatOptions { Tools = [Completions.Tool()] });

        Assert.AreEqual("hi", response.Text);
        Assert.AreEqual(2, ChatRequests(handler));
        StringAssert.Contains(handler.Bodies[0], "\"tools\"");
        Assert.IsFalse(handler.Bodies[1].Contains("\"tools\""), "The retry must carry no tool definitions.");
    }

    [TestMethod]
    public async Task Ollama_fallback_is_off_when_the_options_say_so()
    {
        var handler = RefusesTools(HttpStatusCode.InternalServerError);
        using var provider = Ollama(handler);
        var chat = provider.CreateChatClient("m", new ChatClientOptions { RetryWithoutToolsOnServerError = false });

        var ex = await Assert.ThrowsExactlyAsync<ClientResultException>(() =>
            chat.GetResponseAsync("hello", new ChatOptions { Tools = [Completions.Tool()] }));

        Assert.AreEqual(500, ex.Status);
        Assert.AreEqual(1, ChatRequests(handler));
    }

    [TestMethod]
    public async Task Ollama_fallback_also_serves_the_streaming_path()
    {
        var handler = RefusesTools(HttpStatusCode.InternalServerError);
        using var provider = Ollama(handler);
        var chat = provider.CreateChatClient("m");

        var text = new System.Text.StringBuilder();
        await foreach (var update in chat.GetStreamingResponseAsync("hello", new ChatOptions { Tools = [Completions.Tool()] }))
        {
            text.Append(update.Text);
        }

        Assert.AreEqual(2, ChatRequests(handler));
        StringAssert.Contains(text.ToString(), "hi");
    }

    [TestMethod]
    public async Task Ollama_without_tools_is_not_retried()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/v1/chat/completions"
            ? FakeHandler.Json("""{"error":"refused"}""", HttpStatusCode.InternalServerError)
            : null);
        using var provider = Ollama(handler);
        var chat = provider.CreateChatClient("m");

        await Assert.ThrowsExactlyAsync<ClientResultException>(() => chat.GetResponseAsync("hello"));

        Assert.AreEqual(1, ChatRequests(handler));
    }

    [TestMethod]
    public async Task Loopback_servers_do_not_retry_by_default()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/v1/chat/completions"
            ? FakeHandler.Json("""{"error":"loading"}""", HttpStatusCode.InternalServerError)
            : null);
        using var provider = Ollama(handler);

        await Assert.ThrowsExactlyAsync<ClientResultException>(() => provider.CreateChatClient("m").GetResponseAsync("hello"));

        Assert.AreEqual(1, ChatRequests(handler), "A model that is still loading must answer at once, without retries.");
    }

    [TestMethod]
    public async Task MaxRetries_sets_the_number_of_retries()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/v1/chat/completions"
            ? FakeHandler.Json("""{"error":"busy"}""", HttpStatusCode.ServiceUnavailable)
            : null);
        using var provider = Ollama(handler);
        var chat = provider.CreateChatClient("m", new ChatClientOptions { MaxRetries = 1 });

        await Assert.ThrowsExactlyAsync<ClientResultException>(() => chat.GetResponseAsync("hello"));

        Assert.AreEqual(2, ChatRequests(handler), "One request and one retry.");
    }

    [TestMethod]
    public async Task ReasoningEffort_is_sent_as_the_request_reasoning_effort()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/v1/chat/completions"
            ? FakeHandler.Json(Completions.Text)
            : null);
        using var provider = Ollama(handler);
        var chat = provider.CreateChatClient("m", new ChatClientOptions { ReasoningEffort = ReasoningEffort.None });

        await chat.GetResponseAsync("hello");

        StringAssert.Contains(handler.Bodies.Single(), "\"reasoning_effort\":\"none\"");
    }

    [TestMethod]
    public async Task ReasoningEffort_is_not_sent_when_not_configured()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/v1/chat/completions"
            ? FakeHandler.Json(Completions.Text)
            : null);
        using var provider = Ollama(handler);

        await provider.CreateChatClient("m").GetResponseAsync("hello");

        Assert.IsFalse(handler.Bodies.Single().Contains("reasoning_effort"));
    }

    [TestMethod]
    public async Task OpenAICompatible_does_not_retry_without_tools_by_default()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json("""{"error":"refused"}""", HttpStatusCode.InternalServerError));
        var provider = new OpenAICompatibleProvider(
            new OpenAICompatibleOptions("lmstudio", "LM Studio", new Uri("http://localhost:1234/v1")), new HttpClient(handler));
        var chat = provider.CreateChatClient("qwen");

        await Assert.ThrowsExactlyAsync<ClientResultException>(() =>
            chat.GetResponseAsync("hello", new ChatOptions { Tools = [Completions.Tool()] }));

        Assert.AreEqual(1, handler.Requests.Count(r => r == "POST /v1/chat/completions"));
    }

    [TestMethod]
    public async Task OpenAICompatible_fallback_can_be_turned_on()
    {
        var handler = new FakeHandler(r => r.Content!.ReadAsStringAsync().GetAwaiter().GetResult().Contains("\"tools\"")
            ? FakeHandler.Json("""{"error":"refused"}""", HttpStatusCode.BadRequest)
            : FakeHandler.Json(Completions.Text));
        var provider = new OpenAICompatibleProvider(
            new OpenAICompatibleOptions("lmstudio", "LM Studio", new Uri("http://localhost:1234/v1")), new HttpClient(handler));

        var response = await provider.CreateChatClient("qwen", new ChatClientOptions { RetryWithoutToolsOnServerError = true })
            .GetResponseAsync("hello", new ChatOptions { Tools = [Completions.Tool()] });

        Assert.AreEqual("hi", response.Text);
    }
}

[TestClass]
public class OpenAIKeyTests
{
    private static (FakeHandler Handler, List<string?> Authorization) Capturing()
    {
        var authorization = new List<string?>();
        var handler = new FakeHandler(r =>
        {
            authorization.Add(r.Headers.Authorization?.ToString());
            return r.RequestUri!.AbsolutePath == "/v1/models"
                ? FakeHandler.Json("""{"data":[{"id":"gpt-x"}]}""")
                : FakeHandler.Json(Completions.Text);
        });
        return (handler, authorization);
    }

    [TestMethod]
    public async Task Static_key_is_sent_as_bearer_on_chat_requests()
    {
        var (handler, authorization) = Capturing();
        var provider = new OpenAICompatibleProvider(
            new OpenAICompatibleOptions("openai", "OpenAI", new Uri("https://api.openai.com/v1/"), "sk-static"), new HttpClient(handler));

        await provider.CreateChatClient("gpt-x").GetResponseAsync("hello");

        Assert.AreEqual("Bearer sk-static", authorization.Single());
    }

    [TestMethod]
    public async Task Key_provider_is_asked_for_every_request()
    {
        var (handler, authorization) = Capturing();
        var keys = new Queue<string>(["first", "second"]);
        var options = new OpenAICompatibleOptions("openai", "OpenAI", new Uri("https://api.openai.com/v1/"))
        {
            ApiKeyProvider = _ => ValueTask.FromResult<string?>(keys.Dequeue()),
        };
        var chat = new OpenAICompatibleProvider(options, new HttpClient(handler)).CreateChatClient("gpt-x");

        await chat.GetResponseAsync("one");
        await chat.GetResponseAsync("two");

        CollectionAssert.AreEqual(new[] { "Bearer first", "Bearer second" }, authorization.ToArray());
    }

    [TestMethod]
    public async Task Key_provider_takes_precedence_over_the_static_key()
    {
        var (handler, authorization) = Capturing();
        var options = new OpenAICompatibleOptions("openai", "OpenAI", new Uri("https://api.openai.com/v1/"), "sk-static")
        {
            ApiKeyProvider = _ => ValueTask.FromResult<string?>("sk-provided"),
        };

        await new OpenAICompatibleProvider(options, new HttpClient(handler)).CreateChatClient("gpt-x").GetResponseAsync("hello");

        Assert.AreEqual("Bearer sk-provided", authorization.Single());
    }

    [TestMethod]
    public async Task Key_provider_returning_null_sends_no_authorization_header()
    {
        var (handler, authorization) = Capturing();
        var options = new OpenAICompatibleOptions("local", "Local", new Uri("http://localhost:1234/v1"))
        {
            ApiKeyProvider = _ => ValueTask.FromResult<string?>(null),
        };

        await new OpenAICompatibleProvider(options, new HttpClient(handler)).CreateChatClient("m").GetResponseAsync("hello");

        Assert.IsNull(authorization.Single());
    }

    [TestMethod]
    public async Task Key_provider_is_used_for_the_model_list()
    {
        var (handler, authorization) = Capturing();
        var options = new OpenAICompatibleOptions("openai", "OpenAI", new Uri("https://api.openai.com/v1/"))
        {
            ApiKeyProvider = _ => ValueTask.FromResult<string?>("sk-list"),
        };

        var models = await new OpenAICompatibleProvider(options, new HttpClient(handler)).ListModelsAsync();

        Assert.AreEqual("gpt-x", models.Single().Name);
        Assert.AreEqual("Bearer sk-list", authorization.Single());
    }

    [TestMethod]
    public void AddOpenAI_registers_the_public_endpoint_with_its_key()
    {
        using var runtime = LocalAIRuntime.CreateBuilder().AddOpenAI("sk-test").Build();

        var endpoint = runtime.OpenAIEndpoints.Endpoints.Single();
        Assert.AreEqual("openai", endpoint.Id);
        Assert.AreEqual("https://api.openai.com/v1/", endpoint.Endpoint.ToString());
        Assert.AreEqual("sk-test", endpoint.ApiKey);
        Assert.AreEqual("OpenAI", runtime.GetProvider("openai").DisplayName);
    }

    [TestMethod]
    public void AddMicrosoftFoundry_registers_the_endpoint_under_foundry()
    {
        using var runtime = LocalAIRuntime.CreateBuilder()
            .AddMicrosoftFoundry(new Uri("https://my-resource.services.ai.azure.com/openai/v1/"), "foundry-key")
            .Build();

        var endpoint = runtime.OpenAIEndpoints.Endpoints.Single();
        Assert.AreEqual(LocalAIRuntimeBuilder.FoundryProviderId, endpoint.Id);
        Assert.AreEqual("https://my-resource.services.ai.azure.com/openai/v1/", endpoint.Endpoint.ToString());
        Assert.AreEqual("foundry-key", endpoint.ApiKey);
        Assert.AreEqual("Microsoft Foundry", runtime.GetProvider("foundry").DisplayName);
    }

    [TestMethod]
    public async Task Foundry_token_provider_is_sent_as_bearer_on_chat_requests()
    {
        var authorization = new List<string?>();
        var handler = new FakeHandler(r =>
        {
            authorization.Add(r.Headers.Authorization?.ToString());
            return FakeHandler.Json("""{"id":"c1","object":"chat.completion","created":0,"model":"gpt-4.1","choices":[{"index":0,"message":{"role":"assistant","content":"hi"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}""");
        });
        using var runtime = LocalAIRuntime.CreateBuilder()
            .AddMicrosoftFoundry(new Uri("https://my-resource.services.ai.azure.com/openai/v1/"), tokenProvider: _ => ValueTask.FromResult<string?>("entra-token"))
            .Build();
        var provider = new OpenAICompatibleProvider(runtime.OpenAIEndpoints.Endpoints.Single(), new HttpClient(handler));

        await provider.CreateChatClient("gpt-4.1").GetResponseAsync("hello");

        Assert.AreEqual("Bearer entra-token", authorization.Single());
    }
}

[TestClass]
public class ExistingOllamaTests
{
    private static OllamaProvider Existing(FakeHandler handler, Mock<IPackageManager> manager) =>
        new(new OllamaOptions
        {
            AutoStartServer = true,
            ExecutablePath = "/tnagy/missing/ollama",
            PackageManagers = [manager.Object],
            PackageIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["fake"] = "ollama-pkg" },
        }, httpClient: new HttpClient(handler));

    [TestMethod]
    public async Task A_running_server_without_a_program_is_ready_without_installing()
    {
        // Strict: any call to a package manager fails the test.
        var manager = new Mock<IPackageManager>(MockBehavior.Strict);
        var runtime = new LocalAIRuntime([Existing(FakeHandler.OllamaWith(_ => null), manager)]);

        var provider = await runtime.EnsureReadyAsync("ollama");

        Assert.AreEqual("ollama", provider.Id);
        manager.VerifyNoOtherCalls();
        runtime.Dispose();
    }

    [TestMethod]
    public async Task Install_of_a_running_server_reports_it_is_used_as_it_is()
    {
        var manager = new Mock<IPackageManager>(MockBehavior.Strict);
        using var provider = Existing(FakeHandler.OllamaWith(_ => null), manager);

        var result = await provider.InstallAsync();

        Assert.IsTrue(result.Succeeded);
        Assert.IsNull(result.ExecutablePath);
        StringAssert.Contains(result.Message, "already answers");
        manager.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task Models_of_an_existing_server_come_from_the_openai_endpoint()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/v1/models"
            ? FakeHandler.Json("""{"data":[{"id":"qwen3:8b"},{"id":"llama3.2:latest"}]}""")
            : null);
        using var provider = Existing(handler, new Mock<IPackageManager>(MockBehavior.Strict));

        var models = await provider.ListModelsAsync();

        CollectionAssert.AreEqual(new[] { "qwen3:8b", "llama3.2:latest" }, models.Select(m => m.Name).ToArray());
        CollectionAssert.Contains(handler.Requests, "GET /v1/models");
        CollectionAssert.DoesNotContain(handler.Requests, "GET /api/tags");
    }

    [TestMethod]
    public async Task Chat_of_an_existing_server_goes_through_the_openai_endpoint()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/v1/chat/completions"
            ? FakeHandler.Json(Completions.Text)
            : null);
        using var provider = Existing(handler, new Mock<IPackageManager>(MockBehavior.Strict));

        var response = await provider.CreateChatClient("llama3.2").GetResponseAsync("hello");

        Assert.AreEqual("hi", response.Text);
        CollectionAssert.Contains(handler.Requests, "POST /v1/chat/completions");
    }

    [TestMethod]
    public async Task Status_when_nothing_answers_is_not_external()
    {
        using var provider = Existing(FakeHandler.Down(), new Mock<IPackageManager>(MockBehavior.Strict));

        var status = await provider.GetStatusAsync();

        Assert.IsFalse(status.IsRunning);
        Assert.IsFalse(status.IsExternal);
        Assert.IsFalse(status.IsInstalled);
    }

    [TestMethod]
    public async Task Existing_server_error_message_includes_the_server_text()
    {
        var handler = FakeHandler.OllamaWith(r => r.RequestUri!.AbsolutePath == "/v1/models"
            ? FakeHandler.Json("""{"error":{"message":"out of memory"}}""", HttpStatusCode.InternalServerError)
            : null);
        using var provider = Existing(handler, new Mock<IPackageManager>(MockBehavior.Strict));

        var ex = await Assert.ThrowsExactlyAsync<ProviderUnavailableException>(() => provider.ListModelsAsync());

        StringAssert.Contains(ex.Message, "out of memory");
    }
}
