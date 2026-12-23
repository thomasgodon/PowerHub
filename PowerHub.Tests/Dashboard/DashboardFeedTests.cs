using System.Diagnostics;
using System.Text.Json;
using PowerHub.Domain;
using PowerHub.Tests.Fakes;

namespace PowerHub.Tests.Dashboard;

/// <summary>
/// From a change on the board to a snapshot for the listeners: the rate limit, the keep-alive
/// and "nobody listening, nothing built", on a fake clock.
/// </summary>
public class DashboardFeedTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(250);

    private static double? Voltage(JsonElement snapshot, int device = 0)
        => snapshot.GetProperty("lines")[0].GetProperty("devices")[device].GetProperty("values")
            .EnumerateArray()
            .Single(value => value.GetProperty("key").GetString() == "voltage")
            .GetProperty("value") is { ValueKind: JsonValueKind.Number } number ? number.GetDouble() : null;

    [Fact]
    public void A_new_listener_gets_the_state_of_this_moment_at_once()
    {
        var rig = new DashboardRig(2);
        rig.Answer(1, (MeterQuantity.Voltage, 230.2));
        rig.Time.Advance(TimeSpan.FromMinutes(10));

        using var listener = rig.Feed.Subscribe();

        var snapshot = Assert.Single(DashboardRig.Read(listener));
        Assert.Equal("2026-01-01T12:10:00.000Z", snapshot.GetProperty("generatedAt").GetString());
        Assert.Equal("1.2.3", snapshot.GetProperty("hubVersion").GetString());
        Assert.Equal(230.2, Voltage(snapshot));
        Assert.Null(Voltage(snapshot, device: 1));
        Assert.Equal(1, rig.Feed.Listeners);
    }

    [Fact]
    public void A_reading_is_in_the_snapshot_of_the_next_tick()
    {
        var rig = new DashboardRig(2);
        using var listener = rig.Feed.Subscribe();
        DashboardRig.Read(listener);

        rig.Answer(1, (MeterQuantity.Voltage, 231.4));
        Assert.Empty(DashboardRig.Read(listener)); // the observer only takes a note

        rig.Time.Advance(Tick);
        Assert.True(rig.Feed.Tick());

        Assert.Equal(231.4, Voltage(Assert.Single(DashboardRig.Read(listener))));
    }

    [Fact]
    public void Changes_between_two_ticks_share_one_snapshot()
    {
        var rig = new DashboardRig(3);
        using var listener = rig.Feed.Subscribe();
        DashboardRig.Read(listener);

        for (var change = 0; change < 50; change++)
        {
            rig.Answer(1 + (change % 3), (MeterQuantity.Voltage, 200 + change));
        }

        rig.Board.UpdateLine("line1", state => state with { Connected = true });
        rig.Time.Advance(Tick);
        rig.Feed.Tick();

        var snapshot = Assert.Single(DashboardRig.Read(listener));
        Assert.Equal(248, Voltage(snapshot, device: 0));
        Assert.Equal(249, Voltage(snapshot, device: 1));
        Assert.Equal(247, Voltage(snapshot, device: 2));
        Assert.True(snapshot.GetProperty("lines")[0].GetProperty("connected").GetBoolean());
    }

    [Fact]
    public void Without_a_change_nothing_is_sent_until_the_keep_alive_is_due()
    {
        var rig = new DashboardRig(1);
        using var listener = rig.Feed.Subscribe();
        DashboardRig.Read(listener);

        // Just under five seconds of ticks.
        for (var tick = 1; tick < 20; tick++)
        {
            rig.Time.Advance(Tick);
            Assert.False(rig.Feed.Tick(), $"tick {tick}");
        }

        Assert.Empty(DashboardRig.Read(listener));

        rig.Time.Advance(Tick);
        Assert.True(rig.Feed.Tick());

        // The same state, a newer moment: "nothing new", not "connection lost".
        var snapshot = Assert.Single(DashboardRig.Read(listener));
        Assert.Equal("2026-01-01T12:00:05.000Z", snapshot.GetProperty("generatedAt").GetString());
    }

    [Fact]
    public void The_keep_alive_counts_from_the_last_snapshot_whatever_caused_it()
    {
        var rig = new DashboardRig(1);
        using var listener = rig.Feed.Subscribe();

        rig.Time.Advance(TimeSpan.FromSeconds(4));
        rig.Answer(1, (MeterQuantity.Voltage, 230));
        Assert.True(rig.Feed.Tick());

        rig.Time.Advance(TimeSpan.FromSeconds(4));
        Assert.False(rig.Feed.Tick());

        rig.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(rig.Feed.Tick());
    }

    [Fact]
    public void An_output_that_changes_its_status_is_in_the_next_snapshot_although_it_announces_nothing()
    {
        var rig = new DashboardRig(1);
        using var listener = rig.Feed.Subscribe();
        DashboardRig.Read(listener);

        rig.Mqtt.Connected = false;
        rig.Time.Advance(Tick);
        Assert.True(rig.Feed.Tick());

        var snapshot = Assert.Single(DashboardRig.Read(listener));
        Assert.False(snapshot.GetProperty("outputs")[0].GetProperty("connected").GetBoolean());

        rig.Time.Advance(Tick);
        Assert.False(rig.Feed.Tick());
    }

    [Fact]
    public void While_nobody_listens_nothing_is_built()
    {
        var rig = new DashboardRig(1);

        for (var second = 0; second < 60; second++)
        {
            rig.Answer(1, (MeterQuantity.Voltage, 230 + second));
            rig.Time.Advance(TimeSpan.FromSeconds(1));
            Assert.False(rig.Feed.Tick());
        }

        Assert.Equal(0, rig.Feed.Listeners);

        // And whoever comes then starts from now, not from a minute ago.
        using var listener = rig.Feed.Subscribe();
        Assert.Equal(289, Voltage(Assert.Single(DashboardRig.Read(listener))));
    }

    [Fact]
    public void The_snapshot_for_a_single_request_is_built_at_that_moment()
    {
        var rig = new DashboardRig(1);
        rig.Answer(1, (MeterQuantity.Voltage, 230.2));
        rig.Time.Advance(TimeSpan.FromHours(1));

        using var document = JsonDocument.Parse(rig.Feed.Latest);

        Assert.Equal("2026-01-01T13:00:00.000Z", document.RootElement.GetProperty("generatedAt").GetString());
        Assert.Equal(230.2, Voltage(document.RootElement));
        Assert.Equal(0, rig.Feed.Listeners);
    }

    [Fact]
    public void A_listener_that_leaves_is_no_longer_served()
    {
        var rig = new DashboardRig(1);
        var gone = rig.Feed.Subscribe();
        using var stays = rig.Feed.Subscribe();
        DashboardRig.Read(stays);

        gone.Dispose();
        rig.Answer(1, (MeterQuantity.Voltage, 230));
        rig.Feed.Tick();

        Assert.Equal(1, rig.Feed.Listeners);
        Assert.Single(DashboardRig.Read(stays));
    }

    [Fact]
    public void A_listener_that_never_reads_does_not_slow_the_board_or_another_listener_down()
    {
        var rig = new DashboardRig(1);
        using var dead = rig.Feed.Subscribe();
        using var alive = rig.Feed.Subscribe();
        DashboardRig.Read(alive);
        var received = 0;

        var watch = Stopwatch.StartNew();
        for (var round = 1; round <= 5_000; round++)
        {
            rig.Answer(1, (MeterQuantity.Voltage, round % 250));
            rig.Time.Advance(Tick);
            rig.Feed.Tick();
            received += DashboardRig.Read(alive).Count;
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"5000 rounds took {watch.Elapsed}.");
        Assert.Equal(5_000, received);
        Assert.Equal(4, DashboardRig.Read(dead).Count); // its queue stayed as small as it is
    }

    [Fact]
    public void The_observer_only_takes_a_note()
    {
        var rig = new DashboardRig(1);
        using var listener = rig.Feed.Subscribe();
        DashboardRig.Read(listener);

        // A hundred thousand changes without a tick: nothing is built, nothing queues up.
        var state = rig.Answer(1, (MeterQuantity.Voltage, 230));
        var watch = Stopwatch.StartNew();
        for (var change = 0; change < 100_000; change++)
        {
            rig.Feed.MeterChanged(state);
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"Took {watch.Elapsed}.");
        Assert.Empty(DashboardRig.Read(listener));
    }
}
