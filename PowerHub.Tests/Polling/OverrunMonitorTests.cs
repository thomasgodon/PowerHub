using PowerHub.Application.Polling;

namespace PowerHub.Tests.Polling;

public class OverrunMonitorTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Fits = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Overruns = TimeSpan.FromMilliseconds(1500);

    /// <summary>Feeds rounds one second apart and returns every verdict that is not "nothing".</summary>
    private static List<(int Second, OverrunVerdict Verdict)> Feed(
        OverrunMonitor monitor, int from, int to, Func<int, TimeSpan> duration)
    {
        var verdicts = new List<(int, OverrunVerdict)>();
        for (var second = from; second < to; second++)
        {
            var verdict = monitor.Record(Start.AddSeconds(second), duration(second));
            if (verdict != OverrunVerdict.None)
            {
                verdicts.Add((second, verdict));
            }
        }

        return verdicts;
    }

    [Fact]
    public void Rounds_that_fit_are_never_reported()
    {
        var monitor = new OverrunMonitor(Interval);

        Assert.Empty(Feed(monitor, 0, 600, _ => Fits));
    }

    [Fact]
    public void A_round_exactly_as_long_as_the_interval_fits()
    {
        var monitor = new OverrunMonitor(Interval);

        Assert.Empty(Feed(monitor, 0, 600, _ => Interval));
    }

    [Fact]
    public void Nothing_is_said_before_a_whole_minute_was_seen()
    {
        var monitor = new OverrunMonitor(Interval);

        Assert.Empty(Feed(monitor, 0, 60, _ => Overruns));
        Assert.Equal(OverrunVerdict.KeepsOverrunning, monitor.Record(Start.AddSeconds(60), Overruns));
    }

    [Fact]
    public void Most_rounds_overrunning_is_reported_once()
    {
        var monitor = new OverrunMonitor(Interval);

        var verdicts = Feed(monitor, 0, 600, second => second % 3 == 0 ? Fits : Overruns);

        Assert.Equal([(60, OverrunVerdict.KeepsOverrunning)], verdicts);
    }

    [Fact]
    public void Fewer_than_half_the_rounds_overrunning_is_not_reported()
    {
        var monitor = new OverrunMonitor(Interval);

        Assert.Empty(Feed(monitor, 0, 600, second => second % 3 == 0 ? Overruns : Fits));
    }

    [Fact]
    public void After_a_minute_of_rounds_that_fit_the_warning_is_armed_again()
    {
        var monitor = new OverrunMonitor(Interval);

        var verdicts = Feed(monitor, 0, 100, _ => Overruns);
        verdicts.AddRange(Feed(monitor, 100, 300, _ => Fits));
        verdicts.AddRange(Feed(monitor, 300, 500, _ => Overruns));

        Assert.Equal(
            [OverrunVerdict.KeepsOverrunning, OverrunVerdict.FitsAgain, OverrunVerdict.KeepsOverrunning],
            verdicts.Select(verdict => verdict.Verdict));
    }

    [Fact]
    public void The_typical_duration_is_the_median_of_the_window()
    {
        var monitor = new OverrunMonitor(Interval);
        Feed(monitor, 0, 30, second => second == 7 ? TimeSpan.FromSeconds(20) : Overruns);

        Assert.Equal(Overruns, monitor.TypicalDuration);
    }

    [Fact]
    public void A_long_interval_is_judged_over_ten_of_its_rounds()
    {
        var monitor = new OverrunMonitor(TimeSpan.FromSeconds(30));
        var verdicts = new List<OverrunVerdict>();

        for (var round = 0; round <= 10; round++)
        {
            verdicts.Add(monitor.Record(Start.AddSeconds(round * 40), TimeSpan.FromSeconds(40)));
        }

        // Ten rounds of 40 s are 400 s: more than the five minutes the window is long.
        Assert.Equal(OverrunVerdict.KeepsOverrunning, Assert.Single(verdicts, verdict => verdict != OverrunVerdict.None));
    }
}
