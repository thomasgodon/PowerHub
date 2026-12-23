using System.Diagnostics;
using PowerHub.Application.Dashboard;

namespace PowerHub.Tests.Dashboard;

/// <summary>Snapshots to any number of listeners, none of which can hold the hub up.</summary>
public class SnapshotBroadcasterTests
{
    private static List<string> Read(IDashboardSubscription subscription)
    {
        var snapshots = new List<string>();
        while (subscription.Snapshots.TryRead(out var snapshot))
        {
            snapshots.Add(snapshot);
        }

        return snapshots;
    }

    [Fact]
    public void Every_listener_gets_every_snapshot_in_order()
    {
        var broadcaster = new SnapshotBroadcaster();
        using var first = broadcaster.Subscribe();
        using var second = broadcaster.Subscribe();

        broadcaster.Publish("a");
        broadcaster.Publish("b");

        Assert.Equal(["a", "b"], Read(first));
        Assert.Equal(["a", "b"], Read(second));
        Assert.Equal(2, broadcaster.Listeners);
    }

    [Fact]
    public void A_new_listener_gets_the_latest_snapshot_at_once_and_not_the_ones_before_it()
    {
        var broadcaster = new SnapshotBroadcaster();
        broadcaster.Publish("a");
        broadcaster.Publish("b");

        using var listener = broadcaster.Subscribe();

        Assert.Equal(["b"], Read(listener));
        Assert.Equal("b", broadcaster.Latest);
    }

    [Fact]
    public void Before_the_first_snapshot_there_is_nothing_to_get()
    {
        var broadcaster = new SnapshotBroadcaster();

        using var listener = broadcaster.Subscribe();

        Assert.Null(broadcaster.Latest);
        Assert.Empty(Read(listener));
    }

    [Fact]
    public void A_listener_that_does_not_keep_up_loses_its_oldest_snapshots()
    {
        var broadcaster = new SnapshotBroadcaster();
        using var slow = broadcaster.Subscribe();

        for (var number = 1; number <= 10; number++)
        {
            broadcaster.Publish(number.ToString());
        }

        // The newest ones are kept: it ends up where everybody else is.
        Assert.Equal(["7", "8", "9", "10"], Read(slow));
        Assert.Equal(4, SnapshotBroadcaster.QueueLength);
    }

    [Fact]
    public void A_listener_that_never_reads_does_not_hold_up_publishing_or_another_listener()
    {
        var broadcaster = new SnapshotBroadcaster();
        using var dead = broadcaster.Subscribe();
        using var alive = broadcaster.Subscribe();
        var read = new List<string>();

        var watch = Stopwatch.StartNew();
        for (var number = 1; number <= 100_000; number++)
        {
            broadcaster.Publish(number.ToString());
            read.AddRange(Read(alive));
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Publishing took {watch.Elapsed}.");
        Assert.Equal(100_000, read.Count);
        Assert.Equal("100000", read[^1]);
    }

    [Fact]
    public async Task A_listener_that_went_away_is_removed_and_its_queue_ends()
    {
        var broadcaster = new SnapshotBroadcaster();
        var gone = broadcaster.Subscribe();
        using var stays = broadcaster.Subscribe();
        broadcaster.Publish("a");

        gone.Dispose();
        broadcaster.Publish("b");

        Assert.Equal(1, broadcaster.Listeners);
        Assert.Equal(["a", "b"], Read(stays));

        // What was queued can still be read; then the queue is complete.
        Assert.Equal(["a"], Read(gone));
        Assert.False(await gone.Snapshots.WaitToReadAsync());
    }

    [Fact]
    public void Leaving_twice_is_harmless()
    {
        var broadcaster = new SnapshotBroadcaster();
        var listener = broadcaster.Subscribe();

        listener.Dispose();
        listener.Dispose();

        Assert.Equal(0, broadcaster.Listeners);
    }

    [Fact]
    public async Task A_waiting_listener_is_woken_by_the_next_snapshot()
    {
        var broadcaster = new SnapshotBroadcaster();
        using var listener = broadcaster.Subscribe();

        var waiting = listener.Snapshots.WaitToReadAsync().AsTask();
        Assert.False(waiting.IsCompleted);

        broadcaster.Publish("a");

        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["a"], Read(listener));
    }

    [Fact]
    public async Task Listeners_can_come_and_go_while_snapshots_are_published()
    {
        var broadcaster = new SnapshotBroadcaster();
        using var stop = new CancellationTokenSource();

        var publishing = Task.Run(() =>
        {
            var number = 0;
            while (!stop.IsCancellationRequested)
            {
                broadcaster.Publish((++number).ToString());
            }
        });

        var visiting = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (var visit = 0; visit < 2_000; visit++)
            {
                using var listener = broadcaster.Subscribe();
                Read(listener);
            }
        })).ToArray();

        await Task.WhenAll(visiting).WaitAsync(TimeSpan.FromSeconds(30));
        await stop.CancelAsync();
        await publishing.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, broadcaster.Listeners);
    }
}
