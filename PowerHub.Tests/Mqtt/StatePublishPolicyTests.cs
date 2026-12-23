using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Mqtt;

public class StatePublishPolicyTests
{
    private const string Old = """{"voltage":230.1}""";
    private const string New = """{"voltage":230.2}""";

    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(1);

    private static bool ShouldPublish(string json, string? last, TimeSpan? since, bool online = true)
        => StatePublishPolicy.ShouldPublish(online, json, last, since is { } elapsed ? Now - elapsed : null, Now, MinInterval, Heartbeat);

    [Fact]
    public void The_first_state_of_a_connection_is_published()
    {
        Assert.True(ShouldPublish(New, last: null, since: null));
    }

    [Fact]
    public void A_changed_state_is_published_once_the_minimum_interval_has_passed()
    {
        Assert.False(ShouldPublish(New, Old, MinInterval - Moment));
        Assert.True(ShouldPublish(New, Old, MinInterval));
        Assert.True(ShouldPublish(New, Old, MinInterval + Moment));
    }

    [Fact]
    public void An_unchanged_state_is_published_once_per_heartbeat()
    {
        Assert.False(ShouldPublish(Old, Old, MinInterval));
        Assert.False(ShouldPublish(Old, Old, Heartbeat - Moment));
        Assert.True(ShouldPublish(Old, Old, Heartbeat));
        Assert.True(ShouldPublish(Old, Old, Heartbeat + Moment));
    }

    [Fact]
    public void Nothing_is_published_while_the_device_is_offline()
    {
        Assert.False(ShouldPublish(New, last: null, since: null, online: false));
        Assert.False(ShouldPublish(New, Old, TimeSpan.FromHours(1), online: false));
        Assert.False(ShouldPublish(Old, Old, Heartbeat, online: false));
    }

    [Fact]
    public void A_heartbeat_shorter_than_the_minimum_interval_does_not_beat_it()
    {
        var should = StatePublishPolicy.ShouldPublish(
            online: true, Old, Old, Now.AddSeconds(-2), Now,
            minPublishInterval: TimeSpan.FromSeconds(5), heartbeatInterval: TimeSpan.FromSeconds(1));

        Assert.False(should);
    }

    [Fact]
    public void Texts_are_compared_exactly()
    {
        Assert.True(ShouldPublish("""{"voltage":230}""", """{"voltage":230.0}""", MinInterval));
    }
}
