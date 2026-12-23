namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// The small slice of an MQTT client the hub needs. <see cref="MqttNetConnection"/> is the only
/// implementation that touches the MQTTnet library; everything else is written and tested
/// against this interface.
/// </summary>
internal interface IMqttConnection : IAsyncDisposable
{
    bool IsConnected { get; }

    /// <summary>
    /// Called for every message on a subscribed topic. May be called from another thread than the
    /// one that publishes; the implementation never lets an exception from the handler escape.
    /// </summary>
    Func<MqttInboundMessage, Task>? MessageReceived { get; set; }

    /// <summary>Called when an established connection is lost (not after <see cref="DisconnectAsync"/>).</summary>
    Action? ConnectionLost { get; set; }

    /// <summary>Connects with a clean session and the given last will. Throws when the broker cannot be reached.</summary>
    Task ConnectAsync(MqttConnectSettings settings, CancellationToken cancellationToken);

    Task PublishAsync(string topic, string payload, MqttQos qos, bool retain, CancellationToken cancellationToken);

    Task SubscribeAsync(string topicFilter, MqttQos qos, CancellationToken cancellationToken);

    /// <summary>A clean disconnect. The broker then does not publish the last will.</summary>
    Task DisconnectAsync(CancellationToken cancellationToken);
}

internal enum MqttQos
{
    AtMostOnce = 0,
    AtLeastOnce = 1,
}

/// <summary>A message received on a subscribed topic.</summary>
internal sealed record MqttInboundMessage(string Topic, string Payload);

/// <summary>Everything a connect needs. <see cref="ToString"/> never shows the password.</summary>
internal sealed record MqttConnectSettings
{
    public required string Host { get; init; }

    public required int Port { get; init; }

    public required string ClientId { get; init; }

    public string? Username { get; init; }

    public string? Password { get; init; }

    public bool UseTls { get; init; }

    public string? CaCertificatePath { get; init; }

    public bool AllowUntrustedCertificates { get; init; }

    public required string WillTopic { get; init; }

    public required string WillPayload { get; init; }

    public MqttQos WillQos { get; init; } = MqttQos.AtLeastOnce;

    public bool WillRetain { get; init; } = true;

    public static MqttConnectSettings From(MqttOptions options, MqttTopics topics) => new()
    {
        Host = options.Host!.Trim(),
        Port = options.EffectivePort,
        ClientId = options.EffectiveClientId,
        Username = string.IsNullOrEmpty(options.Username) ? null : options.Username,
        Password = string.IsNullOrEmpty(options.Password) ? null : options.Password,
        UseTls = options.UseTls,
        CaCertificatePath = string.IsNullOrWhiteSpace(options.CaCertificatePath) ? null : options.CaCertificatePath,
        AllowUntrustedCertificates = options.AllowUntrustedCertificates,
        WillTopic = topics.Status,
        WillPayload = MqttTopics.Offline,
    };

    /// <summary>The broker as it is named in the log. Written by hand so that the password can never be part of it.</summary>
    public override string ToString()
        => $"{(UseTls ? "mqtts" : "mqtt")}://{Host}:{Port} (client id {ClientId}{(Username is null ? string.Empty : $", user {Username}")})";
}
