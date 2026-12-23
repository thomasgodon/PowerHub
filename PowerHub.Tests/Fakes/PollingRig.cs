using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using PowerHub.Application.Board;
using PowerHub.Application.Meters;
using PowerHub.Application.Options;
using PowerHub.Application.Polling;
using PowerHub.Domain;

namespace PowerHub.Tests.Fakes;

/// <summary>
/// One line with fake meters on it, a fake clock, the real board and the real poller: what the
/// polling tests are written against.
/// </summary>
internal sealed class PollingRig
{
    public static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private PollingRig(LineOptions line)
    {
        Time = new FakeTimeProvider(Start);
        Driver = new FakeMeterDriver();
        Layout = HubLayout.From(new PowerHubOptions { Lines = [line] }, new MeterDriverRegistry([Driver]));
        Board = new MeterBoard(Layout, BoardLog);
        Board.Subscribe(Observer);
        Client = new FakeLineClient(Time);
        Poller = new LinePoller(Layout.Lines[0], Client, Board, Time, Log);
    }

    public FakeTimeProvider Time { get; }

    public FakeMeterDriver Driver { get; }

    public HubLayout Layout { get; }

    public MeterBoard Board { get; }

    public FakeLineClient Client { get; }

    public LinePoller Poller { get; }

    public RecordingLogger Log { get; } = new();

    public RecordingLogger<MeterBoard> BoardLog { get; } = new();

    public RecordingObserver Observer { get; } = new();

    /// <summary>
    /// A line named <c>line1</c> with meters <c>meter1</c>, <c>meter2</c> … on unit ids 1, 2 …
    /// </summary>
    /// <param name="count">How many meters.</param>
    /// <param name="pollInterval">Default: one second.</param>
    /// <param name="offlineRetryInterval">Default: thirty seconds.</param>
    /// <param name="slowPollInterval">
    /// Default: the poll interval, so that <b>every block is read every round</b>. That is not
    /// the hub's default; it keeps a test about something else free of the fast and slow rhythm.
    /// </param>
    public static PollingRig WithMeters(
        int count,
        TimeSpan? pollInterval = null,
        TimeSpan? offlineRetryInterval = null,
        TimeSpan? slowPollInterval = null)
    {
        var defaults = new LineOptions();
        var line = new LineOptions
        {
            Name = "line1",
            Host = "gateway.example.lan",
            PollInterval = pollInterval ?? defaults.PollInterval,
            SlowPollInterval = slowPollInterval ?? pollInterval ?? defaults.PollInterval,
            OfflineRetryInterval = offlineRetryInterval ?? defaults.OfflineRetryInterval,
            Devices =
            [
                .. Enumerable.Range(1, count).Select(number => new DeviceOptions
                {
                    Key = $"meter{number}", Type = FakeMeterDriver.TypeName, UnitId = number,
                }),
            ],
        };

        return new PollingRig(line);
    }

    public MeterState Meter(int number)
    {
        Assert.True(Board.TryGetMeter(MeterKey.Parse($"meter{number}"), out var state));
        return state;
    }

    public LineState Line => Board.Lines[0];

    public Task Round() => Poller.RunRoundAsync(CancellationToken.None);

    public async Task Rounds(int count)
    {
        for (var round = 0; round < count; round++)
        {
            await Round();
        }
    }

    /// <summary>
    /// A round, then the wait until the next one is due, as the loop does it.
    /// </summary>
    public async Task RoundAndWait()
    {
        var started = Time.GetTimestamp();
        await Round();
        Time.Advance(Poller.DelayUntilNextRound(Time.GetElapsedTime(started)));
    }

    public async Task RoundsAndWaits(int count)
    {
        for (var round = 0; round < count; round++)
        {
            await RoundAndWait();
        }
    }
}

/// <summary>Waiting for something another thread does, on a fake clock.</summary>
internal static class Eventually
{
    /// <summary>
    /// Moves the fake clock forward in steps until the condition holds. Fails after ten real
    /// seconds: a loop that should have done something by then never will.
    /// </summary>
    public static async Task Holds(Func<bool> condition, FakeTimeProvider? time = null, TimeSpan? step = null)
    {
        var patience = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(patience.Elapsed < TimeSpan.FromSeconds(10), "The condition did not come true in time.");
            time?.Advance(step ?? TimeSpan.FromMilliseconds(100));
            await Task.Delay(5);
        }
    }
}
