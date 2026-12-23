using PowerHub.Application.Lines;
using PowerHub.Tests.Fakes;
using static PowerHub.Tests.Fakes.FakeMeterDriver;

namespace PowerHub.Tests.Polling;

/// <summary>
/// Which meters are there and which are not: unavailable after three rounds without an answer,
/// asked less often from then on, available again with the first answer.
/// </summary>
public class AvailabilityTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    /// <summary>The moments, in seconds since the start, at which a unit id was asked for block A.</summary>
    private static double[] Asked(PollingRig rig, byte unitId) =>
    [
        .. rig.Client.Requests
            .Where(request => request.UnitId == unitId && request.Block == BlockA)
            .Select(request => (request.At - PollingRig.Start).TotalSeconds),
    ];

    [Fact]
    public async Task A_meter_that_stops_answering_is_unavailable_after_the_third_round()
    {
        var rig = PollingRig.WithMeters(1);
        await rig.Round();
        Assert.True(rig.Meter(1).Available);

        rig.Client.Silent(1);

        await rig.Round();
        Assert.True(rig.Meter(1).Available);
        Assert.Equal("no answer", rig.Meter(1).Problem);

        await rig.Round();
        Assert.True(rig.Meter(1).Available);
        Assert.Empty(rig.Log.Warnings);

        await rig.Round();
        Assert.False(rig.Meter(1).Available);

        var warning = Assert.Single(rig.Log.Warnings);
        Assert.Contains("meter1", warning);
        Assert.Contains("unit id 1", warning);
        Assert.Contains("does not answer (no answer)", warning);
        Assert.Contains("every 30 s", warning);
    }

    [Fact]
    public async Task A_round_that_is_missed_now_and_then_does_not_make_a_meter_unavailable()
    {
        var rig = PollingRig.WithMeters(1);

        for (var repeat = 0; repeat < 5; repeat++)
        {
            rig.Client.Answering(1);
            await rig.Round();
            rig.Client.Silent(1);
            await rig.Rounds(2);
        }

        Assert.True(rig.Meter(1).Available);
        Assert.Empty(rig.Log.Warnings);
    }

    [Fact]
    public async Task An_unavailable_meter_is_tried_once_per_retry_interval()
    {
        var rig = PollingRig.WithMeters(1, pollInterval: Second, offlineRetryInterval: TimeSpan.FromSeconds(30));
        rig.Client.Silent(1);

        await rig.RoundsAndWaits(100);

        // Three rounds one second apart (each takes the whole second: a timeout), then every 30 s.
        Assert.Equal([0, 1, 2, 32, 62, 92], Asked(rig, 1));
        Assert.Single(rig.Log.Warnings); // said once, not at every attempt
    }

    [Fact]
    public async Task A_meter_that_was_never_there_is_reported_once_and_tried_at_the_retry_interval()
    {
        var rig = PollingRig.WithMeters(2, pollInterval: Second, offlineRetryInterval: TimeSpan.FromSeconds(10));
        rig.Client.Silent(2);

        await rig.RoundsAndWaits(40);

        Assert.False(rig.Meter(2).Available);
        Assert.Null(rig.Meter(2).Reading);
        Assert.Contains("meter2", Assert.Single(rig.Log.Warnings));
        Assert.True(rig.Meter(1).Available);
    }

    [Fact]
    public async Task With_one_meter_switched_off_the_other_is_read_at_the_poll_interval()
    {
        var rig = PollingRig.WithMeters(2, pollInterval: Second, offlineRetryInterval: TimeSpan.FromSeconds(30));
        await rig.RoundAndWait();
        rig.Client.Silent(1);

        await rig.RoundsAndWaits(70);

        // Meter 2 was read in every one of the 71 rounds.
        Assert.Equal(71, Asked(rig, 2).Length);

        // Meter 1: three attempts until it is unavailable, then one per retry interval.
        var silent = Asked(rig, 1).Skip(1).ToArray();
        Assert.Equal(5, silent.Length);
        Assert.InRange(silent[3] - silent[2], 30, 31);
        Assert.InRange(silent[4] - silent[3], 30, 31);

        // Only those five rounds took longer than the interval, by one timeout each (1 s for
        // meter 1, 0.2 s for meter 2). Every other round started a second after the one before.
        Assert.Equal(
            TimeSpan.FromSeconds(1 + 65 + (5 * 1.2)),
            rig.Time.GetUtcNow() - PollingRig.Start);
    }

    [Fact]
    public async Task A_meter_that_answers_again_is_available_in_that_same_round()
    {
        var rig = PollingRig.WithMeters(1, pollInterval: Second, offlineRetryInterval: TimeSpan.FromSeconds(30));
        await rig.RoundAndWait();
        rig.Client.Silent(1);
        await rig.RoundsAndWaits(10);
        Assert.False(rig.Meter(1).Available);

        rig.Client.Answering(1);
        await rig.RoundsAndWaits(30); // somewhere in here its retry comes up

        var meter = rig.Meter(1);
        Assert.True(meter.Available);
        Assert.Null(meter.Problem);
        Assert.Single(rig.Log.Information, message => message.Contains("meter1") && message.Contains("answers again"));

        // And from then on it is read every round again.
        rig.Client.ClearRequests();
        await rig.RoundsAndWaits(5);
        Assert.Equal(5, Asked(rig, 1).Length);
    }

    [Fact]
    public async Task Becoming_unavailable_and_available_is_said_once_each_time()
    {
        var rig = PollingRig.WithMeters(1, pollInterval: Second, offlineRetryInterval: TimeSpan.FromSeconds(5));
        await rig.RoundAndWait();

        for (var repeat = 0; repeat < 3; repeat++)
        {
            rig.Client.Silent(1);
            await rig.RoundsAndWaits(20);
            rig.Client.Answering(1);
            await rig.RoundsAndWaits(20);
        }

        Assert.Equal(3, rig.Log.Warnings.Length);
        Assert.Equal(3, rig.Log.Information.Count(message => message.Contains("answers again")));
    }

    [Fact]
    public async Task The_first_answer_of_a_meter_is_announced_with_what_it_is()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Unit(1, block => block == SerialBlock
            ? BlockReadResult.Success(Registers(12345))
            : FakeLineClient.Zeros(block));

        await rig.Rounds(3);

        var message = Assert.Single(rig.Log.Information, message => message.Contains("answers:"));
        Assert.Contains("meter1", message);
        Assert.Contains("Fake Meters FM-1", message);
        Assert.Contains("serial number 12345", message);
    }

    // --- the line ---

    [Fact]
    public async Task While_the_line_is_down_its_meters_become_unavailable_without_any_timeout()
    {
        var rig = PollingRig.WithMeters(3, pollInterval: Second);
        await rig.RoundAndWait();
        rig.Client.ClearRequests();
        rig.Client.Down = "connection refused";

        await rig.Round();
        await rig.Round();
        Assert.All(rig.Board.Meters, meter => Assert.True(meter.Available));

        await rig.Round();

        Assert.All(rig.Board.Meters, meter =>
        {
            Assert.False(meter.Available);
            Assert.Equal("connection refused", meter.Problem);
        });
        Assert.Equal(3, rig.Client.Requests.Count); // one attempt to connect per round, nothing else
        Assert.Equal(PollingRig.Start.AddSeconds(1), rig.Time.GetUtcNow()); // and no time was spent waiting

        // The line's own warning says it for all of them.
        Assert.Contains("no connection", Assert.Single(rig.Log.Warnings));
    }

    [Fact]
    public async Task When_the_line_is_back_every_meter_is_asked_at_once()
    {
        var rig = PollingRig.WithMeters(3, pollInterval: Second, offlineRetryInterval: TimeSpan.FromMinutes(10));
        await rig.RoundAndWait();
        rig.Client.Down = "connection refused";
        await rig.RoundsAndWaits(10);
        Assert.All(rig.Board.Meters, meter => Assert.False(meter.Available));

        rig.Client.Down = null;
        rig.Client.ClearRequests();
        await rig.Round();

        Assert.All(rig.Board.Meters, meter => Assert.True(meter.Available));
        Assert.DoesNotContain(rig.Log.Information, message => message.Contains("answers again")); // the line said it
        Assert.Equal(2, rig.Log.Information.Count(message => message.Contains("connected to")));
    }

    [Fact]
    public async Task A_meter_that_stays_silent_after_the_line_came_back_is_reported_then()
    {
        var rig = PollingRig.WithMeters(2, pollInterval: Second);
        await rig.RoundAndWait();
        rig.Client.Down = "connection refused";
        await rig.RoundsAndWaits(5);
        Assert.Single(rig.Log.Warnings);

        rig.Client.Down = null;
        rig.Client.Silent(2);
        await rig.RoundAndWait();

        Assert.True(rig.Meter(1).Available);
        Assert.False(rig.Meter(2).Available);
        Assert.Equal("no answer", rig.Meter(2).Problem);
        Assert.Equal(2, rig.Log.Warnings.Length);
        Assert.Contains("meter2", rig.Log.Warnings[1]);
        Assert.Contains("does not answer", rig.Log.Warnings[1]);
    }

    [Fact]
    public async Task A_line_on_which_nothing_answers_stays_connected_and_keeps_trying_every_meter()
    {
        // What a gateway in the wrong mode looks like: the connection opens, nobody answers.
        var rig = PollingRig.WithMeters(2, pollInterval: Second, offlineRetryInterval: TimeSpan.FromSeconds(30));
        rig.Client.Silent(1);
        rig.Client.Silent(2);

        await rig.RoundsAndWaits(100);

        Assert.True(rig.Line.Connected);
        Assert.Equal(2, rig.Log.Warnings.Length); // one per meter, none about the line
        Assert.True(Asked(rig, 1).Length >= 5);
        Assert.True(Asked(rig, 2).Length >= 5);
    }
}
