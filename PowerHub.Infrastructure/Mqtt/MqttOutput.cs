using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using PowerHub.Application.Board;
using PowerHub.Application.Outputs;
using PowerHub.Domain;

namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// The MQTT output as the poll loops see it: a board observer that takes a note and returns.
/// One slot per device, newest wins, no queue that could grow. All network work is done by
/// <see cref="MqttPublisherService"/> on its own thread, so a broker that is down, slow or
/// unreachable never delays a poll.
/// </summary>
internal sealed class MqttOutput : IMeterBoardObserver, IOutputStatus
{
    private readonly MqttOptions _options;
    private readonly IMqttConnection _connection;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<MeterKey, MqttDeviceSnapshot> _latest = new();

    public MqttOutput(IOptions<MqttOptions> options, IMqttConnection connection, IMeterBoard board, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(board);

        _options = options.Value;
        _connection = connection;
        _time = time;

        // Every configured device is known from the start, before it answered anything: it is
        // announced and reported as offline without waiting for its first reading.
        var pollIntervals = board.Lines.ToDictionary(line => line.Line.Name, line => line.Line.PollInterval, StringComparer.Ordinal);
        var devices = new List<MqttDevice>();
        foreach (var state in board.Meters)
        {
            devices.Add(new MqttDevice(state.Meter, pollIntervals[state.Meter.Line]));
            _latest[state.Meter.Key] = new MqttDeviceSnapshot(state, state.Reading?.Timestamp);
        }

        Devices = devices;
    }

    /// <summary>Every device the hub publishes, in configuration order.</summary>
    public IReadOnlyList<MqttDevice> Devices { get; }

    /// <summary>Wakes the background service: a new note, a received message or a lost connection.</summary>
    public WakeSignal Wake { get; } = new();

    public string Name => "MQTT";

    public bool Enabled => _options.Enabled;

    /// <summary>On by default, but without a broker it does nothing.</summary>
    public bool Active => _options.IsActive;

    public bool Connected => Active && _connection.IsConnected;

    /// <summary>The newest state of a device and when its newest reading arrived.</summary>
    public MqttDeviceSnapshot Latest(MeterKey key) => _latest[key];

    public void MeterChanged(MeterState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (!Active)
        {
            return;
        }

        // A change without a new reading (a problem text, say) keeps the reading's arrival time:
        // that time is what the device's availability on MQTT is measured from.
        var now = _time.GetUtcNow();
        _latest.AddOrUpdate(
            state.Meter.Key,
            _ => new MqttDeviceSnapshot(state, state.Reading is null ? null : now),
            (_, previous) => new MqttDeviceSnapshot(
                state,
                state.Reading is null ? null
                    : ReferenceEquals(state.Reading, previous.State.Reading) ? previous.ReadingReceivedAt
                    : now));

        Wake.Set();
    }

    public void LineChanged(LineState state)
    {
        // Nothing on MQTT is per line.
    }
}

/// <summary>A device as the MQTT output publishes it.</summary>
/// <param name="Info">What is known about the meter from configuration and its type.</param>
/// <param name="PollInterval">The poll interval of its line: how often a reading is expected.</param>
internal sealed record MqttDevice(MeterInfo Info, TimeSpan PollInterval);

/// <summary>The newest state of a device as a poll loop handed it over.</summary>
/// <param name="State">The state on the board.</param>
/// <param name="ReadingReceivedAt">When its newest reading arrived; null when there is none yet.</param>
internal sealed record MqttDeviceSnapshot(MeterState State, DateTimeOffset? ReadingReceivedAt);
