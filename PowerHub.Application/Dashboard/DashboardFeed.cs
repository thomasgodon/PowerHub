using System.Threading.Channels;
using PowerHub.Application.Board;
using PowerHub.Application.Outputs;

namespace PowerHub.Application.Dashboard;

/// <summary>What the host serves the dashboard from: the hub's state as JSON, once or as a stream.</summary>
public interface IDashboardFeed
{
    /// <summary>The hub's state right now, as the JSON of one snapshot.</summary>
    string Latest { get; }

    /// <summary>How many listeners are connected.</summary>
    int Listeners { get; }

    /// <summary>
    /// A listener: gets the current snapshot at once and every new one after it. Dispose it when
    /// the listener goes away.
    /// </summary>
    IDashboardSubscription Subscribe();
}

/// <summary>One listener's own queue of snapshots.</summary>
public interface IDashboardSubscription : IDisposable
{
    /// <summary>Snapshots as JSON, oldest first. Completed when the subscription is disposed.</summary>
    ChannelReader<string> Snapshots { get; }
}

/// <summary>
/// The dashboard's side of the meter board. As an observer it only notes that something changed
/// and returns: a poll never waits for a page. <see cref="Tick"/>, called a few times a second
/// by <see cref="DashboardService"/>, turns the notes into at most one snapshot per call.
/// <para>
/// Nobody listening, nothing built: without an open page the hub does no work for the dashboard
/// beyond setting a flag.
/// </para>
/// </summary>
internal sealed class DashboardFeed(
    IMeterBoard board,
    IEnumerable<IOutputStatus> outputs,
    TimeProvider time,
    string hubVersion) : IDashboardFeed, IMeterBoardObserver
{
    /// <summary>
    /// A snapshot is sent at least this often while somebody listens, also when nothing changed
    /// (every device unavailable): the page can then tell "nothing new" from "connection lost".
    /// </summary>
    public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(5);

    private readonly SnapshotBroadcaster _broadcaster = new();
    private readonly IOutputStatus[] _outputs = [.. outputs];
    private readonly Lock _gate = new();
    private int _changed = 1;
    private DateTimeOffset? _publishedAt;
    private string? _publishedOutputs;

    public DashboardFeed(IMeterBoard board, IEnumerable<IOutputStatus> outputs, TimeProvider time)
        : this(board, outputs, time, HubVersion.Current)
    {
    }

    public int Listeners => _broadcaster.Listeners;

    /// <summary>
    /// Built now, whether or not anybody listens: what <c>/api/snapshot</c> answers is never
    /// older than the request.
    /// </summary>
    public string Latest => Serialize(time.GetUtcNow());

    public void MeterChanged(MeterState state) => Volatile.Write(ref _changed, 1);

    public void LineChanged(LineState state) => Volatile.Write(ref _changed, 1);

    public IDashboardSubscription Subscribe()
    {
        lock (_gate)
        {
            // A fresh snapshot first, so that the new listener starts from now and not from
            // whenever the last listener left.
            Publish(time.GetUtcNow());
            return _broadcaster.Subscribe();
        }
    }

    /// <summary>
    /// Publishes one snapshot when something changed since the last one, or when the keep-alive
    /// is due. Changes between two calls share one snapshot, which is what limits the rate.
    /// </summary>
    /// <returns>Whether a snapshot was published.</returns>
    public bool Tick()
    {
        lock (_gate)
        {
            if (_broadcaster.Listeners == 0)
            {
                return false;
            }

            var now = time.GetUtcNow();

            // The outputs do not announce their changes (a broker that went away): look.
            var changed = Volatile.Read(ref _changed) == 1 || OutputStates() != _publishedOutputs;
            var keepAliveDue = _publishedAt is not { } at || now - at >= KeepAliveInterval;
            if (!changed && !keepAliveDue)
            {
                return false;
            }

            Publish(now);
            return true;
        }
    }

    private void Publish(DateTimeOffset now)
    {
        // Cleared before the board is read: a change during the build is in the next snapshot
        // at the latest, never lost.
        Volatile.Write(ref _changed, 0);
        _publishedOutputs = OutputStates();
        _publishedAt = now;
        _broadcaster.Publish(Serialize(now));
    }

    private string Serialize(DateTimeOffset now)
        => HubSnapshotJson.Serialize(HubSnapshotBuilder.Build(board, _outputs, hubVersion, now));

    private string OutputStates()
        => string.Join('|', _outputs.Select(output => $"{output.Name}:{output.Enabled}:{output.Active}:{output.Connected}"));
}
