namespace Agash.StreamTransport.Threading;

/// <summary>
/// What a dedicated thread waits on: until a deadline or a signal. A timer callback reaches its waiter
/// through the thread pool, which under load adds tens of milliseconds, so on the system clock the thread
/// sleeps in the kernel itself: on a high-resolution waitable timer on Windows, whose wake is independent
/// of the system tick, and on an event elsewhere. A clock of another kind (a test's) keeps its own time and
/// wakes the thread through its timers.
/// </summary>
internal sealed class DeadlineSignal : IDisposable
{
    // How long a wait with no deadline sleeps on a waitable timer, which always has a due time.
    private static readonly TimeSpan _idle = TimeSpan.FromHours(1);

    private readonly TimeProvider _time;
    private readonly Func<TimeSpan> _now;
    private readonly ManualResetEventSlim _event = new();
    private readonly WaitableTimer? _waitable;
    private ITimer? _timer;
    private int _signalled;

    /// <summary>Initializes a new instance of the <see cref="DeadlineSignal"/> class: a signal on a clock.</summary>
    /// <param name="time">The clock's time provider.</param>
    /// <param name="now">Reads the clock deadlines are given on.</param>
    public DeadlineSignal(TimeProvider time, Func<TimeSpan> now)
    {
        _time = time;
        _now = now;
        if (OperatingSystem.IsWindows() && time == TimeProvider.System)
        {
            _waitable = WaitableTimer.TryCreate();
        }
    }

    /// <summary>Ends the current wait, or the next one if none is running.</summary>
    public void Signal()
    {
        Volatile.Write(ref _signalled, 1);
        if (OperatingSystem.IsWindows() && _waitable is { } waitable)
        {
            waitable.Set(TimeSpan.FromTicks(1));
        }
        else
        {
            _event.Set();
        }
    }

    /// <summary>Waits for a signal or for the clock to reach the deadline; may return early.</summary>
    /// <param name="deadline">The deadline on the clock, or null for no deadline.</param>
    public void WaitUntil(TimeSpan? deadline)
    {
        if (Interlocked.Exchange(ref _signalled, 0) == 1)
        {
            return;
        }

        TimeSpan? remaining = deadline - _now();
        if (remaining <= TimeSpan.Zero)
        {
            return;
        }

        if (OperatingSystem.IsWindows() && _waitable is { } waitable)
        {
            waitable.Set(remaining ?? _idle);

            // A signal before the timer was armed above was overwritten by it, and left its flag.
            if (Volatile.Read(ref _signalled) == 0)
            {
                _ = waitable.WaitOne();
            }

            return;
        }

        if (_time == TimeProvider.System)
        {
            _ = _event.Wait(remaining ?? Timeout.InfiniteTimeSpan);
        }
        else
        {
            // ! The state is the object the callback was registered with.
            _timer ??= _time.CreateTimer(
                static state => ((DeadlineSignal)state!).Signal(),
                this,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan
            );
            // A timer's due time counts from when it is armed, so time that passes between reading the clock and
            // arming would push the deadline back by that much: arm again until the clock read before arming is
            // still the clock after it.
            TimeSpan before = _now();
            while (true)
            {
                remaining = deadline - before;
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }

                _ = _timer.Change(remaining ?? Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                TimeSpan after = _now();
                if (after == before)
                {
                    _event.Wait();
                    break;
                }

                before = after;
            }
        }

        // A signal after this reset left its flag, which the next wait reads first.
        _event.Reset();
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _event.Dispose();
        _waitable?.Dispose();
    }
}
