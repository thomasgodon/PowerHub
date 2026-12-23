namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// When a device's state is published, as a pure function: when its JSON text differs from the
/// last one sent, at most once per <c>MinPublishInterval</c>, at least once per
/// <c>HeartbeatInterval</c>, and never while the device is offline (the retained state keeps
/// the last values; the availability topic says that they are stale).
/// </summary>
internal static class StatePublishPolicy
{
    /// <param name="online">Whether the device currently delivers readings.</param>
    /// <param name="json">The state as it would be published now.</param>
    /// <param name="lastPublishedJson">What was last sent on this connection; null when nothing yet.</param>
    /// <param name="lastPublishedAt">When that was; null when nothing yet.</param>
    /// <param name="now">The current time.</param>
    /// <param name="minPublishInterval">Never more often than this.</param>
    /// <param name="heartbeatInterval">At least this often.</param>
    public static bool ShouldPublish(
        bool online,
        string json,
        string? lastPublishedJson,
        DateTimeOffset? lastPublishedAt,
        DateTimeOffset now,
        TimeSpan minPublishInterval,
        TimeSpan heartbeatInterval)
    {
        if (!online)
        {
            return false;
        }

        if (lastPublishedAt is not { } publishedAt || lastPublishedJson is null)
        {
            return true;
        }

        var elapsed = now - publishedAt;

        if (elapsed < minPublishInterval)
        {
            return false;
        }

        return elapsed >= heartbeatInterval || !string.Equals(json, lastPublishedJson, StringComparison.Ordinal);
    }
}
