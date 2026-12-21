using System.Diagnostics;

namespace TNagy.AIRuntime.Ollama;

/// <summary>A background "ollama serve" process started by this library.</summary>
internal sealed class OllamaServerProcess : IDisposable
{
    private const int MaxRememberedLines = 50;

    private readonly Process _process;
    private readonly Queue<string> _recentOutput = new();
    private readonly object _gate = new();

    private OllamaServerProcess(Process process)
    {
        _process = process;
    }

    public bool HasExited => _process.HasExited;

    public string ExitCodeOrUnknown => HasExited ? _process.ExitCode.ToString() : "unknown";

    public string RecentOutput
    {
        get
        {
            lock (_gate)
            {
                return string.Join(Environment.NewLine, _recentOutput);
            }
        }
    }

    public static OllamaServerProcess Start(string executable, Uri endpoint, IDictionary<string, string> extraEnvironment)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("serve");
        startInfo.Environment["OLLAMA_HOST"] = $"{endpoint.Host}:{endpoint.Port}";
        foreach (var (key, value) in extraEnvironment)
        {
            startInfo.Environment[key] = value;
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var server = new OllamaServerProcess(process);
        process.OutputDataReceived += (_, e) => server.Remember(e.Data);
        process.ErrorDataReceived += (_, e) => server.Remember(e.Data);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return server;
    }

    public void Stop()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }

    public void Dispose() => _process.Dispose();

    private void Remember(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_gate)
        {
            _recentOutput.Enqueue(line);
            while (_recentOutput.Count > MaxRememberedLines)
            {
                _recentOutput.Dequeue();
            }
        }
    }
}
