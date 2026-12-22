namespace TNagy.AIRuntime.Internal;

/// <summary>
/// Shared ledger of the model memory that loaded models hold, and the disk space that downloads reserve, across all providers
/// of one runtime. Each check and each update is one critical section, so two loads on different providers cannot both pass
/// a check that only one of them fits. The governor never calls into a provider, so providers may call it while they hold
/// their own locks without risking a deadlock.
/// </summary>
internal sealed class ResourceGovernor
{
    private readonly object _gate = new();
    private readonly Dictionary<(string Owner, string Model), ModelEntry> _models = new();
    private readonly List<DiskReservation> _reservations = new();

    /// <param name="maxModelMemoryBytes">Limit on the summed memory of all models. Null means no limit.</param>
    public ResourceGovernor(long? maxModelMemoryBytes)
    {
        if (maxModelMemoryBytes is { } max && max <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxModelMemoryBytes), "The model memory limit must be positive.");
        }

        MaxModelMemoryBytes = maxModelMemoryBytes;
    }

    public long? MaxModelMemoryBytes { get; }

    /// <summary>
    /// Reserves memory for a model that is about to load. The reservation counts against the limit at once, so loads that
    /// run in parallel are summed. Throws <see cref="InsufficientModelMemoryException"/> when the sum would exceed the limit.
    /// A model that is already counted returns a ticket that does nothing.
    /// </summary>
    public ModelTicket Admit(string owner, string model, long estimateBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(estimateBytes);
        lock (_gate)
        {
            PruneLocked(DateTimeOffset.UtcNow);
            var key = (owner, model);
            if (_models.ContainsKey(key))
            {
                return ModelTicket.None;
            }

            var committed = CommittedLocked();
            if (MaxModelMemoryBytes is { } max && committed + estimateBytes > max)
            {
                throw new InsufficientModelMemoryException(model, estimateBytes, Math.Max(0, max - committed), max);
            }

            var entry = new ModelEntry(estimateBytes, loading: true, expiresAt: null);
            _models[key] = entry;
            return new ModelTicket(this, key, entry);
        }
    }

    /// <summary>Removes the model from the ledger, whether it is loading or loaded. Later calls on its ticket do nothing.</summary>
    public void Release(string owner, string model)
    {
        lock (_gate)
        {
            _models.Remove((owner, model));
        }
    }

    /// <summary>Removes every model of one provider, for example when its server stops.</summary>
    public void ReleaseOwner(string owner)
    {
        lock (_gate)
        {
            foreach (var key in _models.Keys.Where(k => k.Owner == owner).ToList())
            {
                _models.Remove(key);
            }
        }
    }

    /// <summary>
    /// Replaces the loaded models of one provider with what the platform reports. Models that are still loading are kept.
    /// Used for platforms that can unload models by themselves, such as Ollama after its keep-alive expires.
    /// </summary>
    public void Reconcile(string owner, IEnumerable<(string Model, long Bytes, DateTimeOffset? ExpiresAt)> loaded)
    {
        lock (_gate)
        {
            var reported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (model, bytes, expiresAt) in loaded)
            {
                if (_models.TryGetValue((owner, model), out var current) && current.Loading)
                {
                    continue;
                }

                _models[(owner, model)] = new ModelEntry(bytes, loading: false, expiresAt);
                reported.Add(model);
            }

            foreach (var key in _models.Keys.Where(k => k.Owner == owner).ToList())
            {
                if (!_models[key].Loading && !reported.Contains(key.Model))
                {
                    _models.Remove(key);
                }
            }
        }
    }

    /// <summary>Current ledger: the sum of all models, loading or loaded, against the limit.</summary>
    public ModelMemoryUsage Snapshot()
    {
        lock (_gate)
        {
            PruneLocked(DateTimeOffset.UtcNow);
            var entries = _models
                .OrderBy(pair => pair.Key.Owner, StringComparer.Ordinal)
                .ThenBy(pair => pair.Key.Model, StringComparer.Ordinal)
                .Select(pair => new ModelMemoryEntry(pair.Key.Owner, pair.Key.Model, pair.Value.Bytes, pair.Value.Loading, pair.Value.ExpiresAt))
                .ToList();
            return new ModelMemoryUsage(CommittedLocked(), MaxModelMemoryBytes, entries);
        }
    }

    /// <summary>
    /// Reserves disk space for a download of <paramref name="bytes"/> on the volume of <paramref name="storage"/>. The space
    /// that other reservations on that volume hold is not free. Throws <see cref="InsufficientDiskSpaceException"/> when it does not fit.
    /// </summary>
    public DiskReservation Reserve(StorageInfo storage, long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        lock (_gate)
        {
            var reservation = new DiskReservation(this, DiskSpace.VolumeOf(storage.Path), bytes);
            CheckDiskLocked(reservation, storage, bytes);
            _reservations.Add(reservation);
            return reservation;
        }
    }

    internal void UpdateDisk(DiskReservation reservation, StorageInfo storage, long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        lock (_gate)
        {
            if (!_reservations.Contains(reservation))
            {
                return;
            }

            CheckDiskLocked(reservation, storage, bytes);
            reservation.Bytes = bytes;
        }
    }

    internal void ReleaseDisk(DiskReservation reservation)
    {
        lock (_gate)
        {
            _reservations.Remove(reservation);
        }
    }

    internal void CompleteEntry((string Owner, string Model) key, ModelEntry entry, long bytes, DateTimeOffset? expiresAt)
    {
        lock (_gate)
        {
            if (!IsCurrentLocked(key, entry))
            {
                return;
            }

            entry.Bytes = Math.Max(entry.Bytes, bytes);
            entry.Loading = false;
            entry.ExpiresAt = expiresAt;
        }
    }

    internal void AbandonEntry((string Owner, string Model) key, ModelEntry entry)
    {
        lock (_gate)
        {
            if (IsCurrentLocked(key, entry))
            {
                _models.Remove(key);
            }
        }
    }

    private void CheckDiskLocked(DiskReservation reservation, StorageInfo storage, long bytes)
    {
        var others = _reservations
            .Where(other => !ReferenceEquals(other, reservation) && other.Volume == reservation.Volume)
            .Sum(other => other.Bytes);
        var free = storage.FreeBytes - others;
        DiskSpace.Require(storage with { FreeBytes = free }, bytes);
    }

    private bool IsCurrentLocked((string Owner, string Model) key, ModelEntry entry) =>
        _models.TryGetValue(key, out var current) && ReferenceEquals(current, entry);

    private long CommittedLocked() => _models.Values.Sum(entry => entry.Bytes);

    private void PruneLocked(DateTimeOffset now)
    {
        foreach (var key in _models.Where(pair => !pair.Value.Loading && pair.Value.ExpiresAt is { } at && at <= now).Select(pair => pair.Key).ToList())
        {
            _models.Remove(key);
        }
    }

    internal sealed class ModelEntry(long bytes, bool loading, DateTimeOffset? expiresAt)
    {
        public long Bytes { get; set; } = bytes;

        public bool Loading { get; set; } = loading;

        public DateTimeOffset? ExpiresAt { get; set; } = expiresAt;
    }
}

/// <summary>Handle of one model in the ledger. Completing or abandoning it is idempotent and has no effect after the model was released.</summary>
internal sealed class ModelTicket
{
    public static readonly ModelTicket None = new(null, default, null);

    private readonly ResourceGovernor? _governor;
    private readonly (string Owner, string Model) _key;
    private readonly ResourceGovernor.ModelEntry? _entry;

    internal ModelTicket(ResourceGovernor? governor, (string Owner, string Model) key, ResourceGovernor.ModelEntry? entry)
    {
        _governor = governor;
        _key = key;
        _entry = entry;
    }

    /// <summary>Marks the model as loaded. <paramref name="bytes"/> raises the charge when it is above the estimate.</summary>
    public void Complete(long bytes, DateTimeOffset? expiresAt)
    {
        if (_governor is not null && _entry is not null)
        {
            _governor.CompleteEntry(_key, _entry, bytes, expiresAt);
        }
    }

    /// <summary>Removes the model when its load failed.</summary>
    public void Abandon()
    {
        if (_governor is not null && _entry is not null)
        {
            _governor.AbandonEntry(_key, _entry);
        }
    }
}

/// <summary>A disk reservation for a download. Dispose it when the download ends, whether it succeeded or not.</summary>
internal sealed class DiskReservation : IDisposable
{
    private readonly ResourceGovernor? _governor;
    private bool _disposed;

    internal DiskReservation(ResourceGovernor governor, string volume, long bytes)
    {
        _governor = governor;
        Volume = volume;
        Bytes = bytes;
    }

    public string Volume { get; }

    public long Bytes { get; internal set; }

    /// <summary>Sets the bytes that the download still has to write. <paramref name="storage"/> is a fresh reading of the volume.</summary>
    public void Update(StorageInfo storage, long remainingBytes)
    {
        if (!_disposed)
        {
            _governor?.UpdateDisk(this, storage, remainingBytes);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _governor?.ReleaseDisk(this);
    }
}
