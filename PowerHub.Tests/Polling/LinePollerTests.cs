using PowerHub.Application.Lines;
using PowerHub.Application.Polling;
using PowerHub.Domain;
using PowerHub.Tests.Fakes;
using static PowerHub.Tests.Fakes.FakeMeterDriver;

namespace PowerHub.Tests.Polling;

/// <summary>
/// One round over a line, and what rounds add up to: the order of requests, what each kind of
/// failure does to a meter and to the others, the line's connection, and when the next round
/// starts. Fake line, fake clock; nothing here waits for real time.
/// </summary>
public class LinePollerTests
{
    // --- the round ---

    [Fact]
    public async Task Every_meter_is_read_in_configuration_order_one_request_at_a_time()
    {
        var rig = PollingRig.WithMeters(2);

        await rig.Round();
        await rig.Round();

        // The first round also reads each meter's identification; the second is the plain one.
        Assert.Equal(
            [
                "1:A", "1:serial number", "1:model code", "1:B", "1:C", "1:D",
                "2:A", "2:serial number", "2:model code", "2:B", "2:C", "2:D",
                "1:A", "1:B", "1:C", "1:D", "2:A", "2:B", "2:C", "2:D",
            ],
            rig.Client.Trace);
        Assert.False(rig.Client.Overlapped);
    }

    [Fact]
    public async Task A_reading_holds_the_decoded_values_and_the_moment_it_was_completed()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Unit(1, block => BlockReadResult.Success(
            block == BlockA ? Registers(230, 5) : block == BlockB ? Registers(1234) : Registers(50)));

        await rig.Round();

        var meter = rig.Meter(1);
        var reading = meter.Reading;
        Assert.NotNull(reading);
        Assert.Equal(MeterKey.Parse("meter1"), reading.Key);
        Assert.Equal(230d, reading[MeterQuantity.Voltage]);
        Assert.Equal(5d, reading[MeterQuantity.Current]);
        Assert.Equal(1234d, reading[MeterQuantity.ImportActiveEnergy]);
        Assert.Equal(50d, reading[MeterQuantity.Frequency]);

        // Six answers of 50 ms each on the fake clock: four blocks and the identification.
        Assert.Equal(PollingRig.Start.AddMilliseconds(300), reading.Timestamp);
        Assert.Equal(reading.Timestamp, meter.LastAnswered);
        Assert.True(meter.Available);
        Assert.Null(meter.Problem);
    }

    [Fact]
    public void Before_the_first_round_every_meter_is_on_the_board_as_not_yet_reached()
    {
        var rig = PollingRig.WithMeters(2);

        Assert.Equal(2, rig.Board.Meters.Count);
        Assert.All(rig.Board.Meters, meter =>
        {
            Assert.False(meter.Available);
            Assert.Null(meter.Reading);
            Assert.Null(meter.LastAnswered);
            Assert.Null(meter.Problem);
        });
        Assert.False(rig.Line.Connected);
        Assert.Null(rig.Line.LastRoundDuration);
    }

    // --- a meter that does not answer ---

    [Fact]
    public async Task A_meter_whose_first_block_gets_no_answer_costs_one_timeout_not_four()
    {
        var rig = PollingRig.WithMeters(2);
        await rig.Round();
        rig.Client.ClearRequests();
        rig.Client.Silent(1);

        await rig.Round();

        Assert.Equal(["1:A", "2:A", "2:B", "2:C", "2:D"], rig.Client.Trace);
        Assert.Equal(TimeSpan.FromMilliseconds(1000 + (4 * 50)), rig.Line.LastRoundDuration);
        Assert.Equal("no answer", rig.Meter(1).Problem);
        Assert.NotNull(rig.Meter(2).Reading);
    }

    [Fact]
    public async Task A_meter_that_was_never_there_has_no_reading()
    {
        var rig = PollingRig.WithMeters(2);
        rig.Client.Silent(1);

        await rig.Round();

        Assert.False(rig.Meter(1).Available);
        Assert.Equal("no answer", rig.Meter(1).Problem);
        Assert.Null(rig.Meter(1).Reading);

        Assert.True(rig.Meter(2).Available);
        Assert.NotNull(rig.Meter(2).Reading);
    }

    [Fact]
    public async Task A_meter_that_stops_answering_keeps_its_last_reading_on_the_board()
    {
        var rig = PollingRig.WithMeters(1);
        await rig.Round();
        var last = rig.Meter(1).Reading;

        rig.Client.Silent(1);
        await rig.Round();

        Assert.Same(last, rig.Meter(1).Reading);
        Assert.Equal(last!.Timestamp, rig.Meter(1).LastAnswered);
        Assert.Equal("no answer", rig.Meter(1).Problem);
    }

    [Fact]
    public async Task A_block_without_an_answer_ends_the_turn_and_leaves_the_rest_unknown()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Unit(1, block => block == BlockB ? BlockReadResult.NoAnswer() : BlockReadResult.Success(Registers(7, 7)[..block.ByteCount]));

        await rig.Round();

        Assert.Equal(["1:A", "1:serial number", "1:model code", "1:B"], rig.Client.Trace);

        var meter = rig.Meter(1);
        Assert.True(meter.Available); // it answered block A
        Assert.Equal("no answer on block B", meter.Problem);
        Assert.Equal(7d, meter.Reading![MeterQuantity.Voltage]);
        AssertUnknown(meter.Reading, MeterQuantity.ImportActiveEnergy);
        AssertUnknown(meter.Reading, MeterQuantity.Frequency);
        AssertUnknown(meter.Reading, MeterQuantity.TotalActiveEnergy);
    }

    // --- an exception response ---

    [Fact]
    public async Task A_block_answered_with_an_exception_is_unknown_and_the_other_blocks_are_still_read()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Unit(1, block => block == BlockB
            ? BlockReadResult.DeviceException(2)
            : BlockReadResult.Success(Registers(9, 9)[..block.ByteCount]));

        await rig.Round();

        Assert.Equal(["1:A", "1:B", "1:C", "1:D"], rig.Client.Trace.Where(request => request.Length == 3));

        var meter = rig.Meter(1);
        Assert.True(meter.Available);
        Assert.Equal("exception 2 (illegal data address) on block B", meter.Problem);
        Assert.Equal(9d, meter.Reading![MeterQuantity.Voltage]);
        Assert.Equal(9d, meter.Reading[MeterQuantity.Frequency]);
        Assert.Equal(9d, meter.Reading[MeterQuantity.TotalActiveEnergy]);
        AssertUnknown(meter.Reading, MeterQuantity.ImportActiveEnergy);
    }

    [Fact]
    public async Task An_exception_is_logged_once_until_it_goes_away()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Unit(1, block => block == BlockB ? BlockReadResult.DeviceException(2) : FakeLineClient.Zeros(block));

        await rig.Rounds(5);

        var warning = Assert.Single(rig.Log.Warnings);
        Assert.Contains("meter1", warning);
        Assert.Contains("block B", warning);
        Assert.Contains("exception 2", warning);

        rig.Client.Answering(1);
        await rig.Rounds(3);

        Assert.Single(rig.Log.Warnings);
        Assert.Single(rig.Log.Information, message => message.Contains("block B is read again"));
        Assert.Null(rig.Meter(1).Problem);
        Assert.Equal(0d, rig.Meter(1).Reading![MeterQuantity.ImportActiveEnergy]);

        // And when it comes back, it is said again.
        rig.Client.Unit(1, block => block == BlockB ? BlockReadResult.DeviceException(2) : FakeLineClient.Zeros(block));
        await rig.Round();
        Assert.Equal(2, rig.Log.Warnings.Length);
    }

    // --- a defect ---

    [Fact]
    public async Task A_meter_whose_reading_fails_unexpectedly_does_not_end_the_round()
    {
        var rig = PollingRig.WithMeters(2);
        rig.Driver.Defect = "broken driver";

        await rig.Rounds(3);

        Assert.Equal("error: broken driver", rig.Meter(1).Problem);
        Assert.Equal("error: broken driver", rig.Meter(2).Problem);
        Assert.Contains("2:A", rig.Client.Trace); // the second meter was still asked

        // Once per meter, not once per round.
        Assert.Equal(2, rig.Log.Errors.Length);

        rig.Driver.Defect = null;
        rig.Time.Advance(TimeSpan.FromSeconds(30)); // after three failed rounds a meter is tried less often
        await rig.Round();
        Assert.True(rig.Meter(1).Available);
        Assert.Null(rig.Meter(1).Problem);
    }

    // --- the connection ---

    [Fact]
    public async Task When_the_line_is_down_every_meter_fails_without_waiting_for_a_timeout_each()
    {
        var rig = PollingRig.WithMeters(3);
        rig.Client.Down = "connection refused";

        await rig.Round();

        Assert.Equal(["1:A"], rig.Client.Trace); // one attempt for the whole line
        Assert.All(rig.Board.Meters, meter =>
        {
            Assert.False(meter.Available);
            Assert.Equal("connection refused", meter.Problem);
        });
        Assert.False(rig.Line.Connected);
        Assert.Equal("connection refused", rig.Line.Problem);
        Assert.Equal(TimeSpan.Zero, rig.Line.LastRoundDuration);
    }

    [Fact]
    public async Task The_line_going_down_and_coming_back_is_logged_once_each()
    {
        var rig = PollingRig.WithMeters(2);

        await rig.Rounds(3);
        Assert.Single(rig.Log.Information, message => message.Contains("connected to gateway.example.lan:502"));
        Assert.True(rig.Line.Connected);
        Assert.Null(rig.Line.Problem);

        rig.Client.Down = "connection refused";
        await rig.Rounds(10);

        var warning = Assert.Single(rig.Log.Warnings);
        Assert.Contains("line1", warning);
        Assert.Contains("gateway.example.lan:502", warning);
        Assert.Contains("connection refused", warning);

        rig.Client.Down = null;
        await rig.Rounds(3);

        Assert.Single(rig.Log.Warnings);
        Assert.Equal(2, rig.Log.Information.Count(message => message.Contains("connected to")));
        Assert.True(rig.Line.Connected);
        Assert.Null(rig.Line.Problem);
        Assert.All(rig.Board.Meters, meter => Assert.True(meter.Available));
    }

    [Fact]
    public async Task A_connection_that_breaks_in_the_middle_of_a_round_fails_the_meters_after_it()
    {
        var rig = PollingRig.WithMeters(3);
        await rig.Round();
        rig.Client.ClearRequests();
        rig.Client.Unit(2, _ => BlockReadResult.ConnectionFailed("connection reset"));

        await rig.Round();

        Assert.Equal(["1:A", "1:B", "1:C", "1:D", "2:A"], rig.Client.Trace);
        Assert.True(rig.Meter(1).Available);
        Assert.Equal("connection reset", rig.Meter(2).Problem);
        Assert.Equal("connection reset", rig.Meter(3).Problem);
        Assert.False(rig.Line.Connected);
    }

    [Fact]
    public async Task A_silent_meter_does_not_make_the_line_down()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Silent(1);

        await rig.Rounds(3);

        Assert.True(rig.Line.Connected);
        Assert.Null(rig.Line.Problem);
        Assert.DoesNotContain(rig.Log.Warnings, warning => warning.Contains("no connection"));
    }

    // --- when the next round starts ---

    [Fact]
    public async Task The_next_round_starts_one_poll_interval_after_the_start_of_this_one()
    {
        var rig = PollingRig.WithMeters(1, pollInterval: TimeSpan.FromSeconds(1));

        await rig.RoundAndWait();
        await rig.RoundAndWait();
        await rig.Round();

        Assert.Equal(
            [PollingRig.Start, PollingRig.Start.AddSeconds(1), PollingRig.Start.AddSeconds(2)],
            rig.Client.Requests.Where(request => request.Block == BlockA).Select(request => request.At));
    }

    [Fact]
    public void A_round_that_took_longer_than_the_interval_is_followed_by_the_next_at_once()
    {
        var rig = PollingRig.WithMeters(1, pollInterval: TimeSpan.FromSeconds(1));

        Assert.Equal(TimeSpan.FromMilliseconds(800), rig.Poller.DelayUntilNextRound(TimeSpan.FromMilliseconds(200)));
        Assert.Equal(TimeSpan.Zero, rig.Poller.DelayUntilNextRound(TimeSpan.FromSeconds(1)));
        Assert.Equal(TimeSpan.Zero, rig.Poller.DelayUntilNextRound(TimeSpan.FromSeconds(3)));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    [InlineData(5, 16)]
    [InlineData(6, 30)]
    [InlineData(7, 30)]
    [InlineData(1000, 30)]
    public void The_back_off_doubles_up_to_thirty_seconds(int roundsDown, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), LinePoller.BackOff(roundsDown));
    }

    [Fact]
    public async Task While_the_line_is_down_attempts_are_spaced_by_the_back_off()
    {
        var rig = PollingRig.WithMeters(1, pollInterval: TimeSpan.FromSeconds(1));
        rig.Client.Down = "connection refused";

        await rig.RoundsAndWaits(8);

        var attempts = rig.Client.Requests.Select(request => (request.At - PollingRig.Start).TotalSeconds).ToArray();
        Assert.Equal([0, 1, 3, 7, 15, 31, 61, 91], attempts);
    }

    [Fact]
    public async Task The_back_off_never_makes_rounds_faster_than_the_poll_interval()
    {
        var rig = PollingRig.WithMeters(1, pollInterval: TimeSpan.FromSeconds(10));
        rig.Client.Down = "connection refused";

        await rig.RoundsAndWaits(6);

        var attempts = rig.Client.Requests.Select(request => (request.At - PollingRig.Start).TotalSeconds).ToArray();
        Assert.Equal([0, 10, 20, 30, 40, 56], attempts); // 10 s until the back-off (16 s) is the longer one
    }

    [Fact]
    public async Task After_the_line_is_back_rounds_follow_the_poll_interval_again()
    {
        var rig = PollingRig.WithMeters(1, pollInterval: TimeSpan.FromSeconds(1));
        rig.Client.Down = "connection refused";
        await rig.RoundsAndWaits(6);

        rig.Client.Down = null;
        await rig.Round();

        Assert.Equal(TimeSpan.FromMilliseconds(800), rig.Poller.DelayUntilNextRound(TimeSpan.FromMilliseconds(200)));

        // And the next outage starts its back-off from the beginning.
        rig.Client.Down = "connection refused";
        await rig.Round();
        Assert.Equal(TimeSpan.FromSeconds(1), rig.Poller.DelayUntilNextRound(TimeSpan.Zero));
    }

    // --- rounds that keep taking too long ---

    [Fact]
    public async Task Rounds_that_keep_overrunning_the_interval_are_reported_once()
    {
        var rig = PollingRig.WithMeters(1, pollInterval: TimeSpan.FromSeconds(1));
        rig.Client.AnswerTime = TimeSpan.FromMilliseconds(400); // four blocks: 1.6 s per round

        await rig.RoundsAndWaits(200); // more than five minutes

        var warning = Assert.Single(rig.Log.Warnings);
        Assert.Contains("line1", warning);
        Assert.Contains("1.6 s", warning);
        Assert.Contains("poll interval of 1 s", warning);
        Assert.Contains("baud rate", warning);
    }

    [Fact]
    public async Task A_single_round_that_overruns_is_not_reported()
    {
        var rig = PollingRig.WithMeters(1, pollInterval: TimeSpan.FromSeconds(1));

        await rig.RoundsAndWaits(100);
        rig.Client.AnswerTime = TimeSpan.FromSeconds(2);
        await rig.RoundAndWait();
        rig.Client.AnswerTime = TimeSpan.FromMilliseconds(50);
        await rig.RoundsAndWaits(100);

        Assert.Empty(rig.Log.Warnings);
    }

    [Fact]
    public async Task After_rounds_fit_again_a_new_overrun_is_reported_again()
    {
        var rig = PollingRig.WithMeters(1, pollInterval: TimeSpan.FromSeconds(1));

        rig.Client.AnswerTime = TimeSpan.FromMilliseconds(400);
        await rig.RoundsAndWaits(100);
        Assert.Single(rig.Log.Warnings);

        rig.Client.AnswerTime = TimeSpan.FromMilliseconds(50);
        await rig.RoundsAndWaits(200);
        Assert.Single(rig.Log.Information, message => message.Contains("fit the poll interval"));

        rig.Client.AnswerTime = TimeSpan.FromMilliseconds(400);
        await rig.RoundsAndWaits(100);
        Assert.Equal(2, rig.Log.Warnings.Length);
    }

    [Fact]
    public async Task A_line_that_is_down_is_not_reported_as_slow()
    {
        var rig = PollingRig.WithMeters(1, pollInterval: TimeSpan.FromSeconds(1));
        rig.Client.Down = "connection timed out";
        rig.Client.ConnectTime = TimeSpan.FromSeconds(5);

        await rig.RoundsAndWaits(60);

        Assert.Single(rig.Log.Warnings); // the line being down, and nothing about slow rounds
        Assert.Equal(TimeSpan.FromSeconds(5), rig.Line.LastRoundDuration);
    }

    // --- the observers ---

    [Fact]
    public async Task Observers_hear_about_every_reading_and_about_the_line()
    {
        var rig = PollingRig.WithMeters(2);

        await rig.Round();

        Assert.Equal(["meter1", "meter2"], rig.Observer.MeterChanges.Select(state => state.Meter.Key.Value));
        Assert.All(rig.Observer.MeterChanges, state => Assert.NotNull(state.Reading));
        var line = Assert.Single(rig.Observer.LineChanges);
        Assert.True(line.Connected);
        Assert.Equal(TimeSpan.FromMilliseconds(600), line.LastRoundDuration); // 2 meters × 6 requests × 50 ms
    }

    [Fact]
    public async Task A_meter_whose_state_did_not_change_is_not_announced_again()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Silent(1);

        await rig.Round();
        Assert.Single(rig.Observer.MeterChanges); // the problem appeared

        await rig.Rounds(5);
        Assert.Single(rig.Observer.MeterChanges);
    }

    [Fact]
    public async Task An_observer_that_fails_does_not_stop_the_round_or_the_other_observers()
    {
        var rig = PollingRig.WithMeters(2);
        var second = new RecordingObserver();
        rig.Board.Subscribe(second);
        rig.Observer.Failure = new InvalidOperationException("output broken");

        await rig.Rounds(3);

        Assert.Equal(6, second.MeterChanges.Count);
        Assert.Equal(2 * 3, rig.Client.Requests.Count(request => request.Block == BlockD));
        Assert.NotNull(rig.Meter(2).Reading);
        Assert.Single(rig.BoardLog.Errors); // once, not once per change
    }

    private static void AssertUnknown(MeterReading reading, MeterQuantity quantity)
    {
        Assert.True(reading.TryGet(quantity, out var value), $"{quantity} is not offered");
        Assert.Null(value);
    }
}
