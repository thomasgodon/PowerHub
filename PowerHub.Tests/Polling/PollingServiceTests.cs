using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using PowerHub.Application.Board;
using PowerHub.Application.Health;
using PowerHub.Application.Meters;
using PowerHub.Application.Options;
using PowerHub.Application.Polling;
using PowerHub.Tests.Fakes;

namespace PowerHub.Tests.Polling;

/// <summary>
/// The loops as they run in the hub: started and stopped by the hosted service, one per line,
/// side by side. These tests run real threads against a fake clock, so they assert what
/// happens and not the exact moment; the moments are pinned in <see cref="LinePollerTests"/>.
/// </summary>
public class PollingServiceTests
{
    private sealed class Hub : IAsyncDisposable
    {
        public Hub(params LineOptions[] lines)
            : this(null, lines)
        {
        }

        /// <param name="prepare">Called with every line's client before the line is read.</param>
        /// <param name="lines">The installation.</param>
        public Hub(Action<string, FakeLineClient>? prepare, params LineOptions[] lines)
        {
            Heartbeat = new HubHeartbeat(Time);
            var layout = HubLayout.From(
                new PowerHubOptions { Lines = [.. lines] },
                new MeterDriverRegistry([new FakeMeterDriver()]));

            Board = new MeterBoard(layout, new RecordingLogger<MeterBoard>());
            Factory = new FakeLineClientFactory(name =>
            {
                // The clock is moved by the test only: several loops share it.
                var client = new FakeLineClient(Time) { AnswerTime = TimeSpan.Zero, Timeout = TimeSpan.Zero };
                prepare?.Invoke(name, client);
                return Clients[name] = client;
            });
            Service = new PollingService(layout, Board, [Observer], Factory, Time, Heartbeat, Log, new RecordingLogger<LinePoller>());
        }

        public FakeTimeProvider Time { get; } = new(PollingRig.Start);

        public HubHeartbeat Heartbeat { get; }

        public MeterBoard Board { get; }

        public Dictionary<string, FakeLineClient> Clients { get; } = [];

        public FakeLineClientFactory Factory { get; }

        public RecordingObserver Observer { get; } = new();

        public RecordingLogger<PollingService> Log { get; } = new();

        public PollingService Service { get; }

        public async ValueTask DisposeAsync()
        {
            await Service.StopAsync(CancellationToken.None);
            Service.Dispose();
        }
    }

    private static LineOptions Line(string name, params string[] meters) => new()
    {
        Name = name,
        Host = $"{name}.example.lan",
        Devices =
        [
            .. meters.Select((key, index) => new DeviceOptions { Key = key, Type = FakeMeterDriver.TypeName, UnitId = index + 1 }),
        ],
    };

    [Fact]
    public async Task Rounds_repeat_until_the_hub_stops_and_then_the_connection_is_closed()
    {
        await using var hub = new Hub(Line("line1", "meter1"));

        await hub.Service.StartAsync(CancellationToken.None);
        var client = hub.Clients["line1"];
        await Eventually.Holds(() => client.Requests.Count >= 5 * 4, hub.Time);

        await hub.Service.StopAsync(CancellationToken.None);
        var requests = client.Requests.Count;

        Assert.True(client.Disposed);
        Assert.False(client.Overlapped);

        // Stopped is stopped: time going on reads nothing more.
        hub.Time.Advance(TimeSpan.FromMinutes(1));
        await Task.Delay(50);
        Assert.Equal(requests, client.Requests.Count);
    }

    [Fact]
    public async Task The_observers_are_connected_before_the_first_round()
    {
        await using var hub = new Hub(Line("line1", "meter1"));

        await hub.Service.StartAsync(CancellationToken.None);
        await Eventually.Holds(() => hub.Observer.MeterChanges.Count >= 1); // the clock stands still
        await Eventually.Holds(() => hub.Observer.MeterChanges.Count >= 2, hub.Time);

        // The very first reading was announced: its moment is the hub's start.
        Assert.Equal(PollingRig.Start, hub.Observer.MeterChanges[0].Reading!.Timestamp);
    }

    [Fact]
    public async Task Every_line_has_its_own_connection_and_they_are_read_side_by_side()
    {
        await using var hub = new Hub(Line("line1", "meter1"), Line("line2", "meter2"));

        await hub.Service.StartAsync(CancellationToken.None);

        Assert.Equal(["line1", "line2"], hub.Factory.Created);
        await Eventually.Holds(
            () => hub.Clients["line1"].Requests.Count >= 8 && hub.Clients["line2"].Requests.Count >= 8, hub.Time);
        Assert.All(hub.Board.Meters, meter => Assert.True(meter.Available));
    }

    [Fact]
    public async Task A_line_that_hangs_does_not_delay_another_line()
    {
        // Line 1 never gets an answer to its first request, as with a gateway that accepts the
        // connection and then says nothing.
        await using var hub = new Hub(
            (name, client) => client.Hold = name == "line1" ? token => Task.Delay(Timeout.Infinite, token) : null,
            Line("line1", "meter1"),
            Line("line2", "meter2"));

        await hub.Service.StartAsync(CancellationToken.None);
        await Eventually.Holds(() => hub.Clients["line2"].Requests.Count >= 10 * 4, hub.Time);

        Assert.Single(hub.Clients["line1"].Requests); // still waiting
        Assert.True(hub.Board.Meters[1].Available);

        // The hub's health names the line that hangs, and only that one.
        await Eventually.Holds(() => hub.Heartbeat.Check().Text == "unhealthy: stalled: line1", hub.Time, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Stopping_ends_a_request_that_is_waiting_for_its_answer()
    {
        await using var hub = new Hub(
            (_, held) => held.Hold = token => Task.Delay(Timeout.Infinite, token),
            Line("line1", "meter1"));
        await hub.Service.StartAsync(CancellationToken.None);
        var client = hub.Clients["line1"];
        await Eventually.Holds(() => client.Requests.Count > 0);

        var stopwatch = Stopwatch.StartNew();
        await hub.Service.StopAsync(CancellationToken.None);

        Assert.InRange(stopwatch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        Assert.True(client.Disposed);
    }

    [Fact]
    public async Task Without_any_line_the_hub_runs_and_says_so_once()
    {
        await using var hub = new Hub();

        await hub.Service.StartAsync(CancellationToken.None);
        await hub.Service.ExecuteTask!;

        Assert.Contains("nothing to read", Assert.Single(hub.Log.Warnings));
        Assert.Empty(hub.Factory.Created);
    }

    [Fact]
    public async Task A_line_without_enabled_devices_is_not_connected_to()
    {
        var empty = new LineOptions
        {
            Name = "line1",
            Host = "gateway.example.lan",
            Devices = [new DeviceOptions { Key = "meter1", Type = FakeMeterDriver.TypeName, UnitId = 1, Enabled = false }],
        };
        await using var hub = new Hub(empty, Line("line2", "meter2"));

        await hub.Service.StartAsync(CancellationToken.None);
        await Eventually.Holds(() => hub.Clients.ContainsKey("line2") && hub.Clients["line2"].Requests.Count > 0, hub.Time);

        Assert.Equal(["line2"], hub.Factory.Created);
        Assert.Empty(hub.Log.Warnings);
        Assert.Contains(hub.Log.Information, message => message.Contains("line1") && message.Contains("no enabled devices"));
    }

    [Fact]
    public async Task Disabled_lines_and_devices_are_not_read()
    {
        var line = new LineOptions
        {
            Name = "line1",
            Host = "gateway.example.lan",
            Devices =
            [
                new DeviceOptions { Key = "meter1", Type = FakeMeterDriver.TypeName, UnitId = 1 },
                new DeviceOptions { Key = "meter2", Type = FakeMeterDriver.TypeName, UnitId = 2, Enabled = false },
            ],
        };
        var disabled = new LineOptions
        {
            Name = "line2",
            Enabled = false,
            Host = "gateway2.example.lan",
            Devices = [new DeviceOptions { Key = "meter3", Type = FakeMeterDriver.TypeName, UnitId = 1 }],
        };
        await using var hub = new Hub(line, disabled);

        await hub.Service.StartAsync(CancellationToken.None);
        await Eventually.Holds(() => hub.Clients["line1"].Requests.Count >= 8, hub.Time);

        Assert.Equal(["line1"], hub.Factory.Created);
        Assert.All(hub.Clients["line1"].Requests, request => Assert.Equal(1, request.UnitId));
    }
}
