# TNagy.AIRuntime

A .NET 11 library to install, run and use local AI models. Model access goes through
[Microsoft.Extensions.AI](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai) (`IChatClient`, `IEmbeddingGenerator`).

- **Ollama** (Linux, Windows, macOS): detects or installs it, starts `ollama serve`, manages models, serves chat and embeddings.
- **OpenAI-compatible endpoints** (LM Studio, llama.cpp server, vLLM, ...): configure any `/v1` base URL and key.
- **Extension point**: add other local platforms (for example a native Windows or macOS offering) by implementing `ILocalModelProvider`.
- **Package managers**: installs through `winget` (Windows) or Homebrew (macOS/Linux) when the runtime is missing.

Targets `net11.0`.

## Usage

```csharp
using Microsoft.Extensions.AI;
using TNagy.AIRuntime;

var runtime = LocalAIRuntime.CreateBuilder()
    .AddOllama()                                                       // installs/starts Ollama if needed
    .AddOpenAICompatible("lmstudio", "LM Studio", new Uri("http://localhost:1234/v1"))
    .Build();

var ollama = await runtime.EnsureReadyAsync("ollama");                 // install (if missing) + start
await foreach (var p in ollama.PullModelAsync("llama3.2"))             // download with progress
    Console.WriteLine($"{p.Status} {p.Fraction:P0}");

IChatClient chat = ollama.CreateChatClient("llama3.2");
var reply = await chat.GetResponseAsync("Say hello in one sentence.");
Console.WriteLine(reply.Text);

await foreach (var update in chat.GetStreamingResponseAsync("Count to five."))
    Console.Write(update.Text);

IEmbeddingGenerator<string, Embedding<float>> embedder = ollama.CreateEmbeddingGenerator("nomic-embed-text");
var vectors = await embedder.GenerateAsync(["first text", "second text"]);
```

### Configuration

`OllamaOptions` controls the endpoint, an explicit executable path, auto-start, server environment variables,
the startup timeout, and the package managers and package ids used for installation.

## Adding another platform

```csharp
public sealed class NativeMacProvider : ILocalModelProvider
{
    public string Id => "native-mac";
    public string DisplayName => "Native macOS AI";
    // Implement status, install, start, models, pull/delete, and create IChatClient / embedding generators.
}

var runtime = LocalAIRuntime.CreateBuilder().AddProvider(new NativeMacProvider()).Build();
```

## Platform notes

| Platform | Install | Server | Notes |
|---|---|---|---|
| Windows | `winget install Ollama.Ollama` | `ollama serve` started by the library | winget may need an elevated shell |
| macOS | `brew install ollama` | `ollama serve` started by the library | The Ollama.app bundle path is also detected |
| Linux | `brew install ollama` (Homebrew or Linuxbrew) | `ollama serve` started by the library | Without Homebrew, install Ollama manually from https://ollama.com/download |

The library never runs a shell: commands are started with argument lists. Auto-start only applies to local endpoints.
OpenAI-compatible endpoints are never installed or started by the library.

## Build, test and publish

- `.github/workflows/build.yml` builds and tests on Ubuntu, Windows and macOS for every push and pull request to `main`.
- `.github/workflows/publish-nuget.yml` runs after a successful `Build` on `main` (push events only) and publishes the package to NuGet using [NuGet trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) (OIDC). No API key is stored in GitHub. Setup:
  1. On nuget.org, add a trusted publishing policy for owner `nagytam`, repository `TNagy.AIRuntime`, workflow file `publish-nuget.yml` and environment `production`.
  2. In the repository settings, set the variable `NUGET_USER` to your nuget.org profile name.
  3. Create the `production` environment in the repository settings.

```bash
dotnet test TNagy.AIRuntime.slnx
```

Tests use MSTest and Moq. The HTTP paths are tested against a fake `HttpMessageHandler`.
