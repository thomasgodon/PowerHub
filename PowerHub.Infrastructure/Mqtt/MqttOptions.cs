namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// Options for the MQTT output. Bound from the <c>MqttOptions</c> configuration section, which
/// may be absent: every member has a default. MQTT is the hub's main output, so it is on by
/// default; all it needs is a <see cref="Host"/>.
/// </summary>
internal sealed class MqttOptions
{
    public const string SectionName = "MqttOptions";

    public const string DefaultTopicPrefix = "powerhub";
    public const string DefaultDiscoveryPrefix = "homeassistant";
    public const int DefaultPort = 1883;
    public const int DefaultTlsPort = 8883;

    /// <summary>Switch for the whole MQTT output. On by default.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The broker. Without it there is nothing to connect to: the hub logs one warning and runs
    /// without MQTT (see <see cref="IsActive"/>).
    /// </summary>
    public string? Host { get; set; }

    /// <summary>Broker port. Not set (or 0): 1883, or 8883 when <see cref="UseTls"/> is on.</summary>
    public int? Port { get; set; }

    public string? Username { get; set; }

    /// <summary>Never logged.</summary>
    public string? Password { get; set; }

    /// <summary>Encrypt the connection. The broker's certificate is always checked.</summary>
    public bool UseTls { get; set; }

    /// <summary>A private CA to trust (PEM or DER file), for a broker with a self-signed certificate.</summary>
    public string? CaCertificatePath { get; set; }

    /// <summary>Last resort: encrypts, but no longer proves who the broker is.</summary>
    public bool AllowUntrustedCertificates { get; set; }

    /// <summary>Must be unique on the broker. Not set: the topic prefix.</summary>
    public string? ClientId { get; set; }

    /// <summary>First part of every topic, and of every device id.</summary>
    public string? TopicPrefix { get; set; } = DefaultTopicPrefix;

    /// <summary>Publish Home Assistant discovery.</summary>
    public bool DiscoveryEnabled { get; set; } = true;

    public string? DiscoveryPrefix { get; set; } = DefaultDiscoveryPrefix;

    /// <summary>A device's state is never published more often than this.</summary>
    public TimeSpan MinPublishInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>A device's state is published at least this often, also when nothing changed.</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Whether the MQTT output really runs: switched on and given a broker. What the rest of the
    /// hub sees as "MQTT is in use".
    /// </summary>
    public bool IsActive => Enabled && !string.IsNullOrWhiteSpace(Host);

    /// <summary>The port to connect to: an explicit port always wins, otherwise 1883 or (with TLS) 8883.</summary>
    public int EffectivePort => Port is > 0 ? Port.Value : UseTls ? DefaultTlsPort : DefaultPort;

    /// <summary>The topic prefix without surrounding slashes or whitespace; the default when empty.</summary>
    public string EffectiveTopicPrefix => Clean(TopicPrefix, DefaultTopicPrefix);

    public string EffectiveDiscoveryPrefix => Clean(DiscoveryPrefix, DefaultDiscoveryPrefix);

    public string EffectiveClientId => string.IsNullOrWhiteSpace(ClientId) ? EffectiveTopicPrefix : ClientId.Trim();

    private static string Clean(string? prefix, string fallback)
    {
        var cleaned = prefix?.Trim().Trim('/');
        return string.IsNullOrEmpty(cleaned) ? fallback : cleaned;
    }
}
