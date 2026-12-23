using PowerHub.Application.Lines;
using PowerHub.Application.Meters;
using PowerHub.Domain;
using PowerHub.Tests.Fakes;
using static PowerHub.Tests.Fakes.FakeMeterDriver;

namespace PowerHub.Tests.Polling;

/// <summary>
/// With a slow interval configured: fast blocks every round, slow blocks once per slow interval
/// for one meter per round, slow values carried in every reading in between. Without one (the
/// default): every block every round. The fake meter type has one fast block (A) and three slow
/// ones (B, C, D).
/// </summary>
public class FastAndSlowBlockTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan TenSeconds = TimeSpan.FromSeconds(10);

    private static PollingRig Rig(int meters) =>
        PollingRig.WithMeters(meters, pollInterval: Second, slowPollInterval: TenSeconds);

    /// <summary>Runs rounds as the loop does and returns what each one asked for.</summary>
    private static async Task<List<string[]>> Run(PollingRig rig, int rounds)
    {
        var traces = new List<string[]>();
        for (var round = 0; round < rounds; round++)
        {
            rig.Client.ClearRequests();
            await rig.RoundAndWait();
            traces.Add(rig.Client.Trace);
        }

        return traces;
    }

    /// <summary>The unit ids whose slow blocks a round asked for.</summary>
    private static string[] SlowReaders(string[] round) =>
        [.. round.Where(request => request.EndsWith(":B", StringComparison.Ordinal)).Select(request => request[..^2])];

    [Fact]
    public async Task The_fast_block_is_read_every_round_and_the_slow_blocks_once_per_slow_interval()
    {
        var rig = Rig(1);

        var rounds = await Run(rig, 31);

        Assert.All(rounds, round => Assert.Contains("1:A", round));
        Assert.Equal(
            [0, 10, 20, 30],
            Enumerable.Range(0, rounds.Count).Where(index => rounds[index].Contains("1:B")));

        Assert.Equal(["1:A", "1:serial number", "1:model code", "1:B", "1:C", "1:D"], rounds[0]);
        Assert.Equal(["1:A"], rounds[1]);
        Assert.Equal(["1:A", "1:B", "1:C", "1:D"], rounds[10]);
    }

    [Fact]
    public async Task A_round_of_fast_blocks_is_short()
    {
        var rig = Rig(4);
        await rig.RoundAndWait();
        await rig.RoundAndWait();

        Assert.Equal(TimeSpan.FromMilliseconds(4 * 50), rig.Line.LastRoundDuration);
    }

    [Fact]
    public async Task Between_two_slow_reads_every_reading_carries_the_slow_values()
    {
        var rig = Rig(1);
        ushort energy = 1000;
        ushort voltage = 230;
        rig.Client.Unit(1, block => BlockReadResult.Success(
            block == BlockA ? Registers(voltage, 5) : block == BlockB ? Registers(energy) : Registers(50)));

        await rig.RoundAndWait();

        for (var round = 1; round < 10; round++)
        {
            energy++; // the meter counts on, unseen until the next slow read
            voltage++;
            await rig.RoundAndWait();

            var reading = rig.Meter(1).Reading!;
            Assert.Equal((double)voltage, reading[MeterQuantity.Voltage]);
            Assert.Equal(1000d, reading[MeterQuantity.ImportActiveEnergy]);
            Assert.Equal(50d, reading[MeterQuantity.Frequency]);
            Assert.Equal(50d, reading[MeterQuantity.TotalActiveEnergy]);
        }

        await rig.RoundAndWait(); // the tenth: the slow blocks again

        Assert.Equal(1009d, rig.Meter(1).Reading![MeterQuantity.ImportActiveEnergy]);
    }

    [Fact]
    public async Task The_first_round_after_being_unavailable_reads_everything()
    {
        var rig = PollingRig.WithMeters(
            1, pollInterval: Second, slowPollInterval: TimeSpan.FromMinutes(10), offlineRetryInterval: TimeSpan.FromSeconds(5));
        await rig.RoundAndWait();
        await rig.RoundAndWait();

        rig.Client.Silent(1);
        await rig.RoundsAndWaits(3);
        Assert.False(rig.Meter(1).Available);

        rig.Client.Answering(1);
        rig.Time.Advance(TimeSpan.FromSeconds(5));
        rig.Client.ClearRequests();
        await rig.RoundAndWait();

        Assert.Equal(["1:A", "1:serial number", "1:model code", "1:B", "1:C", "1:D"], rig.Client.Trace);
        Assert.All(rig.Meter(1).Reading!.Quantities, quantity => Assert.NotNull(rig.Meter(1).Reading![quantity]));

        // And then it is back in the rhythm.
        rig.Client.ClearRequests();
        await rig.RoundAndWait();
        Assert.Equal(["1:A"], rig.Client.Trace);
    }

    [Fact]
    public async Task A_meter_that_is_not_there_costs_one_timeout_also_when_everything_is_due()
    {
        var rig = Rig(1);
        rig.Client.Silent(1);

        await rig.RoundAndWait();

        Assert.Equal(["1:A"], rig.Client.Trace);
    }

    [Fact]
    public async Task A_round_that_is_missed_does_not_lose_the_slow_values()
    {
        var rig = Rig(1);
        rig.Client.Unit(1, block => BlockReadResult.Success(Registers(7, 7)[..block.ByteCount]));
        await rig.RoundsAndWaits(2);

        rig.Client.Silent(1);
        await rig.RoundsAndWaits(2);
        rig.Client.Unit(1, block => BlockReadResult.Success(Registers(8, 8)[..block.ByteCount]));
        rig.Client.ClearRequests();
        await rig.RoundAndWait();

        Assert.Equal(["1:A"], rig.Client.Trace); // no full read: it was not unavailable
        var reading = rig.Meter(1).Reading!;
        Assert.Equal(8d, reading[MeterQuantity.Voltage]);
        Assert.Equal(7d, reading[MeterQuantity.ImportActiveEnergy]);
    }

    [Fact]
    public async Task While_a_meter_is_unavailable_its_old_values_are_not_carried_into_the_reading_after_it()
    {
        var rig = PollingRig.WithMeters(
            1, pollInterval: Second, slowPollInterval: TenSeconds, offlineRetryInterval: TimeSpan.FromSeconds(5));
        rig.Client.Unit(1, block => BlockReadResult.Success(Registers(7, 7)[..block.ByteCount]));
        await rig.RoundsAndWaits(2);
        rig.Client.Silent(1);
        await rig.RoundsAndWaits(3);

        // It comes back, but only its fast block answers.
        rig.Client.Unit(1, block => block == BlockB
            ? BlockReadResult.NoAnswer()
            : BlockReadResult.Success(Registers(8, 8)[..block.ByteCount]));
        rig.Time.Advance(TimeSpan.FromSeconds(5));
        await rig.RoundAndWait();

        var reading = rig.Meter(1).Reading!;
        Assert.Equal(8d, reading[MeterQuantity.Voltage]);
        Assert.Null(reading[MeterQuantity.ImportActiveEnergy]); // not the 7 from before the gap
        Assert.Null(reading[MeterQuantity.TotalActiveEnergy]);
    }

    // --- a slow block that fails ---

    [Fact]
    public async Task A_slow_block_that_fails_is_unknown_until_it_is_read_again()
    {
        var rig = Rig(1);
        var refuse = false;
        rig.Client.Unit(1, block => refuse && block == BlockB ? BlockReadResult.DeviceException(4)
            : block.Table == RegisterTable.Holding ? FakeLineClient.Zeros(block) // the identification
            : BlockReadResult.Success(Registers(7, 7)[..block.ByteCount]));
        await rig.RoundsAndWaits(10);
        Assert.Equal(7d, rig.Meter(1).Reading![MeterQuantity.ImportActiveEnergy]);

        refuse = true;
        rig.Observer.Clear();
        await rig.RoundsAndWaits(10); // the slow read of round 10 fails; nine fast rounds follow

        Assert.All(rig.Observer.MeterChanges, state =>
        {
            Assert.Null(state.Reading![MeterQuantity.ImportActiveEnergy]);
            Assert.Equal(7d, state.Reading[MeterQuantity.Frequency]); // the other slow blocks were read
            Assert.Equal("exception 4 (device failure) on block B", state.Problem); // in every round, not only the slow one
            Assert.True(state.Available);
        });
        Assert.Equal(10, rig.Observer.MeterChanges.Count);
        Assert.Single(rig.Log.Warnings);

        refuse = false;
        await rig.RoundAndWait(); // round 20

        Assert.Equal(7d, rig.Meter(1).Reading![MeterQuantity.ImportActiveEnergy]);
        Assert.Null(rig.Meter(1).Problem);
    }

    [Fact]
    public async Task A_slow_block_that_fails_is_tried_again_at_the_slow_interval_not_every_round()
    {
        var rig = Rig(1);
        rig.Client.Unit(1, block => block == BlockB ? BlockReadResult.NoAnswer() : FakeLineClient.Zeros(block));

        var rounds = await Run(rig, 25);

        Assert.Equal([0, 10, 20], Enumerable.Range(0, rounds.Count).Where(index => rounds[index].Contains("1:B")));
        Assert.Equal("no answer on block B", rig.Meter(1).Problem);
        Assert.True(rig.Meter(1).Available);
    }

    // --- several meters ---

    [Fact]
    public async Task With_five_meters_no_round_reads_the_slow_blocks_of_more_than_one()
    {
        var rig = Rig(5);

        var rounds = await Run(rig, 61);

        // The first round reads everything of every meter: they are all new.
        Assert.Equal(["1", "2", "3", "4", "5"], SlowReaders(rounds[0]));
        Assert.All(rounds.Skip(1), round => Assert.InRange(SlowReaders(round).Length, 0, 1));

        // After that every meter's slow blocks are read every ten rounds, one meter after another.
        for (var meter = 1; meter <= 5; meter++)
        {
            var unit = meter.ToString();
            var read = Enumerable.Range(1, rounds.Count - 1).Where(index => SlowReaders(rounds[index]).Contains(unit)).ToArray();

            Assert.True(read.Length >= 5, $"meter {meter} was read {read.Length} times");
            Assert.All(read.Zip(read.Skip(1), (earlier, later) => later - earlier), gap => Assert.Equal(10, gap));
        }

        var order = rounds.Skip(1).SelectMany(SlowReaders).Take(10);
        Assert.Equal(["1", "2", "3", "4", "5", "1", "2", "3", "4", "5"], order);
    }

    [Fact]
    public async Task With_more_meters_than_rounds_in_a_slow_interval_every_meter_still_gets_its_turn()
    {
        var rig = Rig(20);

        var rounds = await Run(rig, 70);

        var readers = rounds.Skip(1).Select(SlowReaders).ToArray();
        Assert.All(readers, round => Assert.InRange(round.Length, 0, 1));

        // Once the first slow interval has passed, one meter per round, in turn: every meter
        // every twenty rounds, which is as often as one per round allows.
        var first = Array.FindIndex(readers, round => round.Length == 1);
        var sequence = readers.Skip(first).Take(40).ToArray();
        Assert.All(sequence, round => Assert.Single(round));

        var expected = Enumerable.Range(1, 20).Select(meter => meter.ToString()).ToArray();
        Assert.Equal([.. expected, .. expected], sequence.Select(round => round[0]));
    }

    [Fact]
    public async Task A_meter_that_reads_everything_is_the_rounds_one_slow_reader()
    {
        var rig = PollingRig.WithMeters(
            2, pollInterval: Second, slowPollInterval: TenSeconds, offlineRetryInterval: TimeSpan.FromSeconds(9));
        await rig.RoundAndWait();          // round 0: both read everything
        rig.Client.Silent(2);
        await rig.RoundsAndWaits(3);       // meter 2 becomes unavailable

        // Meter 2 answers again in the very round in which meter 1's slow blocks would be due.
        rig.Client.Answering(2);
        var rounds = await Run(rig, 12);

        var both = rounds.Where(round => SlowReaders(round).Length > 1);
        Assert.Empty(both);
        Assert.Contains(rounds, round => SlowReaders(round).SequenceEqual(["1"]));
        Assert.Contains(rounds, round => SlowReaders(round).SequenceEqual(["2"]));
    }

    // --- the rhythm ---

    [Fact]
    public async Task Rounds_that_start_a_moment_early_do_not_stretch_the_slow_interval()
    {
        var rig = Rig(1);
        var slowRounds = new List<int>();

        for (var round = 0; round < 31; round++)
        {
            rig.Client.ClearRequests();
            var started = rig.Time.GetTimestamp();
            await rig.Round();

            // A timer that fires a millisecond early every time.
            rig.Time.Advance(Second - TimeSpan.FromMilliseconds(1) - rig.Time.GetElapsedTime(started));

            if (rig.Client.Trace.Contains("1:B"))
            {
                slowRounds.Add(round);
            }
        }

        Assert.Equal([0, 10, 20, 30], slowRounds);
    }

    [Fact]
    public async Task Without_a_slow_interval_every_block_is_read_every_round()
    {
        // The hub's default: every value is as fresh as the poll interval.
        var rig = PollingRig.WithMeters(2, pollInterval: Second);
        await rig.RoundAndWait();

        var rounds = await Run(rig, 5);

        Assert.All(rounds, round => Assert.Equal(["1:A", "1:B", "1:C", "1:D", "2:A", "2:B", "2:C", "2:D"], round));
    }

    [Theory]
    [InlineData(1)]     // the same as the poll interval
    [InlineData(0.5)]   // shorter: the same thing
    public async Task A_slow_interval_no_longer_than_the_poll_interval_reads_every_block_every_round(double seconds)
    {
        var rig = PollingRig.WithMeters(3, pollInterval: Second, slowPollInterval: TimeSpan.FromSeconds(seconds));
        await rig.RoundAndWait();

        var rounds = await Run(rig, 5);

        Assert.All(rounds, round => Assert.Equal(
            ["1:A", "1:B", "1:C", "1:D", "2:A", "2:B", "2:C", "2:D", "3:A", "3:B", "3:C", "3:D"], round));
    }
}
