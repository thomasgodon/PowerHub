namespace PowerHub.Infrastructure.Mqtt;

/// <summary>How long to wait before the next attempt to reach the broker: 1, 2, 4, 8, 16, then 30 seconds.</summary>
internal static class MqttBackoff
{
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    /// <param name="failedAttempts">How many attempts in a row have failed, counted from 1.</param>
    public static TimeSpan Delay(int failedAttempts)
    {
        if (failedAttempts <= 1)
        {
            return TimeSpan.FromSeconds(1);
        }

        // 2^5 = 32 is already past the longest wait; the guard keeps a large count from overflowing.
        return failedAttempts > 5 ? Longest : TimeSpan.FromSeconds(1 << (failedAttempts - 1));
    }
}
