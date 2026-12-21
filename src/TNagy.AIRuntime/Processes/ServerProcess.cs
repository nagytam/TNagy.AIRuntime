using System.Diagnostics;

namespace TNagy.AIRuntime;

/// <summary>A background server process started by this library. Keeps the last lines of output for error messages.</summary>
internal sealed class ServerProcess : IDisposable
{
    private const int MaxRememberedLines = 50;

    private readonly Process _process;
    private readonly Queue<string> _recentOutput = new();
    private readonly object _gate = new();

    private ServerProcess(Process process)
    {
        _process = process;
    }

    public bool HasExited => _process.HasExited;

    /// <summary>Resident memory of the process tree's root process, or null when the process has exited.</summary>
    public long? WorkingSetBytes
    {
        get
        {
            try
            {
                return _process.HasExited ? null : _process.WorkingSet64;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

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

    /// <summary>Starts the executable with an argument list (no shell).</summary>
    public static ServerProcess Start(string executable, IReadOnlyList<string> arguments, IDictionary<string, string> environment)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var (key, value) in environment)
        {
            startInfo.Environment[key] = value;
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var server = new ServerProcess(process);
        process.OutputDataReceived += (_, e) => server.Remember(e.Data);
        process.ErrorDataReceived += (_, e) => server.Remember(e.Data);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return server;
    }

    /// <summary>Kills the process tree and waits briefly so the port is released before a restart.</summary>
    public void Stop()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(TimeSpan.FromSeconds(5));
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
