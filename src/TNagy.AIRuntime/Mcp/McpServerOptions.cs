namespace TNagy.AIRuntime.Mcp;

/// <summary>
/// One Model Context Protocol server whose tools a model may call. Create it with <see cref="Stdio"/> for a server
/// started as a local process, or with <see cref="Http"/> for a server reached over Streamable HTTP.
/// </summary>
public sealed class McpServerOptions
{
    private McpServerOptions(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>Name used in error messages, for example "filesystem".</summary>
    public string Name { get; }

    /// <summary>Program that starts the server. Null for an HTTP server.</summary>
    public string? Command { get; private set; }

    /// <summary>Arguments passed to <see cref="Command"/>.</summary>
    public IReadOnlyList<string> Arguments { get; private set; } = [];

    /// <summary>Environment variables for the server process, added to the inherited environment. Values are never logged.</summary>
    public IReadOnlyDictionary<string, string?> EnvironmentVariables { get; private set; } = new Dictionary<string, string?>();

    /// <summary>Working directory of the server process. Null uses the current directory.</summary>
    public string? WorkingDirectory { get; private set; }

    /// <summary>Address of the server's MCP endpoint. Null for a process server.</summary>
    public Uri? Endpoint { get; private set; }

    /// <summary>HTTP headers sent with every request, for example an authorization header. Values are never logged.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; private set; } = new Dictionary<string, string>();

    /// <summary>Time allowed for starting the server and completing the MCP handshake and tool listing.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>A server started as a local process that speaks MCP over standard input and output.</summary>
    /// <param name="name">Name used in error messages.</param>
    /// <param name="command">Program to start, for example "npx" or a path to an executable.</param>
    /// <param name="arguments">Arguments passed to the program.</param>
    public static McpServerOptions Stdio(string name, string command, params string[] arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Any(a => a is null))
        {
            throw new ArgumentException("Arguments cannot contain null.", nameof(arguments));
        }

        return new McpServerOptions(name) { Command = command, Arguments = arguments.ToArray() };
    }

    /// <summary>A server already running elsewhere, reached over Streamable HTTP.</summary>
    /// <param name="name">Name used in error messages.</param>
    /// <param name="endpoint">Absolute http or https address of the MCP endpoint.</param>
    public static McpServerOptions Http(string name, Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException("The MCP endpoint must be an absolute http or https address.", nameof(endpoint));
        }

        return new McpServerOptions(name) { Endpoint = endpoint };
    }

    /// <summary>Sets environment variables for a process server. Returns this options object.</summary>
    public McpServerOptions WithEnvironment(IReadOnlyDictionary<string, string?> variables)
    {
        RequireStdio();
        EnvironmentVariables = new Dictionary<string, string?>(variables);
        return this;
    }

    /// <summary>Sets the working directory for a process server. Returns this options object.</summary>
    public McpServerOptions WithWorkingDirectory(string directory)
    {
        RequireStdio();
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        WorkingDirectory = directory;
        return this;
    }

    /// <summary>Sets HTTP headers for an HTTP server. Returns this options object.</summary>
    public McpServerOptions WithHeaders(IReadOnlyDictionary<string, string> headers)
    {
        if (Endpoint is null)
        {
            throw new InvalidOperationException("Headers apply only to an HTTP MCP server.");
        }

        Headers = new Dictionary<string, string>(headers);
        return this;
    }

    private void RequireStdio()
    {
        if (Command is null)
        {
            throw new InvalidOperationException("This option applies only to a process (stdio) MCP server.");
        }
    }
}
