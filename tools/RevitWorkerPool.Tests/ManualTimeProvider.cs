using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RevitWorkerPool.Tests;

/// <summary>
/// Deterministic monotonic <see cref="TimeProvider"/> for headless watchdog tests.
/// Advancing time fires due timers in chronological order at their exact due timestamps.
/// </summary>
internal sealed class WatchdogManualTimeProvider : TimeProvider
{
    private readonly object _sync = new();
    private readonly List<ManualTimer> _timers = new();
    private long _nowTicks;
    private DateTimeOffset _startUtc;

    public WatchdogManualTimeProvider(DateTimeOffset? startUtc = null)
    {
        _startUtc = startUtc ?? new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp()
    {
        lock (_sync)
        {
            return _nowTicks;
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_sync)
        {
            return _startUtc.AddTicks(_nowTicks);
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        lock (_sync)
        {
            _timers.Add(timer);
        }

        return timer;
    }

    public async Task WaitForActiveTimerCountAsync(int minCount, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            lock (_sync)
            {
                int active = 0;
                foreach (ManualTimer t in _timers)
                {
                    if (!t.Disposed && t.NextDueTicks.HasValue)
                    {
                        active++;
                    }
                }

                if (active >= minCount)
                {
                    return;
                }
            }

            await Task.Delay(5).ConfigureAwait(false);
        }

        throw new TimeoutException($"Timed out waiting for at least {minCount} active timer(s).");
    }

    public void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delta), "Delta must be non-negative.");
        }

        long targetTicks;
        lock (_sync)
        {
            targetTicks = _nowTicks + delta.Ticks;
        }

        while (true)
        {
            ManualTimer? nextTimer = null;
            long nextDueTicks = long.MaxValue;
            TimerCallback? callback = null;
            object? state = null;

            lock (_sync)
            {
                foreach (ManualTimer timer in _timers)
                {
                    if (timer.Disposed || timer.NextDueTicks is not long due || due > targetTicks)
                    {
                        continue;
                    }

                    if (due < nextDueTicks)
                    {
                        nextDueTicks = due;
                        nextTimer = timer;
                    }
                }

                if (nextTimer is null)
                {
                    _nowTicks = targetTicks;
                    return;
                }

                _nowTicks = nextDueTicks;
                callback = nextTimer.Callback;
                state = nextTimer.State;
                nextTimer.NextDueTicks = nextTimer.PeriodTicks > 0
                    ? nextDueTicks + nextTimer.PeriodTicks
                    : null;
            }

            callback(state);
        }
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly WatchdogManualTimeProvider _owner;
        public TimerCallback Callback { get; }
        public object? State { get; }
        public long? NextDueTicks { get; set; }
        public long PeriodTicks { get; private set; }
        public bool Disposed { get; private set; }

        public ManualTimer(WatchdogManualTimeProvider owner, TimerCallback callback, object? state)
        {
            _owner = owner;
            Callback = callback;
            State = state;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_owner._sync)
            {
                if (Disposed)
                {
                    return false;
                }

                if (dueTime == Timeout.InfiniteTimeSpan)
                {
                    NextDueTicks = null;
                    PeriodTicks = -1;
                    return true;
                }

                if (dueTime < TimeSpan.Zero)
                {
                    throw new ArgumentOutOfRangeException(nameof(dueTime));
                }

                NextDueTicks = _owner._nowTicks + dueTime.Ticks;
                PeriodTicks = period == Timeout.InfiniteTimeSpan ? -1 : period.Ticks;
                return true;
            }
        }

        public void Dispose()
        {
            lock (_owner._sync)
            {
                Disposed = true;
                NextDueTicks = null;
                _owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
