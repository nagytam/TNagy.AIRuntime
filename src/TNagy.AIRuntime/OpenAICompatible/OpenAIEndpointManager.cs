using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace TNagy.AIRuntime.OpenAICompatible;

/// <summary>A change to the set of endpoints managed by <see cref="OpenAIEndpointManager"/>.</summary>
public sealed record OpenAIEndpointChange(string Id, OpenAIEndpointChangeKind Kind);

public enum OpenAIEndpointChangeKind
{
    Added,
    Updated,
    Removed,
}

/// <summary>
/// Holds OpenAI-compatible endpoints that can be added, changed and removed while the application runs. Each endpoint is
/// exposed as an <see cref="ILocalModelProvider"/>. Endpoints are kept in memory; persist them yourself if needed.
/// </summary>
/// <remarks>
/// <see cref="Update"/> replaces the provider for an id. Callers that hold the old provider keep using the old endpoint,
/// so look the provider up again after an update. Ids must be unique across the endpoints and the runtime's built-in providers.
/// All members are thread-safe.
/// </remarks>
public sealed class OpenAIEndpointManager : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reservedIds;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly ILogger _logger;
    private bool _disposed;

    /// <param name="reservedIds">Ids that endpoints may not use, for example the built-in provider ids.</param>
    /// <param name="httpClient">HTTP client shared by all endpoints. Null creates one owned by this manager.</param>
    /// <param name="logger">Logger. Null logs nothing. API keys are never logged.</param>
    public OpenAIEndpointManager(IEnumerable<string>? reservedIds = null, HttpClient? httpClient = null, ILogger? logger = null)
    {
        _reservedIds = new HashSet<string>(reservedIds ?? [], StringComparer.OrdinalIgnoreCase);
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient();
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>Raised after an endpoint is added, updated or removed. Raised outside the internal lock.</summary>
    public event Action<OpenAIEndpointChange>? Changed;

    /// <summary>The options of every managed endpoint.</summary>
    public IReadOnlyList<OpenAICompatibleOptions> Endpoints
    {
        get
        {
            lock (_gate)
            {
                return _entries.Values.Select(e => e.Options).ToList();
            }
        }
    }

    /// <summary>The provider of every managed endpoint.</summary>
    public IReadOnlyList<ILocalModelProvider> Providers
    {
        get
        {
            lock (_gate)
            {
                return _entries.Values.Select(e => (ILocalModelProvider)e.Provider).ToList();
            }
        }
    }

    public bool Contains(string id)
    {
        lock (_gate)
        {
            return _entries.ContainsKey(id);
        }
    }

    /// <summary>Returns the provider for an id, or null when no endpoint has that id.</summary>
    public ILocalModelProvider? TryGetProvider(string id)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(id, out var entry) ? entry.Provider : null;
        }
    }

    /// <summary>Adds an endpoint. Throws when the id is already used or reserved.</summary>
    public OpenAICompatibleProvider Add(OpenAICompatibleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        EnsureNotDisposed();

        OpenAICompatibleProvider provider;
        lock (_gate)
        {
            if (_reservedIds.Contains(options.Id))
            {
                throw new ArgumentException($"The id '{options.Id}' is used by a built-in provider.", nameof(options));
            }

            if (_entries.ContainsKey(options.Id))
            {
                throw new ArgumentException($"An endpoint with id '{options.Id}' already exists. Use Update to change it.", nameof(options));
            }

            provider = new OpenAICompatibleProvider(options, _http);
            _entries[options.Id] = new Entry(options, provider);
        }

        _logger.LogInformation("Added OpenAI-compatible endpoint {Id}", options.Id);
        Changed?.Invoke(new OpenAIEndpointChange(options.Id, OpenAIEndpointChangeKind.Added));
        return provider;
    }

    /// <summary>Replaces the endpoint with the same id. Throws when no endpoint has that id.</summary>
    public OpenAICompatibleProvider Update(OpenAICompatibleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        EnsureNotDisposed();

        OpenAICompatibleProvider provider;
        lock (_gate)
        {
            if (!_entries.ContainsKey(options.Id))
            {
                throw new KeyNotFoundException($"No endpoint with id '{options.Id}' exists. Use Add to create it.");
            }

            provider = new OpenAICompatibleProvider(options, _http);
            _entries[options.Id] = new Entry(options, provider);
        }

        _logger.LogInformation("Updated OpenAI-compatible endpoint {Id}", options.Id);
        Changed?.Invoke(new OpenAIEndpointChange(options.Id, OpenAIEndpointChangeKind.Updated));
        return provider;
    }

    /// <summary>Adds the endpoint, or replaces it when the id exists. Returns the provider.</summary>
    public OpenAICompatibleProvider AddOrUpdate(OpenAICompatibleOptions options) =>
        Contains(options.Id) ? Update(options) : Add(options);

    /// <summary>Removes an endpoint. Returns false when no endpoint has that id.</summary>
    public bool Remove(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (_gate)
        {
            if (!_entries.Remove(id))
            {
                return false;
            }
        }

        _logger.LogInformation("Removed OpenAI-compatible endpoint {Id}", id);
        Changed?.Invoke(new OpenAIEndpointChange(id, OpenAIEndpointChangeKind.Removed));
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    private void EnsureNotDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private sealed record Entry(OpenAICompatibleOptions Options, OpenAICompatibleProvider Provider);
}
