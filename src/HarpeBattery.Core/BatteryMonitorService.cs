namespace HarpeBattery.Core;

/// <summary>
/// Manages periodic battery polling (default every 5 minutes), single-flight refresh gating,
/// and strict suspension while Windows is sleeping so zero background HID traffic occurs during sleep.
/// </summary>
public sealed class BatteryMonitorService : IDisposable
{
    private readonly IMouseBatteryReader _reader;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly object _timerLock = new();

    private Timer? _timer;
    private TimeSpan _pollInterval;
    private volatile bool _isSuspended;
    private volatile bool _isRunning;
    private bool _disposed;

    public BatterySnapshot LatestSnapshot { get; private set; } = BatterySnapshot.Disconnected("Initializing...");

    public event Action<BatterySnapshot>? SnapshotUpdated;

    public BatteryMonitorService(
        IMouseBatteryReader reader,
        TimeSpan? pollInterval = null,
        Action<string>? log = null)
    {
        _reader = reader;
        _pollInterval = NormalizeInterval(pollInterval ?? TimeSpan.FromMinutes(5));
        _log = log;
    }

    public bool IsSuspended => _isSuspended;

    public TimeSpan PollInterval => _pollInterval;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_timerLock)
        {
            if (_isRunning)
            {
                return;
            }

            _isRunning = true;
            _isSuspended = false;
            _timer = new Timer(OnTimerTick, null, TimeSpan.Zero, _pollInterval);
        }

        _log?.Invoke($"BatteryMonitorService started (poll interval: {_pollInterval.TotalMinutes:0.#} min).");
    }

    public void UpdatePollInterval(TimeSpan newInterval)
    {
        var normalized = NormalizeInterval(newInterval);
        lock (_timerLock)
        {
            if (_pollInterval == normalized)
            {
                return;
            }

            _pollInterval = normalized;
            if (_isRunning && !_isSuspended && _timer is not null)
            {
                _timer.Change(_pollInterval, _pollInterval);
            }
        }

        _log?.Invoke($"Poll interval updated to {_pollInterval.TotalMinutes:0.#} min.");
    }

    /// <summary>
    /// Stops all periodic polling immediately when Windows enters sleep/suspend.
    /// </summary>
    public void Suspend()
    {
        lock (_timerLock)
        {
            _isSuspended = true;
            _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        _log?.Invoke("System suspending — battery polling paused.");
    }

    /// <summary>
    /// Resumes polling after Windows wakes from sleep, waiting briefly for USB hubs and the 8K dongle to re-enumerate.
    /// </summary>
    public async Task ResumeAsync(TimeSpan? settleDelay = null, CancellationToken cancellationToken = default)
    {
        TimeSpan delay = settleDelay ?? TimeSpan.FromSeconds(2.5);
        _log?.Invoke($"System resumed — waiting {delay.TotalSeconds:0.#}s for USB re-enumeration...");

        if (delay > TimeSpan.Zero)
        {
            try
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        lock (_timerLock)
        {
            if (_disposed)
            {
                return;
            }

            _isSuspended = false;
            if (_isRunning && _timer is not null)
            {
                _timer.Change(_pollInterval, _pollInterval);
            }
        }

        await RequestRefreshAsync("system-resume", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a single-flight battery poll (skipped if the system is currently suspended).
    /// </summary>
    public async Task<BatterySnapshot> RequestRefreshAsync(string reason, CancellationToken cancellationToken = default)
    {
        if (_disposed || _isSuspended)
        {
            return LatestSnapshot;
        }

        if (!await _pollGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            // A poll is already running; return latest snapshot rather than stacking concurrent HID reads.
            return LatestSnapshot;
        }

        try
        {
            if (_disposed || _isSuspended)
            {
                return LatestSnapshot;
            }

            BatterySnapshot previous = LatestSnapshot;
            BatterySnapshot next = await Task.Run(() => _reader.ReadBattery(previous), cancellationToken).ConfigureAwait(false);

            LatestSnapshot = next;
            _log?.Invoke(
                $"Poll ({reason}): State={next.State}, Mode={next.ConnectionMode}, " +
                $"Percent={(next.Percent.HasValue ? $"{next.Percent}%" : "n/a")}, Charging={next.IsCharging}" +
                (string.IsNullOrEmpty(next.Diagnostics) ? "" : $" | {next.Diagnostics}"));

            SnapshotUpdated?.Invoke(next);
            return next;
        }
        catch (OperationCanceledException)
        {
            return LatestSnapshot;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Poll ({reason}) failed: {ex.Message}");
            return LatestSnapshot;
        }
        finally
        {
            _pollGate.Release();
        }
    }

    private void OnTimerTick(object? _)
    {
        if (_isSuspended || _disposed)
        {
            return;
        }

        _ = RequestRefreshAsync("scheduled-timer");
    }

    private static TimeSpan NormalizeInterval(TimeSpan interval)
    {
        if (interval < TimeSpan.FromMinutes(1))
        {
            return TimeSpan.FromMinutes(1);
        }

        if (interval > TimeSpan.FromHours(2))
        {
            return TimeSpan.FromHours(2);
        }

        return interval;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_timerLock)
        {
            _isRunning = false;
            _isSuspended = true;
            _timer?.Dispose();
            _timer = null;
        }

        _pollGate.Dispose();
    }
}
