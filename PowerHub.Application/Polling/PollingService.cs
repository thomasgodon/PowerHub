using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PowerHub.Application.Board;
using PowerHub.Application.Health;
using PowerHub.Application.Lines;

namespace PowerHub.Application.Polling;

/// <summary>
/// Runs one <see cref="LinePoller"/> per enabled line for as long as the hub runs, and connects
/// the outputs (the board's observers) to the board before the first round.
/// </summary>
internal sealed class PollingService(
    HubLayout layout,
    MeterBoard board,
    IEnumerable<IMeterBoardObserver> observers,
    ILineClientFactory lineClients,
    TimeProvider time,
    HubHeartbeat heartbeat,
    ILogger<PollingService> logger,
    ILogger<LinePoller> pollerLogger) : BackgroundService
{
    private readonly List<LinePoller> _pollers = [];

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Before any round: an observer must not miss the first reading.
        foreach (var observer in observers)
        {
            board.Subscribe(observer);
        }

        foreach (var line in layout.Lines)
        {
            if (line.Meters.Count == 0)
            {
                logger.LogInformation("Line {Line} has no enabled devices and is not connected to", line.Info.Name);
                continue;
            }

            logger.LogInformation(
                "Line {Line}: reading {Count} device(s) at {Endpoint} every {Interval} s",
                line.Info.Name, line.Meters.Count, line.Info.Endpoint, line.Info.PollInterval.TotalSeconds);
            heartbeat.Watch(line.Info.Name, line.Info.PollInterval);
            _pollers.Add(new LinePoller(line, lineClients.Create(line.Options), board, time, heartbeat, pollerLogger));
        }

        if (_pollers.Count == 0)
        {
            logger.LogWarning(
                "No line with an enabled device is configured: the hub has nothing to read. " +
                "Add lines and devices to the PowerHubOptions section of the configuration");
        }

        return base.StartAsync(cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Each line on its own: one line's trouble never delays another.
        return Task.WhenAll(_pollers.Select(poller => Task.Run(() => poller.RunAsync(stoppingToken), CancellationToken.None)));
    }
}
