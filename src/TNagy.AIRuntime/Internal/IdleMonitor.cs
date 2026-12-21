using Microsoft.Extensions.Logging;

namespace TNagy.AIRuntime.Internal;

/// <summary>
/// Calls <c>onIdle</c> when no request has been in flight for <c>idleAfter</c>. Requests are tracked with <see cref="Begin"/>.
/// The monitor only runs while armed, which the provider does while it owns a running server process.
/// </summary>
internal sealed class IdleMonitor : IDisposable
{
    private readonly TimeSpan _idleAfter;
    private readonly Func<Task> _onIdle;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly TimeSpan _period;
    private Timer? _timer;
    private long _lastActivityMs = Environment.TickCount64;
    private int _inFlight;
    private int _stopping;
    private bool _disposed;

    public IdleMonitor(TimeSpan idleAfter, Func<Task> onIdle, ILogger logger)
    {
        if (idleAfter <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(idleAfter), "The idle timeout must be positive.");
        }

        _idleAfter = idleAfter;
        _onIdle = onIdle ?? throw new ArgumentNullException(nameof(onIdle));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _period = TimeSpan.FromMilliseconds(Math.Clamp(idleAfter.TotalMilliseconds / 4, 50, 30_000));
    }

    public int InFlight => Volatile.Read(ref _inFlight);

    /// <summary>True when no request is in flight and the idle timeout has passed since the last activity.</summary>
    public bool IsIdle =>
        InFlight == 0 && Environment.TickCount64 - Interlocked.Read(ref _lastActivityMs) >= _idleAfter.TotalMilliseconds;

    /// <summary>Marks a request as in flight until the returned scope is disposed.</summary>
    public IDisposable Begin()
    {
        Interlocked.Increment(ref _inFlight);
        Touch();
        return new Scope(this);
    }

    public void Arm()
    {
        lock (_gate)
        {
            if (_disposed || _timer is not null)
            {
                return;
            }

            Touch();
            _timer = new Timer(Check, null, _period, _period);
        }
    }

    public void Disarm()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }

        Disarm();
    }

    private void Touch() => Interlocked.Exchange(ref _lastActivityMs, Environment.TickCount64);

    private void Check(object? state)
    {
        if (!IsIdle || Interlocked.Exchange(ref _stopping, 1) == 1)
        {
            return;
        }

        _ = RunOnIdleAsync();
    }

    private async Task RunOnIdleAsync()
    {
        try
        {
            await _onIdle();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Stopping the idle server failed.");
        }
        finally
        {
            Volatile.Write(ref _stopping, 0);
        }
    }

    private sealed class Scope(IdleMonitor monitor) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                Interlocked.Decrement(ref monitor._inFlight);
                monitor.Touch();
            }
        }
    }
}
