namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// Whether a device is <c>online</c> on its availability topic, as a pure function: it delivered
/// a reading within the last <c>max(10 s, 3 × its line's poll interval)</c>.
/// <para>
/// The MQTT side measures this itself, from the arrival times of readings. It does not depend
/// on being told that a device went away, so a poll loop that hangs makes its devices go
/// offline like any other silence.
/// </para>
/// </summary>
internal static class DeviceAvailability
{
    /// <summary>The floor, for lines that are polled fast.</summary>
    public static readonly TimeSpan ShortestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Three poll intervals tolerate two missed polls.</summary>
    public const int PollIntervals = 3;

    public static TimeSpan Timeout(TimeSpan pollInterval)
    {
        var scaled = TimeSpan.FromTicks(pollInterval.Ticks * PollIntervals);
        return scaled > ShortestTimeout ? scaled : ShortestTimeout;
    }

    /// <param name="lastReadingAt">When the device's newest reading arrived; null when it never delivered one.</param>
    /// <param name="now">The current time.</param>
    /// <param name="pollInterval">The poll interval of the device's line.</param>
    public static bool IsOnline(DateTimeOffset? lastReadingAt, DateTimeOffset now, TimeSpan pollInterval)
        => lastReadingAt is { } at && now - at <= Timeout(pollInterval);
}
