using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Mqtt;

public class MqttBackoffTests
{
    [Fact]
    public void The_wait_doubles_from_one_second_to_thirty()
    {
        var seconds = Enumerable.Range(1, 9).Select(attempt => MqttBackoff.Delay(attempt).TotalSeconds);

        Assert.Equal([1, 2, 4, 8, 16, 30, 30, 30, 30], seconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void No_failure_yet_is_the_shortest_wait(int attempts)
    {
        Assert.Equal(TimeSpan.FromSeconds(1), MqttBackoff.Delay(attempts));
    }

    [Theory]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(100_000)]
    [InlineData(int.MaxValue)]
    public void A_broker_that_stays_away_is_tried_every_thirty_seconds_for_ever(int attempts)
    {
        Assert.Equal(TimeSpan.FromSeconds(30), MqttBackoff.Delay(attempts));
    }
}
