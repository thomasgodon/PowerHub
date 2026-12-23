using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PowerHub.Domain;

namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// What the hub does on one broker connection, from connect to disconnect. A new session is
/// created after every (re)connect, so everything "already sent" starts from scratch: status,
/// discovery, availability, state.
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
    private readonly HubInfo _hub;
    private readonly ILogger<MqttSession> _logger;
    private readonly List<DeviceSession> _devices;

    public MqttSession(
        IMqttConnection connection,
        MqttOutput output,
        IOptions<MqttOptions> options,
        TimeProvider time,
        HubInfo hub,
        ILogger<MqttSession> logger)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);

        _connection = connection;
        _output = output;
        _options = options.Value;
        _topics = new MqttTopics(_options);
        _time = time;
        _hub = hub;
        _logger = logger;
        _devices = [.. output.Devices.Select(device => new DeviceSession(device, _topics))];
    }

    /// <summary>
    /// How long a device waits after Home Assistant's birth message before its discovery is
    /// sent again: a random 1 to 5 s per device, so that many devices (and many hubs) do not
    /// all answer in the same instant.
    /// </summary>
    internal Func<TimeSpan> BirthDelay { get; set; } =
        () => TimeSpan.FromMilliseconds(Random.Shared.Next(1000, 5001));

    /// <summary>Right after a connect: the hub is online, and listens for Home Assistant's birth message.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await PublishStatusAsync(MqttTopics.Online, cancellationToken).ConfigureAwait(false);

        if (_options.DiscoveryEnabled)
        {
            await _connection.SubscribeAsync(_topics.HomeAssistantStatus, MqttQos.AtLeastOnce, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Called on every wake-up of the background loop (a new note, or a few times a second).
    /// Publishes what is due, device by device in configuration order: its discovery (the first
    /// time, when its device information changed, after Home Assistant's birth message), its
    /// availability when that changed, then its state when the publish policy says so.
    /// </summary>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var announced = 0;

        foreach (var device in _devices)
        {
            if (await TickAsync(device, now, cancellationToken).ConfigureAwait(false))
            {
                announced++;
            }
        }

        if (announced > 0)
        {
            _logger.LogInformation("MQTT: announced {Count} device(s) to Home Assistant", announced);
        }
    }

    /// <summary>Called for every message on a subscribed topic. Never throws for a bad message.</summary>
    public Task HandleMessageAsync(MqttInboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Topic == _topics.HomeAssistantStatus)
        {
            OnHomeAssistantStatus(message.Payload);
        }
        else
        {
            _logger.LogDebug("MQTT: ignoring the message on {Topic}", message.Topic);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Before a clean disconnect: say <c>offline</c> ourselves, because the broker publishes the
    /// last will only when the connection is lost.
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken)
        => PublishStatusAsync(MqttTopics.Offline, cancellationToken);

    /// <summary>
    /// Home Assistant (re)started: it has forgotten every device that is not retained on the
    /// broker, and the hub's discovery is not retained on purpose (retained discovery brings
    /// deleted devices back). So every device is announced again, each after its own delay.
    /// </summary>
    private void OnHomeAssistantStatus(string payload)
    {
        if (!_options.DiscoveryEnabled ||
            !string.Equals(payload.Trim(), MqttTopics.Online, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var now = _time.GetUtcNow();
        foreach (var device in _devices)
        {
            // A second birth message in a row does not push the moment further away.
            device.RediscoverAt ??= now + BirthDelay();
        }

        _logger.LogInformation("MQTT: Home Assistant is online; announcing the devices again shortly");
    }

    /// <returns>Whether the device's discovery message was sent.</returns>
    private async Task<bool> TickAsync(DeviceSession device, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var snapshot = _output.Latest(device.Key);
        var announced = false;

        // Discovery does not wait for the first reading: a meter that is switched off when the
        // hub starts must still exist in Home Assistant, as unavailable.
        if (_options.DiscoveryEnabled)
        {
            announced = await PublishDiscoveryIfDueAsync(device, DiscoveryInput.From(snapshot.State), now, cancellationToken)
                .ConfigureAwait(false);
        }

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
            return announced;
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

        return announced;
    }

    private async Task<bool> PublishDiscoveryIfDueAsync(
        DeviceSession device, DiscoveryInput input, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var birthDue = device.RediscoverAt is { } at && now >= at;
        if (input == device.PublishedDiscovery && !birthDue)
        {
            return false;
        }

        // QoS 1, not retained.
        await _connection.PublishAsync(
            device.DiscoveryTopic,
            MqttDiscoveryDocument.Build(input, _topics, _hub),
            MqttQos.AtLeastOnce,
            retain: false,
            cancellationToken).ConfigureAwait(false);

        device.PublishedDiscovery = input;
        device.RediscoverAt = null;

        // After every discovery message: the hub's status, the device's availability and its
        // state again, so that new entities have their values at once. Availability and state
        // follow in the same tick, because they now count as not yet said.
        await PublishStatusAsync(MqttTopics.Online, cancellationToken).ConfigureAwait(false);
        device.PublishedOnline = null;
        device.PublishedJson = null;
        device.StatePublishedAt = null;
        return true;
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
        private readonly IReadOnlyList<QuantityEntry> _entries = MqttQuantityCatalogue.For(device.Info.Quantities);

        // The JSON of the reading it was built from, so that a tick without a new reading costs nothing.
        private MeterReading? _jsonReading;
        private string? _json;

        public MeterKey Key { get; } = device.Info.Key;

        public TimeSpan PollInterval { get; } = device.PollInterval;

        public string AvailabilityTopic { get; } = topics.Availability(device.Info.Key);

        public string StateTopic { get; } = topics.State(device.Info.Key);

        public string DiscoveryTopic { get; } = topics.Discovery(device.Info.Key);

        /// <summary>What the last discovery message on this connection was built from; null: none yet.</summary>
        public DiscoveryInput? PublishedDiscovery { get; set; }

        /// <summary>When the discovery is sent again because Home Assistant asked; null: not asked.</summary>
        public DateTimeOffset? RediscoverAt { get; set; }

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
