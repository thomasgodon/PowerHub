using PowerHub.Domain;

namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// Every topic and id the hub uses, in one place. They are the hub's public interface: a topic
/// or an id that changes breaks every installation that reads it.
/// <para>
/// <c>P</c> is the topic prefix, <c>K</c> a device's key: <c>P/status</c>,
/// <c>P/K/availability</c>, <c>P/K/state</c>, and for Home Assistant
/// <c>&lt;discovery prefix&gt;/device/P_K/config</c>.
/// </para>
/// </summary>
internal sealed class MqttTopics
{
    public const string Online = "online";
    public const string Offline = "offline";

    private readonly string _prefix;
    private readonly string _discoveryPrefix;

    public MqttTopics(MqttOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _prefix = options.EffectiveTopicPrefix;
        _discoveryPrefix = options.EffectiveDiscoveryPrefix;
    }

    /// <summary>The hub itself: <c>online</c> or <c>offline</c>, and the last will.</summary>
    public string Status => $"{_prefix}/status";

    /// <summary>Home Assistant's own birth and last-will topic.</summary>
    public string HomeAssistantStatus => $"{_discoveryPrefix}/status";

    public string Availability(MeterKey key) => $"{_prefix}/{key}/availability";

    public string State(MeterKey key) => $"{_prefix}/{key}/state";

    /// <summary>
    /// The device's id in Home Assistant and the first part of its entities' unique ids. It holds
    /// no serial number, so that replacing a meter keeps the device and its history.
    /// </summary>
    public string DeviceId(MeterKey key) => $"{DeviceIdPrefix}_{key}";

    public string Discovery(MeterKey key) => $"{_discoveryPrefix}/device/{DeviceId(key)}/config";

    /// <summary>The topic prefix as it may appear in an id: what is not a letter, a digit, <c>_</c> or <c>-</c> becomes <c>_</c>.</summary>
    private string DeviceIdPrefix => string.Concat(_prefix.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_'));
}
