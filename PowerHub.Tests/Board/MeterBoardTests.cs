using PowerHub.Application.Board;
using PowerHub.Application.Meters;
using PowerHub.Application.Options;
using PowerHub.Domain;
using PowerHub.Tests.Fakes;

namespace PowerHub.Tests.Board;

public class MeterBoardTests
{
    private static readonly MeterKey Meter1 = MeterKey.Parse("meter1");

    private static PowerHubOptions Installation() => new()
    {
        Lines =
        [
            new LineOptions
            {
                Name = "line1",
                Host = " gateway.example.lan ",
                PollInterval = TimeSpan.FromSeconds(2),
                Devices =
                [
                    new DeviceOptions { Key = "meter1", Name = "Meter 1", Type = "fake", UnitId = 1 },
                    new DeviceOptions { Key = "meter2", Type = "FAKE", UnitId = 2 },
                    new DeviceOptions { Key = "meter3", Type = "FAKE", UnitId = 3, Enabled = false },
                ],
            },
            new LineOptions
            {
                Name = "line2",
                Enabled = false,
                Devices = [new DeviceOptions { Key = "meter4", Type = "FAKE", UnitId = 1 }],
            },
            new LineOptions
            {
                Name = "line3",
                Host = "gateway3.example.lan",
                Port = 1502,
                Devices = [new DeviceOptions { Key = "meter5", Type = "FAKE", UnitId = 1 }],
            },
        ],
    };

    private static (MeterBoard Board, RecordingLogger<MeterBoard> Log) Board()
    {
        var log = new RecordingLogger<MeterBoard>();
        var layout = HubLayout.From(Installation(), new MeterDriverRegistry([new FakeMeterDriver()]));
        return (new MeterBoard(layout, log), log);
    }

    [Fact]
    public void The_board_holds_every_enabled_meter_of_every_enabled_line_from_the_start()
    {
        var (board, _) = Board();

        Assert.Equal(["meter1", "meter2", "meter5"], board.Meters.Select(meter => meter.Meter.Key.Value));
        Assert.Equal(["line1", "line3"], board.Lines.Select(line => line.Line.Name));
    }

    [Fact]
    public void A_meter_carries_what_configuration_and_its_driver_say_about_it()
    {
        var (board, _) = Board();

        var meter = board.Meters[0].Meter;

        Assert.Equal("Meter 1", meter.Name);
        Assert.Equal("FAKE", meter.Type); // as the driver spells it, not as the user typed it
        Assert.Equal(1, meter.UnitId);
        Assert.Equal("line1", meter.Line);
        Assert.Equal("Fake Meters", meter.Manufacturer);
        Assert.Equal("FM-1", meter.Model);
        Assert.Equal(new FakeMeterDriver().Quantities, meter.Quantities);

        Assert.Equal("meter2", board.Meters[1].Meter.Name); // no name given: the key
    }

    [Fact]
    public void A_line_carries_its_endpoint_interval_and_meters()
    {
        var (board, _) = Board();

        var line = board.Lines[0].Line;

        Assert.Equal("gateway.example.lan", line.Host);
        Assert.Equal("gateway.example.lan:502", line.Endpoint);
        Assert.Equal(TimeSpan.FromSeconds(2), line.PollInterval);
        Assert.Equal([MeterKey.Parse("meter1"), MeterKey.Parse("meter2")], line.Meters);
        Assert.Equal("gateway3.example.lan:1502", board.Lines[1].Line.Endpoint);
    }

    [Fact]
    public void A_meter_starts_as_not_yet_reached()
    {
        var (board, _) = Board();

        Assert.True(board.TryGetMeter(Meter1, out var state));
        Assert.False(state.Available);
        Assert.Null(state.Reading);
        Assert.Null(state.LastAnswered);
        Assert.Null(state.Problem);
        Assert.True(state.Identity.IsUnknown);
    }

    [Fact]
    public void A_meter_that_is_not_on_the_board_is_not_found()
    {
        var (board, _) = Board();

        Assert.False(board.TryGetMeter(MeterKey.Parse("meter3"), out _)); // disabled
        Assert.False(board.TryGetMeter(MeterKey.Parse("meter4"), out _)); // on a disabled line
        Assert.False(board.TryGetMeter(MeterKey.Parse("nothing"), out _));
    }

    [Fact]
    public void A_change_is_stored_and_announced()
    {
        var (board, _) = Board();
        var observer = new RecordingObserver();
        board.Subscribe(observer);

        var updated = board.Update(Meter1, state => state with { Available = true, Problem = "something" });

        Assert.True(updated.Available);
        Assert.True(board.TryGetMeter(Meter1, out var stored));
        Assert.Same(updated, stored);
        Assert.Same(updated, Assert.Single(observer.MeterChanges));
        Assert.Empty(observer.LineChanges);
    }

    [Fact]
    public void A_change_that_changes_nothing_is_not_announced()
    {
        var (board, _) = Board();
        var observer = new RecordingObserver();
        board.Subscribe(observer);

        board.Update(Meter1, state => state with { Available = false, Problem = null });
        board.UpdateLine("line1", state => state with { Connected = false });

        Assert.Empty(observer.MeterChanges);
        Assert.Empty(observer.LineChanges);
    }

    [Fact]
    public void A_line_change_is_stored_and_announced()
    {
        var (board, _) = Board();
        var observer = new RecordingObserver();
        board.Subscribe(observer);

        board.UpdateLine("line1", state => state with { Connected = true, LastRoundDuration = TimeSpan.FromSeconds(1) });

        Assert.True(board.Lines[0].Connected);
        Assert.Same(board.Lines[0], Assert.Single(observer.LineChanges));
        Assert.False(board.Lines[1].Connected);
    }

    [Fact]
    public void A_state_that_was_read_does_not_change_afterwards()
    {
        var (board, _) = Board();
        var before = board.Meters;

        board.Update(Meter1, state => state with { Available = true });

        Assert.False(before[0].Available);
        Assert.True(board.Meters[0].Available);
    }

    [Fact]
    public void An_observer_that_was_added_twice_is_told_once()
    {
        var (board, _) = Board();
        var observer = new RecordingObserver();
        board.Subscribe(observer);
        board.Subscribe(observer);

        board.Update(Meter1, state => state with { Available = true });

        Assert.Single(observer.MeterChanges);
    }

    [Fact]
    public void An_observer_that_fails_does_not_keep_the_others_from_hearing_and_is_logged_once()
    {
        var (board, log) = Board();
        var failing = new RecordingObserver { Failure = new InvalidOperationException("broken") };
        var healthy = new RecordingObserver();
        board.Subscribe(failing);
        board.Subscribe(healthy);

        board.Update(Meter1, state => state with { Problem = "one" });
        board.Update(Meter1, state => state with { Problem = "two" });
        board.UpdateLine("line1", state => state with { Connected = true });

        Assert.Equal(2, healthy.MeterChanges.Count);
        Assert.Single(healthy.LineChanges);
        Assert.Equal(2, failing.MeterChanges.Count); // it keeps being called
        Assert.Contains("RecordingObserver", Assert.Single(log.Errors));

        // Once it works again and fails later, that is said again.
        failing.Failure = null;
        board.Update(Meter1, state => state with { Problem = "three" });
        failing.Failure = new InvalidOperationException("broken again");
        board.Update(Meter1, state => state with { Problem = "four" });

        Assert.Equal(2, log.Errors.Length);
    }

    [Fact]
    public void An_observer_may_read_the_board_while_it_is_told_about_a_change()
    {
        var (board, _) = Board();
        var seen = new List<bool>();
        board.Subscribe(new ReadingObserver(board, seen));

        board.Update(Meter1, state => state with { Available = true });

        Assert.Equal([true], seen); // and it sees the new state
    }

    private sealed class ReadingObserver(IMeterBoard board, List<bool> seen) : IMeterBoardObserver
    {
        public void MeterChanged(MeterState state) => seen.Add(board.Meters[0].Available);

        public void LineChanged(LineState state)
        {
        }
    }
}
