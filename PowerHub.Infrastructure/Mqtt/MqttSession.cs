using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PowerHub.Domain;

namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// What the hub does on one broker connection, from connect to disconnect. A new session is
/// created after every (re)connect, so everything "already sent" starts from scratch: status,
/// availability, state.
/// <para>
/// The session has no loop, no timer and no thread of its own: <see cref="MqttPublisherService"/>
/// calls it, one call at a time. That keeps its behaviour testable with a fake connection and a
/// fake clock.
/// </para>
/// </summary>
internal sealed class MqttSession
{
    private readonly IMqttConnection _connection;
    private readonly MqttOutput _output;
    private readonly MqttOptions _options;
    private readonly MqttTopics _topics;
    private readonly TimeProvider _time;
    private readonly ILogger<MqttSession> _logger;
    private readonly List<DeviceSession> _devices;

    public MqttSession(
        IMqttConnection connection,
        MqttOutput output,
        IOptions<MqttOptions> options,
        TimeProvider time,
        ILogger<MqttSession> logger)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);

        _connection = connection;
        _output = output;
        _options = options.Value;
        _topics = new MqttTopics(_options);
        _time = time;
        _logger = logger;
        _devices = [.. output.Devices.Select(device => new DeviceSession(device, _topics))];
    }

    /// <summary>Right after a connect: the hub is online.</summary>
    public Task StartAsync(CancellationToken cancellationToken)
        => PublishStatusAsync(MqttTopics.Online, cancellationToken);

    /// <summary>
    /// Called on every wake-up of the background loop (a new note, or a few times a second).
    /// Publishes what is due, device by device in configuration order: its availability when
    /// that changed, then its state when the publish policy says so.
    /// </summary>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        foreach (var device in _devices)
        {
            await TickAsync(device, now, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Called for every message on a subscribed topic. Never throws for a bad message.</summary>
    public Task HandleMessageAsync(MqttInboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        _logger.LogDebug("MQTT: ignoring the message on {Topic}", message.Topic);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Before a clean disconnect: say <c>offline</c> ourselves, because the broker publishes the
    /// last will only when the connection is lost.
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken)
        => PublishStatusAsync(MqttTopics.Offline, cancellationToken);

    private async Task TickAsync(DeviceSession device, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var snapshot = _output.Latest(device.Key);
        var online = DeviceAvailability.IsOnline(snapshot.ReadingReceivedAt, now, device.PollInterval);

        // Also on the first tick of a connection, before the device answered anything: "offline"
        // then replaces a retained "online" that a previous run may have left behind.
        if (device.PublishedOnline != online)
        {
            await PublishAvailabilityAsync(device, online, cancellationToken).ConfigureAwait(false);
        }

        // Nothing is published to the state topic while the device is offline.
        if (!online || snapshot.State.Reading is not { } reading)
        {
            return;
        }

        var json = device.Json(reading);
        if (StatePublishPolicy.ShouldPublish(
                online, json, device.PublishedJson, device.StatePublishedAt, now,
                _options.MinPublishInterval, _options.HeartbeatInterval))
        {
            await _connection.PublishAsync(device.StateTopic, json, MqttQos.AtMostOnce, retain: true, cancellationToken)
                .ConfigureAwait(false);
            device.PublishedJson = json;
            device.StatePublishedAt = now;
        }
    }

    private Task PublishStatusAsync(string payload, CancellationToken cancellationToken)
        => _connection.PublishAsync(_topics.Status, payload, MqttQos.AtLeastOnce, retain: true, cancellationToken);

    private async Task PublishAvailabilityAsync(DeviceSession device, bool online, CancellationToken cancellationToken)
    {
        await _connection.PublishAsync(
            device.AvailabilityTopic,
            online ? MqttTopics.Online : MqttTopics.Offline,
            MqttQos.AtLeastOnce,
            retain: true,
            cancellationToken).ConfigureAwait(false);

        // At debug level: the poll loop already tells the user when a meter goes and comes back.
        _logger.LogDebug("MQTT: {Device} is {Availability}", device.Key, online ? MqttTopics.Online : MqttTopics.Offline);
        device.PublishedOnline = online;
    }

    /// <summary>What this connection has been told about one device so far.</summary>
    private sealed class DeviceSession(MqttDevice device, MqttTopics topics)
    {
        private readonly IReadOnlyList<QuantityEntry> _entries = QuantityCatalogue.For(device.Info.Quantities);

        // The JSON of the reading it was built from, so that a tick without a new reading costs nothing.
        private MeterReading? _jsonReading;
        private string? _json;

        public MeterKey Key { get; } = device.Info.Key;

        public TimeSpan PollInterval { get; } = device.PollInterval;

        public string AvailabilityTopic { get; } = topics.Availability(device.Info.Key);

        public string StateTopic { get; } = topics.State(device.Info.Key);

        /// <summary>Null: nothing said yet on this connection.</summary>
        public bool? PublishedOnline { get; set; }

        public string? PublishedJson { get; set; }

        public DateTimeOffset? StatePublishedAt { get; set; }

        public string Json(MeterReading reading)
        {
            if (!ReferenceEquals(reading, _jsonReading) || _json is null)
            {
                _json = MqttStateDocument.Build(_entries, reading);
                _jsonReading = reading;
            }

            return _json;
        }
    }
}
