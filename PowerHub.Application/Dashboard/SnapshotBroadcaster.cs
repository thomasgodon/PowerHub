using System.Threading.Channels;

namespace PowerHub.Application.Dashboard;

/// <summary>
/// Hands every snapshot to every listener (a browser with the page open), without a listener
/// being able to slow the hub down or make it grow.
/// <para>
/// Each listener has a small queue of its own. When a listener is slower than the hub, its
/// <b>oldest</b> queued snapshot is dropped: a snapshot is the whole state, so a slow browser
/// gets fewer updates and misses nothing. Publishing never waits.
/// </para>
/// </summary>
internal sealed class SnapshotBroadcaster
{
    /// <summary>How many snapshots wait for one listener at most.</summary>
    public const int QueueLength = 4;

    private readonly Lock _gate = new();
    private Subscription[] _listeners = [];
    private string? _latest;

    /// <summary>The newest snapshot; null before the first.</summary>
    public string? Latest
    {
        get
        {
            lock (_gate)
            {
                return _latest;
            }
        }
    }

    public int Listeners
    {
        get
        {
            lock (_gate)
            {
                return _listeners.Length;
            }
        }
    }

    /// <summary>Makes a snapshot the latest one and queues it for every listener. Never blocks.</summary>
    public void Publish(string snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_gate)
        {
            _latest = snapshot;
            foreach (var listener in _listeners)
            {
                listener.Offer(snapshot);
            }
        }
    }

    /// <summary>
    /// Adds a listener. It gets the latest snapshot at once (when there is one) and every later
    /// one, in order. Dispose the subscription when the listener goes away.
    /// </summary>
    public IDashboardSubscription Subscribe()
    {
        var subscription = new Subscription(this);

        lock (_gate)
        {
            if (_latest is { } latest)
            {
                subscription.Offer(latest);
            }

            _listeners = [.. _listeners, subscription];
        }

        return subscription;
    }

    private void Remove(Subscription subscription)
    {
        lock (_gate)
        {
            _listeners = [.. _listeners.Where(listener => !ReferenceEquals(listener, subscription))];
        }
    }

    private sealed class Subscription(SnapshotBroadcaster owner) : IDashboardSubscription
    {
        private readonly Channel<string> _queue = Channel.CreateBounded<string>(new BoundedChannelOptions(QueueLength)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

        public ChannelReader<string> Snapshots => _queue.Reader;

        // With DropOldest a write always succeeds, or the listener is gone.
        public void Offer(string snapshot) => _queue.Writer.TryWrite(snapshot);

        public void Dispose()
        {
            owner.Remove(this);
            _queue.Writer.TryComplete();
        }
    }
}
