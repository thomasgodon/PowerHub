using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Mqtt;

public class DeviceAvailabilityTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(1);

    [Theory]
    [InlineData(0.1, 10)]
    [InlineData(1, 10)]
    [InlineData(3, 10)]
    [InlineData(3.5, 10.5)]
    [InlineData(5, 15)]
    [InlineData(60, 180)]
    public void A_device_has_three_poll_intervals_and_at_least_ten_seconds(double pollSeconds, double timeoutSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(timeoutSeconds), DeviceAvailability.Timeout(TimeSpan.FromSeconds(pollSeconds)));
    }

    [Fact]
    public void A_device_that_never_delivered_a_reading_is_offline()
    {
        Assert.False(DeviceAvailability.IsOnline(null, Now, Second));
    }

    [Fact]
    public void A_device_is_online_up_to_and_including_the_limit_and_offline_after_it()
    {
        Assert.True(DeviceAvailability.IsOnline(Now, Now, Second));
        Assert.True(DeviceAvailability.IsOnline(Now.AddSeconds(-10) + Moment, Now, Second));
        Assert.True(DeviceAvailability.IsOnline(Now.AddSeconds(-10), Now, Second));
        Assert.False(DeviceAvailability.IsOnline(Now.AddSeconds(-10) - Moment, Now, Second));
    }

    [Fact]
    public void A_line_that_is_polled_once_a_minute_has_three_minutes()
    {
        var interval = TimeSpan.FromMinutes(1);

        Assert.True(DeviceAvailability.IsOnline(Now.AddSeconds(-11), Now, interval)); // offline with the floor alone
        Assert.True(DeviceAvailability.IsOnline(Now.AddMinutes(-3), Now, interval));
        Assert.False(DeviceAvailability.IsOnline(Now.AddMinutes(-3) - Moment, Now, interval));
    }

    [Fact]
    public void A_clock_that_was_set_back_does_not_make_a_device_offline()
    {
        Assert.True(DeviceAvailability.IsOnline(Now.AddMinutes(5), Now, Second));
    }
}
