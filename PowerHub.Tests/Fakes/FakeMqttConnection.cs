using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Fakes;

internal sealed record PublishedMessage(string Topic, string Payload, MqttQos Qos, bool Retain);

/// <summary>
/// A hand-written <see cref="IMqttConnection"/>: no broker, no network. Records what the hub
/// does and lets a test fail connects, drop the connection, stall and deliver messages.
/// </summary>
internal sealed class FakeMqttConnection(TimeProvider? time = null) : IMqttConnection
{
    private readonly Lock _gate = new();
    private readonly List<(MqttConnectSettings Settings, DateTimeOffset At)> _connects = [];
    private readonly List<PublishedMessage> _published = [];
    private readonly List<(string Filter, MqttQos Qos)> _subscriptions = [];
    private volatile bool _connected;
    private int _connectFailures;
    private int _publishFailures;
    private int _disconnects;

    public bool IsConnected => _connected;

    public Func<MqttInboundMessage, Task>? MessageReceived { get; set; }

    public Action? ConnectionLost { get; set; }

    /// <summary>How many of the next connects throw (the broker is unreachable).</summary>
    public int ConnectFailures
    {
        get => Volatile.Read(ref _connectFailures);
        set => Volatile.Write(ref _connectFailures, value);
    }

    /// <summary>How many of the next publishes throw.</summary>
    public int PublishFailures
    {
        get => Volatile.Read(ref _publishFailures);
        set => Volatile.Write(ref _publishFailures, value);
    }

    /// <summary>The text of the exception a failing connect throws.</summary>
    public string ConnectFailure { get; set; } = "The broker is unreachable.";

    /// <summary>When set, every publish waits for it: a broker that accepted the connection and then stalls.</summary>
    public TaskCompletionSource? Stall { get; set; }

    public int Disconnects => Volatile.Read(ref _disconnects);

    public IReadOnlyList<MqttConnectSettings> Connects
    {
        get
        {
            lock (_gate)
            {
                return [.. _connects.Select(connect => connect.Settings)];
            }
        }
    }

    /// <summary>When each connect was attempted, on the clock the fake was given.</summary>
    public IReadOnlyList<DateTimeOffset> ConnectTimes
    {
        get
        {
            lock (_gate)
            {
                return [.. _connects.Select(connect => connect.At)];
            }
        }
    }

    public IReadOnlyList<PublishedMessage> Published
    {
        get
        {
            lock (_gate)
            {
                return [.. _published];
            }
        }
    }

    public IReadOnlyList<(string Filter, MqttQos Qos)> Subscriptions
    {
        get
        {
            lock (_gate)
            {
                return [.. _subscriptions];
            }
        }
    }

    public string[] PublishedTopics => [.. Published.Select(message => message.Topic)];

    public PublishedMessage[] PublishedTo(string topic) => [.. Published.Where(message => message.Topic == topic)];

    /// <summary>The payloads published to a topic, oldest first.</summary>
    public string[] Payloads(string topic) => [.. PublishedTo(topic).Select(message => message.Payload)];

    public void ClearPublished()
    {
        lock (_gate)
        {
            _published.Clear();
        }
    }

    public Task ConnectAsync(MqttConnectSettings settings, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _connects.Add((settings, (time ?? TimeProvider.System).GetUtcNow()));
        }

        if (ConnectFailures > 0)
        {
            Interlocked.Decrement(ref _connectFailures);
            return Task.FromException(new IOException(ConnectFailure));
        }

        _connected = true;
        return Task.CompletedTask;
    }

    public async Task PublishAsync(string topic, string payload, MqttQos qos, bool retain, CancellationToken cancellationToken)
    {
        if (!_connected)
        {
            throw new IOException("Not connected.");
        }

        if (Stall is { } stall)
        {
            await stall.Task.WaitAsync(cancellationToken);
        }

        if (PublishFailures > 0)
        {
            Interlocked.Decrement(ref _publishFailures);
            throw new IOException("The broker did not take the message.");
        }

        lock (_gate)
        {
            _published.Add(new PublishedMessage(topic, payload, qos, retain));
        }
    }

    public Task SubscribeAsync(string topicFilter, MqttQos qos, CancellationToken cancellationToken)
    {
        if (!_connected)
        {
            return Task.FromException(new IOException("Not connected."));
        }

        lock (_gate)
        {
            _subscriptions.Add((topicFilter, qos));
        }

        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken cancellationToken)
    {
        _connected = false;
        Interlocked.Increment(ref _disconnects);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The broker went away: the connection is gone and the hub is told so.</summary>
    public void SimulateConnectionLoss()
    {
        _connected = false;
        ConnectionLost?.Invoke();
    }

    /// <summary>A message arrives on a subscribed topic.</summary>
    public Task DeliverAsync(string topic, string payload)
        => MessageReceived?.Invoke(new MqttInboundMessage(topic, payload)) ?? Task.CompletedTask;
}
