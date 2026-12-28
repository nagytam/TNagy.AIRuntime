using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace TNagy.AIRuntime.Mcp;

/// <summary>
/// Connections to one or more MCP servers, and the tools they offer as <see cref="AITool"/>s. Pass <see cref="Tools"/> in
/// <see cref="ChatClientOptions.Tools"/> so the model can call them. Dispose the set to close the connections, and stop
/// the server processes it started.
/// </summary>
public sealed class McpToolSet : IAsyncDisposable
{
    private readonly List<McpClient> _clients;

    private McpToolSet(List<McpClient> clients, IReadOnlyList<AITool> tools)
    {
        _clients = clients;
        Tools = tools;
    }

    /// <summary>Tools from every connected server. Tool names must be unique across servers.</summary>
    public IReadOnlyList<AITool> Tools { get; }

    /// <summary>
    /// Connects to each server, performs the MCP handshake and lists its tools. If one server fails, the servers already
    /// connected are closed and the error is thrown.
    /// </summary>
    /// <param name="servers">Servers to connect to, in order.</param>
    /// <param name="loggerFactory">Receives the MCP client's log messages. Null logs nothing.</param>
    /// <param name="cancellationToken">Cancels the connection attempts.</param>
    /// <exception cref="LocalAIException">A server could not be reached, or two servers offer tools with the same name.</exception>
    public static async Task<McpToolSet> ConnectAsync(
        IEnumerable<McpServerOptions> servers,
        ILoggerFactory? loggerFactory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(servers);
        var clients = new List<McpClient>();
        try
        {
            var tools = new List<AITool>();
            var names = new HashSet<string>(StringComparer.Ordinal);

            foreach (McpServerOptions server in servers)
            {
                ArgumentNullException.ThrowIfNull(server);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(server.ConnectTimeout);

                McpClient client = await ConnectOneAsync(server, loggerFactory, timeout.Token);
                clients.Add(client);

                IList<McpClientTool> serverTools = await client.ListToolsAsync(cancellationToken: timeout.Token);
                foreach (McpClientTool tool in serverTools)
                {
                    if (!names.Add(tool.Name))
                    {
                        throw new LocalAIException(
                            $"MCP server '{server.Name}' offers a tool named '{tool.Name}' that another server already offers. Tool names must be unique.");
                    }

                    tools.Add(tool);
                }
            }

            return new McpToolSet(clients, tools);
        }
        catch
        {
            foreach (McpClient client in clients)
            {
                await client.DisposeAsync();
            }

            throw;
        }
    }

    /// <summary>Closes every connection. Process servers started by this set are stopped.</summary>
    public async ValueTask DisposeAsync()
    {
        foreach (McpClient client in _clients)
        {
            await client.DisposeAsync();
        }

        _clients.Clear();
    }

    private static async Task<McpClient> ConnectOneAsync(McpServerOptions server, ILoggerFactory? loggerFactory, CancellationToken cancellationToken)
    {
        IClientTransport transport = CreateTransport(server, loggerFactory);
        var clientOptions = new McpClientOptions
        {
            ClientInfo = new Implementation
            {
                Name = "TNagy.AIRuntime",
                Version = typeof(McpToolSet).Assembly.GetName().Version?.ToString() ?? "0.0.0",
            },
        };

        try
        {
            return await McpClient.CreateAsync(transport, clientOptions, loggerFactory, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LocalAIException($"MCP server '{server.Name}' did not answer within {server.ConnectTimeout}.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new LocalAIException($"Could not connect to MCP server '{server.Name}': {exception.Message}", exception);
        }
    }

    private static IClientTransport CreateTransport(McpServerOptions server, ILoggerFactory? loggerFactory)
    {
        if (server.Command is { } command)
        {
            var stdio = new StdioClientTransportOptions
            {
                Name = server.Name,
                Command = command,
                Arguments = server.Arguments.ToList(),
                WorkingDirectory = server.WorkingDirectory,
            };
            foreach (KeyValuePair<string, string?> variable in server.EnvironmentVariables)
            {
                stdio.EnvironmentVariables[variable.Key] = variable.Value;
            }

            return new StdioClientTransport(stdio, loggerFactory);
        }

        var http = new HttpClientTransportOptions
        {
            Name = server.Name,
            Endpoint = server.Endpoint ?? throw new LocalAIException($"MCP server '{server.Name}' has no endpoint."),
        };
        if (server.Headers.Count > 0)
        {
            http.AdditionalHeaders = new Dictionary<string, string>(server.Headers);
        }

        return new HttpClientTransport(http, loggerFactory);
    }
}
