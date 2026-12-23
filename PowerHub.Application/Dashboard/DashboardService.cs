using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PowerHub.Application.Dashboard;

/// <summary>
/// The dashboard's clock: lets the feed publish a few times a second, on a thread that is
/// neither a poll loop's nor a browser's.
/// </summary>
internal sealed class DashboardService(DashboardFeed feed, TimeProvider time, ILogger<DashboardService> logger) : BackgroundService
{
    /// <summary>
    /// Snapshots are built at most this often: with many devices answering in quick succession,
    /// the changes within one interval share one snapshot.
    /// </summary>
    public static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failing = false;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    feed.Tick();
                    failing = false;
                }
                catch (Exception e)
                {
                    // Never ends the loop; logged once until it works again.
                    if (!failing)
                    {
                        logger.LogError(e, "The dashboard could not build a snapshot; it keeps trying");
                        failing = true;
                    }
                }

                await Task.Delay(TickInterval, time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The hub stops.
        }
    }
}
