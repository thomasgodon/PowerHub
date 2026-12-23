using System.Net;

namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// A start-up check as a pure function: a password that crosses the network unencrypted
/// deserves one warning.
/// <para>
/// "The hub's own machine" is <c>localhost</c>, the loopback addresses (<c>127.0.0.0/8</c>,
/// <c>::1</c>) and <c>host.docker.internal</c>. Nothing else counts: from inside a container the
/// hub cannot tell that a Compose service name is the same machine, so a broker reached that
/// way gets one harmless warning line.
/// </para>
/// </summary>
internal static class MqttSecurityCheck
{
    /// <summary>Returns the warning to log once at start, or null when there is nothing to warn about.</summary>
    public static string? GetWarning(MqttOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrEmpty(options.Password) || options.UseTls || IsOwnMachine(options.Host))
        {
            return null;
        }

        return $"The MQTT password is sent unencrypted to '{options.Host?.Trim()}'. " +
               "Anyone on that network path can read it. Set MqttOptions__UseTls=true, " +
               "or run the broker on the hub's own machine (localhost).";
    }

    public static bool IsOwnMachine(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var name = host.Trim().TrimEnd('.');
        if (name.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("host.docker.internal", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // IPAddress.TryParse accepts "[::1]" as well as "::1".
        return IPAddress.TryParse(name, out var address) && IPAddress.IsLoopback(address);
    }
}
