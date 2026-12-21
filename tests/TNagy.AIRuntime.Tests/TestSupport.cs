using System.Net;
using System.Text;

namespace TNagy.AIRuntime.Tests;

/// <summary>Fake HTTP server: answers each request with the given responder and records what was called.</summary>
internal sealed class FakeHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

    public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

    /// <summary>Requests as "METHOD /path".</summary>
    public List<string> Requests { get; } = [];

    /// <summary>Request bodies, in order, for requests that had one.</summary>
    public List<string> Bodies { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
        if (request.Content is not null)
        {
            Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
        }

        return _respond(request);
    }

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound);

    /// <summary>A handler whose server cannot be reached.</summary>
    public static FakeHandler Down() => new(_ => throw new HttpRequestException("connection refused"));

    /// <summary>A handler where the version endpoint answers and every other path is routed to <paramref name="routes"/>.</summary>
    public static FakeHandler OllamaWith(Func<HttpRequestMessage, HttpResponseMessage?> routes) => new(r =>
    {
        if (r.RequestUri!.AbsolutePath == "/api/version")
        {
            return Json("""{"version":"0.9.0"}""");
        }

        return routes(r) ?? NotFound();
    });
}

/// <summary>Creates a fresh temporary directory and deletes it on dispose.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tnagy-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Best effort cleanup.
        }
    }
}

/// <summary>Temporarily replaces the PATH environment variable.</summary>
internal sealed class PathScope : IDisposable
{
    private readonly string? _previous;

    public PathScope(params string[] directories)
    {
        _previous = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, directories));
    }

    public void Dispose() => Environment.SetEnvironmentVariable("PATH", _previous);
}
