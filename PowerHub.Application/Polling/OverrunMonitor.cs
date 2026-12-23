namespace PowerHub.Application.Polling;

/// <summary>What <see cref="OverrunMonitor"/> has to say after a round.</summary>
internal enum OverrunVerdict
{
    /// <summary>Nothing to report.</summary>
    None,

    /// <summary>Rounds keep taking longer than the poll interval: tell the user, once.</summary>
    KeepsOverrunning,

    /// <summary>Rounds fit the interval again after a warning.</summary>
    FitsAgain,
}

/// <summary>
/// Notices when a line's rounds <b>keep</b> taking longer than its poll interval.
/// <para>
/// One slow round is normal (a slow read, a timeout) and is not reported. When most rounds of
/// the last minute overran, values update slower than configured, and on a serial line that is
/// physics: the user has to be told, once, and not again until rounds have fitted for a minute.
/// </para>
/// </summary>
internal sealed class OverrunMonitor
{
    private readonly TimeSpan _interval;
    private readonly TimeSpan _window;
    private readonly Queue<(DateTimeOffset At, TimeSpan Duration)> _rounds = new();
    private DateTimeOffset? _watchingSince;
    private bool _warned;

    public OverrunMonitor(TimeSpan interval)
    {
        _interval = interval;

        // "The last minute", or long enough to hold some rounds when the interval itself is long.
        _window = TimeSpan.FromTicks(Math.Max(TimeSpan.FromMinutes(1).Ticks, interval.Ticks * 10));
    }

    /// <summary>The duration of a typical round in the window: the median.</summary>
    public TimeSpan TypicalDuration
    {
        get
        {
            if (_rounds.Count == 0)
            {
                return TimeSpan.Zero;
            }

            var sorted = _rounds.Select(round => round.Duration).Order().ToArray();
            return sorted[sorted.Length / 2];
        }
    }

    /// <summary>Records a completed round.</summary>
    public OverrunVerdict Record(DateTimeOffset now, TimeSpan duration)
    {
        _watchingSince ??= now;
        _rounds.Enqueue((now, duration));
        while (_rounds.Peek().At <= now - _window)
        {
            _rounds.Dequeue();
        }

        // No verdict before a whole window was seen since the last one.
        if (now - _watchingSince < _window)
        {
            return OverrunVerdict.None;
        }

        var overruns = _rounds.Count(round => round.Duration > _interval);

        if (!_warned && overruns * 2 > _rounds.Count)
        {
            _warned = true;
            _watchingSince = now;
            return OverrunVerdict.KeepsOverrunning;
        }

        if (_warned && overruns * 10 <= _rounds.Count)
        {
            _warned = false;
            _watchingSince = now;
            return OverrunVerdict.FitsAgain;
        }

        return OverrunVerdict.None;
    }
}
