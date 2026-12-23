using System.Collections.Concurrent;

namespace PowerHub.Application.Health;

/// <summary>
/// Whether the hub's own loops still move: what <c>GET /health</c> and the image's health check
/// answer with. A loop is announced once with <see cref="Watch"/> and calls <see cref="Beat"/> on
/// every pass, whether or not the other side answered. It is about the hub, not about what it is
/// connected to: a device or a broker that is offline does not make the hub unhealthy.
/// </summary>
public sealed class HubHeartbeat(TimeProvider timeProvider)
{
    /// <summary>A loop is never called stalled before it has been silent for this long.</summary>
    public static readonly TimeSpan MinimumLimit = TimeSpan.FromMinutes(2);

    private readonly ConcurrentDictionary<string, Loop> _loops = new();

    /// <summary>
    /// Announces a loop. Its time starts now, so a loop that never begins is noticed as well.
    /// </summary>
    /// <param name="loop">The loop's name, as the health text shows it: no host, no address.</param>
    /// <param name="longestPause">The longest the loop normally waits; three times this is allowed.</param>
    public void Watch(string loop, TimeSpan longestPause)
    {
        var limit = longestPause * 3;
        _loops[loop] = new Loop(limit > MinimumLimit ? limit : MinimumLimit, timeProvider.GetTimestamp());
    }

    /// <summary>The loop is alive. Called from the loop itself, on any thread.</summary>
    public void Beat(string loop)
    {
        if (_loops.TryGetValue(loop, out var watched))
        {
            watched.Beat(timeProvider.GetTimestamp());
        }
    }

    /// <summary>The state now. A hub without any loop is healthy.</summary>
    public HealthReport Check()
    {
        var stalled = _loops
            .Where(loop => timeProvider.GetElapsedTime(loop.Value.LastBeat) > loop.Value.Limit)
            .Select(loop => loop.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();

        return stalled.Length == 0
            ? new HealthReport(true, "healthy")
            : new HealthReport(false, $"unhealthy: stalled: {string.Join(", ", stalled)}");
    }

    private sealed class Loop(TimeSpan limit, long started)
    {
        private long _lastBeat = started;

        public TimeSpan Limit { get; } = limit;

        public long LastBeat => Volatile.Read(ref _lastBeat);

        public void Beat(long timestamp) => Volatile.Write(ref _lastBeat, timestamp);
    }
}

/// <param name="Healthy">Every loop moved recently.</param>
/// <param name="Text">One line for a person: "healthy", or which loops stalled.</param>
public sealed record HealthReport(bool Healthy, string Text);
