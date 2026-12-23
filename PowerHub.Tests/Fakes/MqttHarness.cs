using System.Diagnostics;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PowerHub.Application.Board;
using PowerHub.Application.Meters;
using PowerHub.Application.Options;
using PowerHub.Domain;
using PowerHub.Infrastructure.Meters.Eastron;
using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Fakes;

/// <summary>
/// Wires the MQTT output the way the hub does, with the real board and the real meter type, but
/// with a fake connection, a fake clock and a log that is kept: no broker, no network, no
/// sleeping. The meters are <c>meter1</c>, <c>meter2</c> … of type SDM120M on one line.
/// </summary>
internal sealed class MqttHarness
{
    public static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <param name="configure">Changes to the MQTT options; the default is only a broker host.</param>
    /// <param name="meters">How many meters are configured.</param>
    /// <param name="pollInterval">The line's poll interval; default one second.</param>
    public MqttHarness(Action<MqttOptions>? configure = null, int meters = 2, TimeSpan? pollInterval = null)
    {
        // Only the host: MQTT is on by default.
        Options = new MqttOptions { Host = "mqtt.example.com" };
        configure?.Invoke(Options);
        OptionsWrapper = Microsoft.Extensions.Options.Options.Create(Options);
        Topics = new MqttTopics(Options);
        Time = new FakeTimeProvider(Start);
        Connection = new FakeMqttConnection(Time);

        var line = new LineOptions
        {
            Name = "line1",
            Host = "gateway.example.lan",
            PollInterval = pollInterval ?? TimeSpan.FromSeconds(1),
            Devices =
            [
                .. Enumerable.Range(1, meters).Select(number => new DeviceOptions
                {
                    Key = $"meter{number}", Name = $"Meter {number}", Type = "SDM120M", UnitId = number,
                }),
            ],
        };

        var layout = HubLayout.From(new PowerHubOptions { Lines = [line] }, new MeterDriverRegistry([new Sdm120mDriver()]));
        Board = new MeterBoard(layout, new SharedLogger<MeterBoard>(Log));
        Output = new MqttOutput(OptionsWrapper, Connection, Board, Time);
        Board.Subscribe(Output);

        Service = new MqttPublisherService(
            OptionsWrapper, Connection, Output, CreateSession, Time, new SharedLogger<MqttPublisherService>(Log));
    }

    public MqttOptions Options { get; }

    public IOptions<MqttOptions> OptionsWrapper { get; }

    public MqttTopics Topics { get; }

    public FakeMqttConnection Connection { get; }

    public FakeTimeProvider Time { get; }

    /// <summary>Everything the MQTT classes log, in one list.</summary>
    public RecordingLogger Log { get; } = new();

    public MeterBoard Board { get; }

    public MqttOutput Output { get; }

    public MqttPublisherService Service { get; }

    public static MeterKey Key(int number) => MeterKey.Parse($"meter{number}");

    /// <summary>A session as the service creates one after every connect.</summary>
    public MqttSession CreateSession() => new(Connection, Output, OptionsWrapper, Time, Hub, new SharedLogger<MqttSession>(Log))
    {
        // No randomness in tests.
        BirthDelay = () => BirthDelays.Count > 0 ? BirthDelays.Dequeue() : BirthDelay,
    };

    public HubInfo Hub { get; } = new("PowerHub", "1.2.3", HubInfo.ProjectUrl);

    /// <summary>How long a device waits after Home Assistant's birth message before it is announced again.</summary>
    public TimeSpan BirthDelay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>When filled: the delays of the next devices, in configuration order, instead of <see cref="BirthDelay"/>.</summary>
    public Queue<TimeSpan> BirthDelays { get; } = new();

    /// <summary>A message from the broker, handled by the session as the service does it.</summary>
    public static Task DeliverAsync(MqttSession session, string topic, string payload)
        => session.HandleMessageAsync(new MqttInboundMessage(topic, payload), CancellationToken.None);

    /// <summary>
    /// A session on an established connection, driven by the test itself (no background
    /// service): connect and start.
    /// </summary>
    public async Task<MqttSession> StartSessionAsync()
    {
        await Connection.ConnectAsync(MqttConnectSettings.From(Options, Topics), CancellationToken.None);
        var session = CreateSession();
        await session.StartAsync(CancellationToken.None);
        return session;
    }

    /// <summary>
    /// A meter answered: a new reading on the board, as a poll loop stores it. Quantities that
    /// are not given are unknown.
    /// </summary>
    public MeterState Answer(int meter, params (MeterQuantity Quantity, double? Value)[] values)
    {
        var now = Time.GetUtcNow();
        return Board.Update(Key(meter), state =>
        {
            var given = values.ToDictionary(value => value.Quantity, value => value.Value);
            var reading = new MeterReading(
                state.Meter.Key,
                now,
                state.Meter.Quantities.Select(quantity => KeyValuePair.Create(quantity, given.GetValueOrDefault(quantity))));

            return state with { Reading = reading, Available = true, LastAnswered = now, Problem = null };
        });
    }

    /// <summary>What a poll loop learned about who the meter is.</summary>
    public MeterState Identify(int meter, string? serialNumber, string? firmwareVersion)
        => Board.Update(Key(meter), state => state with { Identity = new MeterIdentity(serialNumber, "0020", firmwareVersion) });

    /// <summary>
    /// Lets the background service run until the condition holds, moving the fake clock forward
    /// in small steps so that its timers fire. Fails after ten seconds of real time.
    /// </summary>
    public async Task RunUntilAsync(Func<bool> condition, string because, TimeSpan? step = null)
    {
        var patience = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(patience.Elapsed < TimeSpan.FromSeconds(10), $"Not reached: {because}");
            Time.Advance(step ?? TimeSpan.FromMilliseconds(250));
            await Task.Delay(2);
        }
    }
}
