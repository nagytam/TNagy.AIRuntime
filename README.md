# TNagy.AIRuntime

A .NET 11 library to install, run, manage and use local AI models. Model access goes through
[Microsoft.Extensions.AI](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai) (`IChatClient`, `IEmbeddingGenerator`).

- **Ollama** (Linux, Windows, macOS): installs it with winget, apt or Homebrew, starts `ollama serve`, manages models, serves chat and embeddings. An Ollama server that is already running (installed by hand or as a service) is used as it is.
- **llama.cpp** (Linux, Windows, macOS): installs or locates `llama-server`, downloads GGUF files, and runs one server per loaded model, so several models run at once.
- **llamafile** (Windows, Linux, macOS): downloads the pinned llamafile release and serves GGUF models through the same server code as llama.cpp.
- **mlx-lm** (macOS, Apple silicon only): installs mlx-lm into its own Python virtual environment, downloads Hugging Face models and runs one model at a time.
- **Docker Model Runner** (Docker Desktop and Docker Engine): uses `docker model` to pull and remove models; chat and embeddings go through its OpenAI-compatible API.
- **OpenAI-compatible endpoints** (LM Studio, vLLM, any `/v1` server): a mutable endpoint manager lets you add, change and remove endpoints at runtime.
- **Microsoft Foundry** (cloud): uses the resource's OpenAI-compatible API, with an API key or a Microsoft Entra ID token. Registered as the endpoint `foundry`.

## Hardware requirements

These are general guidance, not tested limits. Each provider runs whatever backend its server was built with, so check the server's own documentation for the exact GPU and driver versions.

| Provider | CPU | GPU | NPU | TPU |
|---|---|---|---|---|
| Ollama | x86-64 with AVX2, or ARM64. Runs without a GPU, but slowly | NVIDIA (CUDA), AMD (ROCm on Linux, Vulkan on Windows), Apple Metal on Apple silicon | Not used | Not used |
| llama.cpp | x86-64 with AVX2, or ARM64. Runs without a GPU | Optional: CUDA (NVIDIA), Vulkan, ROCm/HIP (AMD), Metal (Apple silicon), SYCL (Intel), chosen when `llama-server` is built | Not used by the standard builds | Not used |
| llamafile | x86-64 with AVX2, or ARM64. Runs without a GPU | Optional: CUDA (NVIDIA), Metal (Apple silicon), ROCm (AMD on Linux), set with `-ngl` | Not used | Not used |
| mlx-lm | Apple silicon only (M1 or later). Intel Macs are not supported | Required for good speed: the Metal GPU, with unified memory shared with the CPU | Not used. MLX runs on the GPU, not the Neural Engine | Not used |
| Docker Model Runner | Any x86-64 or ARM64 host that runs Docker | Optional: NVIDIA via the container GPU support on Windows and Linux, Metal on macOS, depending on Docker's runner build | Not used | Not used |
| OpenAI-compatible endpoints | Depends on the server | Depends on the server (LM Studio: CUDA, Vulkan, Metal; vLLM: NVIDIA or AMD) | Depends on the server | vLLM can use TPUs through its TPU backend; the others do not |

**Memory.** A model needs its file size in RAM or GPU memory, plus room for the context cache. A 4-bit 7-8B model is about 4-5 GB; allow at least 8 GB of free memory for it. `GetMemoryInfoAsync` reports available system memory on Linux only.

## Usage
- **Agents and subagents**: give a model instructions and tools, and let it delegate tasks to other agents within set limits.
- **Model lifecycle**: load and unload models, list what is loaded with memory use, check disk space before downloads, stop servers when idle, restart servers.
- **Logging**: every provider reports through `ILogger`.
- **Extension point**: implement `ILocalModelProvider` for another platform.

Targets `net11.0`.

## Usage

```csharp
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using TNagy.AIRuntime;

using var runtime = LocalAIRuntime.CreateBuilder()
    .WithLoggerFactory(loggerFactory)
    .AddOllama(o => o.StopIfIdleAfter = TimeSpan.FromMinutes(10))
    .AddLlamaCpp(o => o.ModelsDirectory = @"D:\models")
    .AddOpenAICompatible("lmstudio", "LM Studio", new Uri("http://localhost:1234/v1"))
    .AddLlamafile()
    .AddMlxLm()
    .AddDockerModelRunner()
    .Build();

var ollama = await runtime.EnsureReadyAsync("ollama");                  // install (if missing) + start
await foreach (var p in ollama.PullModelAsync("llama3.2"))              // download with progress
    Console.WriteLine($"{p.Status} {p.Fraction:P0}");

IChatClient chat = ollama.CreateChatClient("llama3.2");
Console.WriteLine((await chat.GetResponseAsync("Say hello in one sentence.")).Text);
```

### Existing Ollama installations

`GetStatusAsync` reports an Ollama server that answers at the endpoint as installed, even when its program is not where the locator looks. `IsExternal` is true when this library did not start that server. For such a server:

- `EnsureReadyAsync` does not run a package manager. `InstallAsync` succeeds and says the server is used as it is.
- Model lists come from the OpenAI-compatible `/v1/models` endpoint. Ollama adds `details` (family, parameter size, quantization) to those entries, and they are kept.
- Chat and embeddings go through `/v1`.
- Download, delete, load, unload and loaded-model listing still use Ollama's native API, because the OpenAI-compatible API has no equivalent.
- `StopAsync` and `RestartAsync` leave the server alone, as before.

### Model lifecycle

Ollama and llama.cpp implement `IModelLifecycle`. Get it from the runtime:

```csharp
var lifecycle = runtime.GetLifecycle("ollama");

await lifecycle.LoadModelAsync("llama3.2", keepAlive: TimeSpan.FromMinutes(5));  // warm up
foreach (var m in await lifecycle.ListLoadedModelsAsync())
    Console.WriteLine($"{m.Name}: {m.SizeVramBytes} bytes VRAM, {m.SystemMemoryBytes} bytes RAM");
await lifecycle.UnloadModelAsync("llama3.2");

var storage = await lifecycle.GetStorageInfoAsync();   // FreeBytes, TotalBytes, ModelBytes, PartialDownloadBytes
var memory = await lifecycle.GetMemoryInfoAsync();     // TotalBytes, AvailableBytes (Linux; null elsewhere)

await lifecycle.RestartAsync();                        // restarts a server this library started
await lifecycle.StopAsync();                           // stops it; the next request starts it again
```

| Operation | Ollama | llama.cpp |
|---|---|---|
| Load | empty generate request with `keep_alive` | starts a `llama-server` for the model on a free port |
| Unload | `keep_alive` 0 | stops that model's server |
| Loaded models and memory | `GET /api/ps`: VRAM, RAM = size − VRAM | the server process's resident memory |
| Disk space | free space of the models directory | free space of the models directory |
| Several models at once | yes (Ollama's own setting, for example `OLLAMA_MAX_LOADED_MODELS` in `ServerEnvironment`) | yes, one process per model |

**Disk space.** Before a download starts, the free space must hold the download plus a 256 MB margin, otherwise `InsufficientDiskSpaceException` is thrown. Ollama checks each layer while it pulls, so a pull stops before the disk fills.

**Memory.** `GetMemoryInfoAsync` reports system memory. A llama.cpp load logs a warning when the model file is larger than the available memory. The check does not stop the load, because llama.cpp can use memory-mapped files.

### llama.cpp

```csharp
var llama = runtime.GetProvider("llamacpp");

// Download a GGUF file (the URL is the model name)
await foreach (var p in llama.PullModelAsync("https://huggingface.co/<repo>/resolve/main/<file>.gguf"))
    Console.WriteLine($"{p.Status} {p.Completed} / {p.Total}");

// Two models at the same time: each gets its own llama-server and port (8080, 8081, ...)
await runtime.GetLifecycle("llamacpp").LoadModelAsync("qwen2.5-7b-instruct-q4_k_m.gguf");
await runtime.GetLifecycle("llamacpp").LoadModelAsync("nomic-embed-text-v1.5.Q8_0.gguf");

var chat = llama.CreateChatClient("qwen2.5-7b-instruct-q4_k_m.gguf");     // routed to its server
var embedder = llama.CreateEmbeddingGenerator("nomic-embed-text-v1.5.Q8_0.gguf");
```

Set `ServerArguments` for llama-server options, for example `-ngl 99` for GPU layers, `-c 8192` for context, and `--embeddings` for embedding models. A server started outside this library on the endpoint port is used as it is, when this library has no server running.

### Downloading models from the library

`ListAvailableModelsAsync` lists the models a provider's own library offers. For Ollama this is a bundled snapshot of the
names on https://ollama.com/library (`src/TNagy.AIRuntime/Ollama/Catalog/ollama-models.txt`, 286 names on 2026-12-22); pulling a
name fetches its default tag. Providers without a library throw `NotSupportedException`.

The interface pulls in three ways: `PullModelAsync(name)` for one model, `PullModelsAsync(names)` for a list, and
`PullModelsAsync()` for every model the library lists. The last two skip models already installed, one after another, and report progress per model. It stops at the
first error, so a full disk ends the run. Each pull keeps the provider's disk check:

```csharp
var ollama = runtime.GetProvider("ollama");
await foreach (var step in ollama.PullModelsAsync())           // every name in the library; no names = all
{
    if (!step.Skipped && step.Progress is { } p)
        Console.WriteLine($"{step.Model}: {p.Status} {p.Fraction:P0}");
}
```

The full library is many terabytes; pass a list of names to pull a subset. The IQ tester exposes this as `--list-available`,
`--pull <name>` and `--pull-all`.

### Limits shared by all providers

Providers can run side by side, so their memory use is summed. Set a limit on the builder and every load of the built-in local providers is checked against the total of all models loaded or loading through the runtime:

```csharp
var runtime = LocalAIRuntime.CreateBuilder()
    .AddOllama()
    .AddLlamaCpp()
    .WithResourceLimits(l => l.MaxModelMemoryBytes = 24L * 1024 * 1024 * 1024)   // 24 GiB for all models together
    .Build();

try
{
    await runtime.GetLifecycle("llamacpp").LoadModelAsync("qwen2.5-7b-instruct-q4_k_m.gguf");
}
catch (InsufficientModelMemoryException ex)
{
    // ex.RequiredBytes, ex.AvailableBytes: the load would exceed the shared limit
}

ModelMemoryUsage usage = await runtime.GetModelMemoryUsageAsync();   // summed charges per model, against the limit
```

Each model is charged its file size (Ollama's reported size). Downloads reserve their remaining bytes on the volume while they run, so two pulls to the same disk cannot both pass the free-space check. Ollama reports its layers one at a time, so for Ollama only the layer in progress is reserved. Limits do not cover providers you add with `AddProvider`, OpenAI-compatible endpoints or Docker Model Runner, and a chat request to Ollama can load a model that the limit has not yet seen until the next load or usage call.

### Skills

A skill is a folder with a `SKILL.md` file: front matter with `name` and `description`, then the instructions. `AgentSkills.Load` reads every skill in a directory, and `ChatClientOptions.Skills` gives them to a model on any provider that supports tool calls:

```csharp
var skills = AgentSkills.Load(@"D:\skills");   // D:\skills\pdf-forms\SKILL.md, ...
IChatClient chat = ollama.CreateChatClient("llama3.2", new ChatClientOptions { Skills = skills });
```

Each request gets a system message that lists the skills and their descriptions. The model calls `load_skill` to read a skill's instructions when a task matches it, and `read_skill_file` for a file in the skill's folder (paths outside the folder are refused). The library runs these two tools, so setting `Skills` turns on the tool loop. Skill names are lowercase letters, digits and hyphens, at most 64 characters.

### Agents and subagents

An agent is a chat client with a name, instructions and tools. A subagent is an agent offered to another agent as a tool.

```csharp
using Microsoft.Extensions.AI;
using TNagy.AIRuntime.Agents;

var researcher = ollama.CreateAgent("researcher", "qwen3.5:4b", new AgentOptions
{
    Description = "Looks up facts about a topic.",
    Instructions = "Answer with short, factual notes.",
    Tools = [AIFunctionFactory.Create(SearchNotes, "search_notes", "Searches the notes.")],
});

var writer = ollama.CreateAgent("writer", "qwen3.5:latest", new AgentOptions
{
    Instructions = "Ask the researcher for facts before you write.",
    Subagents = [researcher],
});

var result = await writer.RunAsync("Write a paragraph about our release process.");
Console.WriteLine(result.Text);
foreach (var call in result.SubagentCalls)
    Console.WriteLine($"{call.Agent}: {call.Task} -> {call.Reply}");
```

- A subagent starts with its own instructions and the task it was given. It does not see the parent's conversation.
- `AgentRunLimits` bounds one run: `MaxDepth` levels of delegation (2 by default) and `MaxSubagentCalls` calls in total (10).
  `AgentOptions.MaxIterations` bounds the rounds of tool calls of each agent.
- Calls run one after another unless `AllowConcurrentToolCalls` is set.
- A failing subagent or tool is reported to the model as an error, and the run goes on. Repeated failures end the run with
  the exception. `SubagentCall.Error` holds a subagent's exception.
- To continue a conversation, pass a list of messages to `RunAsync`, then add `result.Response.Messages` and the next
  message to it.
- `CreateAgent` takes `ChatClientOptions` too. Its tools, including MCP tools, and its skills become the agent's.
- `CreateAgent` turns the fallback without tools off, so a request with tools that the server refuses is an error.
- `new Agent(name, client, options)` makes an agent from any `IChatClient`. Such a client should not run tool calls itself
  (`RunToolCalls`, `Skills`), or `MaxIterations` no longer applies.
- Not every model calls tools well. `result.SubagentCalls` shows whether delegation happened. Tool definitions also count
  against the context length, which can be small by default.

### OpenAI-compatible endpoints

Endpoints can change while the application runs:

```csharp
var endpoints = runtime.OpenAIEndpoints;
endpoints.Changed += change => Console.WriteLine($"{change.Kind} {change.Id}");

endpoints.Add(new OpenAICompatibleOptions("vllm", "vLLM", new Uri("http://gpu-box:8000/v1"), apiKey));
endpoints.Update(new OpenAICompatibleOptions("vllm", "vLLM", new Uri("http://gpu-box:8001/v1"), apiKey));
endpoints.Remove("vllm");

var provider = runtime.GetProvider("vllm");   // look it up again after an update
```

Ids must be unique across the endpoints and the built-in providers. `Update` replaces the provider, so callers that hold the old one keep the old endpoint. The manager keeps endpoints in memory; save them yourself if you need them after a restart.

**Keys.** `ApiKey` is sent as a bearer key on the model list and on chat and embedding requests. To read the key at call time instead, for example from a secret store, set `ApiKeyProvider`. It is called before every request, takes precedence over `ApiKey`, and is never stored or logged:

```csharp
var openAI = new OpenAICompatibleOptions("openai", "OpenAI", new Uri("https://api.openai.com/v1/"))
{
    ApiKeyProvider = async ct => await secrets.GetAsync("openai-key", ct),
};
runtime.OpenAIEndpoints.Add(openAI);

// or, at build time, with a fixed key:
var runtime = LocalAIRuntime.CreateBuilder().AddOpenAI(apiKey).Build();
```

### Microsoft Foundry

`AddMicrosoftFoundry` registers a Foundry resource's OpenAI-compatible API under the id `foundry`. Pass the resource's `/openai/v1/` base address. Use an API key, or a token provider that returns a Microsoft Entra ID access token (scope `https://ai.azure.com/.default`) for each request:

```csharp
var runtime = LocalAIRuntime.CreateBuilder()
    .AddMicrosoftFoundry(new Uri("https://my-resource.services.ai.azure.com/openai/v1/"), apiKey)
    .Build();

// or with Microsoft Entra ID:
var runtime = LocalAIRuntime.CreateBuilder()
    .AddMicrosoftFoundry(endpoint, tokenProvider: async ct => await credential.GetTokenAsync(ct))
    .Build();

var foundry = runtime.GetProvider("foundry");
IChatClient chat = foundry.CreateChatClient("my-deployment");   // a deployment name in Foundry
```

Model names are the deployment names in the Foundry resource. Foundry does not offer downloads through this library, so models are deployed in the Azure portal.

### Chat clients and their options

`CreateChatClient(model, options)` takes a `ChatClientOptions`. Every member is optional; null uses the provider's default:

```csharp
var chat = ollama.CreateChatClient("qwen3:8b", new ChatClientOptions
{
    ReasoningEffort = ReasoningEffort.None,        // do not spend time on chain-of-thought
    MaxRetries = 0,                                // default: none for loopback servers, the SDK default otherwise
    RetryWithoutToolsOnServerError = true,         // default: true for Ollama, false otherwise
});
```

- **Reasoning effort** is sent as the request's reasoning effort. A `ChatOptions.Reasoning` set on one request wins.
- **Retries** on a loopback server default to none: a model that is still loading answers with an error at once, and the fallback below needs that first answer.
- **Fallback without tools.** Ollama refuses some requests with HTTP 500 (a model template that cannot render tool definitions) or 400 (the tool definitions exceed the context length, which the OpenAI-compatible endpoint cannot raise per request). With the fallback on, a request with tools that gets 400 or 500 is sent again without tools, so the answer still comes, without tool calling. The streaming path gets the same fallback.

By default the library does not run tool calls: the clients are plain `IChatClient`s without function invocation, so the application handles them. Set `RunToolCalls = true` to have the library run them (see MCP servers below).

### MCP servers

`TNagy.AIRuntime.Mcp` connects to [Model Context Protocol](https://modelcontextprotocol.io) servers and offers their tools to a model. Servers are started as local processes (stdio) or reached over Streamable HTTP:

```csharp
await using var tools = await McpToolSet.ConnectAsync(new[]
{
    McpServerOptions.Stdio("files", "npx", "-y", "@modelcontextprotocol/server-filesystem", @"D:\notes"),
    McpServerOptions.Http("search", new Uri("https://mcp.example.com/mcp"))
        .WithHeaders(new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }),
});

var chat = ollama.CreateChatClient("qwen3:8b", new ChatClientOptions
{
    Tools = tools.Tools,        // the model sees these tools on every request
    RunToolCalls = true,        // the library runs the calls and returns the final answer
});
var answer = await chat.GetResponseAsync("List the files in my notes folder.");
```

- Tool names must be unique across servers; a duplicate makes `ConnectAsync` throw.
- Without `RunToolCalls`, `Tools` are only declared to the model, and the application runs the calls it gets back.
- Disposing the `McpToolSet` closes the connections and stops the server processes it started.
- The fallback without tools (above) still applies to requests with MCP tools.

### Stop if idle

`StopIfIdleAfter` (on any provider's options) stops a server process that this library started, once no request has been in flight for that long. The next request starts it again. Servers that were not started by this library are never stopped.

### Logging

```csharp
builder.WithLoggerFactory(loggerFactory)              // all built-in providers and the endpoint manager
// or per provider:
.AddOllama(o => o.Logger = logger)
```

The library logs installation attempts, server starts and stops, idle stops, model loads and unloads, downloads, and memory warnings. It never logs API keys.

### Configuration

Each server provider takes these options (`ManagedServerOptions`): `Endpoint`, `ExecutablePath`, `AutoStartServer`, `StopServerOnDispose`, `StopIfIdleAfter`, `StartupTimeout`, `ServerEnvironment`, `PackageManagers`, `PackageIds`, `Logger`.
`OllamaOptions.ModelsDirectory` and `LlamaCppOptions.ModelsDirectory`, `LlamaCppOptions.ServerArguments` are provider specific.

## Installation

When the executable is missing, `EnsureReadyAsync` installs it with the first package manager that works:

| Platform | Order | Ollama package | llama.cpp package |
|---|---|---|---|
| Windows | winget | `Ollama.Ollama` | `ggml.llamacpp` |
| Debian / Ubuntu | apt | `ollama` (availability depends on the distribution) | none; set `ExecutablePath` or use Homebrew |
| macOS, Linux | Homebrew | `ollama` | `llama.cpp` |

Package ids can be changed in `PackageIds`. apt runs through `sudo -n` when not root, so it fails instead of waiting for a password. The library never runs a shell: commands start with argument lists.

### Pinned Ollama release

By default Ollama is installed with the package manager of the platform (winget, apt or Homebrew). To pin a release instead, download it
from its GitHub release into a folder of the application's own:

```csharp
var runtime = LocalAIRuntime.CreateBuilder()
    .AddOllama(options => options.Download = new OllamaDownloadOptions("0.13.5"))  // %LOCALAPPDATA%/TNagy.AIRuntime/ollama on Windows
    .Build();
```

The download is verified against the SHA-256 digest GitHub publishes for the asset, and an asset without one is refused. Other release
folders in the same folder are removed after a successful install (`PruneOtherVersions`). An Ollama that is already installed, or
answering, is used as it is and nothing is downloaded.

## Adding another platform

```csharp
public sealed class NativeMacProvider : ILocalModelProvider
{
    public string Id => "native-mac";
    public string DisplayName => "Native macOS AI";
    // Implement status, install, start, models, pull/delete, and create IChatClient / embedding generators.
    // Also implement IModelLifecycle to take part in lifecycle management.
}

var runtime = LocalAIRuntime.CreateBuilder().AddProvider(new NativeMacProvider()).Build();
```

## IQ test results

`tools/IqTester` is a command line app that asks each model the same 300 questions and estimates an IQ, with 100 as the
average estimated human (the method is described in its [README](https://github.com/nagytam/TNagy.AIRuntime/blob/main/tools/IqTester/README.md)). Results of the 2026-12-24 run,
on the local Ollama builds, are in [`tools/IqTester/results/iq-results-v2-20261224.json`](https://github.com/nagytam/TNagy.AIRuntime/blob/main/tools/IqTester/results/iq-results-v2-20261224.json):

| Model | Size and quantisation | IQ | Right |
|---|---|---|---|
| qwen3.5:latest | 9.7B, Q4_K_M | 113 | 245 of 300 |
| qwen3.5:4b | 4.7B, Q4_K_M | 104 | 226 of 300 |
| qwen3.5:0.8b | 873M, Q8_0 | 67 | 135 of 300 |

One run per model, with reasoning off. The human accuracy per question is an estimate, so the IQ is an estimate on that scale.

The same results, with model metadata and the providers that could not be measured, are in the benchmark library:
[`src/TNagy.AIRuntime/Benchmarks/Data/benchmarks.json`](https://github.com/nagytam/TNagy.AIRuntime/blob/main/src/TNagy.AIRuntime/Benchmarks/Data/benchmarks.json), read by `BenchmarkCatalog.Load()`.

## Build, test and publish

```bash
dotnet test TNagy.AIRuntime.slnx
```

- `.github/workflows/build.yml` builds and tests on Ubuntu, Windows and macOS for every push and pull request to `main`.
- `.github/workflows/publish-nuget.yml` runs after a successful `Build` on `main` (push events only) and publishes the package to NuGet using [NuGet trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) (OIDC). No API key is stored in GitHub. Setup:
  1. On nuget.org, add a trusted publishing policy for owner `nagytam`, repository `TNagy.AIRuntime`, workflow file `publish-nuget.yml` and environment `production`.
  2. In the repository settings, set the variable `NUGET_USER` to your nuget.org profile name.
  3. Create the `production` environment in the repository settings.

Tests use MSTest and Moq. The HTTP paths are tested against a fake `HttpMessageHandler`; the process and idle paths use small fakes and timing margins.

## License

MIT. See [LICENSE](https://github.com/nagytam/TNagy.AIRuntime/blob/main/LICENSE).

## AIGameEngine

The `TNagy.AIGameEngine` package describes a board game's rules and position to an AI model, asks for the next move and returns only legal moves. It plays chess, Go and eight more games. See [its README](src/TNagy.AIGameEngine/README.md).
