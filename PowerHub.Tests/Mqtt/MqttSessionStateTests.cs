using PowerHub.Domain;
using PowerHub.Infrastructure.Mqtt;
using PowerHub.Tests.Fakes;

namespace PowerHub.Tests.Mqtt;

/// <summary>
/// What a connection is told about the devices' availability and values: a session with two
/// meters, driven by the test, on a fake clock.
/// </summary>
public class MqttSessionStateTests
{
    private const string Availability1 = "powerhub/meter1/availability";
    private const string Availability2 = "powerhub/meter2/availability";
    private const string State1 = "powerhub/meter1/state";
    private const string State2 = "powerhub/meter2/state";

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Without Home Assistant discovery, so that these tests see availability and state alone.
    /// What discovery adds to them is in <see cref="MqttSessionDiscoveryTests"/>.
    /// </summary>
    private static MqttHarness Mqtt(Action<MqttOptions>? configure = null, TimeSpan? pollInterval = null)
        => new(
            options =>
            {
                options.DiscoveryEnabled = false;
                configure?.Invoke(options);
            },
            pollInterval: pollInterval);

    private static Task Tick(MqttSession session) => session.TickAsync(CancellationToken.None);

    /// <summary>A second passes, the meter answers with this voltage, the session is woken.</summary>
    private static async Task Poll(MqttHarness mqtt, MqttSession session, double volts, int meter = 1)
    {
        mqtt.Time.Advance(Second);
        mqtt.Answer(meter, (MeterQuantity.Voltage, volts));
        await Tick(session);
    }

    // --- availability ---

    [Fact]
    public async Task Every_device_is_offline_from_the_start()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();

        await Tick(session);

        Assert.Equal(
            [
                new PublishedMessage("powerhub/status", "online", MqttQos.AtLeastOnce, Retain: true),
                new PublishedMessage(Availability1, "offline", MqttQos.AtLeastOnce, Retain: true),
                new PublishedMessage(Availability2, "offline", MqttQos.AtLeastOnce, Retain: true),
            ],
            mqtt.Connection.Published);
    }

    [Fact]
    public async Task A_device_is_online_with_its_first_reading_and_its_state_follows()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();
        await Tick(session);
        mqtt.Connection.ClearPublished();

        mqtt.Answer(1, (MeterQuantity.Voltage, 230.2), (MeterQuantity.ActivePower, 412));
        await Tick(session);

        Assert.Equal(2, mqtt.Connection.Published.Count);
        Assert.Equal(new PublishedMessage(Availability1, "online", MqttQos.AtLeastOnce, Retain: true), mqtt.Connection.Published[0]);

        var state = mqtt.Connection.Published[1];
        Assert.Equal(State1, state.Topic);
        Assert.Equal(MqttQos.AtMostOnce, state.Qos);
        Assert.True(state.Retain);
        Assert.StartsWith("""{"voltage":230.2,"current":null,"active_power":412,""", state.Payload);
    }

    [Fact]
    public async Task What_did_not_change_is_not_said_again_at_every_tick()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        for (var tick = 0; tick < 20; tick++)
        {
            mqtt.Time.Advance(TimeSpan.FromMilliseconds(250));
            await Tick(session);
        }

        Assert.Empty(mqtt.Connection.Published);
    }

    [Fact]
    public async Task A_device_is_offline_once_ten_seconds_have_passed_without_a_reading()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        mqtt.Time.Advance(TimeSpan.FromSeconds(10));
        await Tick(session);
        Assert.Empty(mqtt.Connection.PublishedTo(Availability1)); // exactly at the limit: still online

        mqtt.Time.Advance(TimeSpan.FromMilliseconds(1));
        await Tick(session);

        Assert.Equal(
            new PublishedMessage(Availability1, "offline", MqttQos.AtLeastOnce, Retain: true),
            Assert.Single(mqtt.Connection.Published));
    }

    [Fact]
    public async Task On_a_slowly_polled_line_a_device_has_three_poll_intervals()
    {
        var mqtt = Mqtt(pollInterval: TimeSpan.FromSeconds(30));
        var session = await mqtt.StartSessionAsync();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        mqtt.Time.Advance(TimeSpan.FromSeconds(90));
        await Tick(session);
        Assert.Empty(mqtt.Connection.PublishedTo(Availability1));

        mqtt.Time.Advance(TimeSpan.FromMilliseconds(1));
        await Tick(session);
        Assert.Equal(["offline"], mqtt.Connection.Payloads(Availability1));
    }

    [Fact]
    public async Task A_change_on_the_board_that_is_not_a_reading_does_not_keep_a_device_online()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        // The meter stops answering: the board keeps its last reading and reports a problem,
        // round after round.
        for (var round = 1; round <= 11; round++)
        {
            mqtt.Time.Advance(Second);
            mqtt.Board.Update(MqttHarness.Key(1), state => state with { Problem = $"no answer ({round})" });
            await Tick(session);
        }

        Assert.Equal(["offline"], mqtt.Connection.Payloads(Availability1));
        Assert.Empty(mqtt.Connection.PublishedTo(State1));
    }

    [Fact]
    public async Task A_device_that_delivers_again_is_online_again()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();
        await Poll(mqtt, session, 230);
        mqtt.Time.Advance(TimeSpan.FromSeconds(11));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        await Poll(mqtt, session, 231);

        Assert.Equal([Availability1, State1], mqtt.Connection.PublishedTopics);
        Assert.Equal("online", mqtt.Connection.Published[0].Payload);
        Assert.StartsWith("""{"voltage":231,""", mqtt.Connection.Published[1].Payload);
    }

    [Fact]
    public async Task One_device_going_offline_changes_nothing_for_another()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        mqtt.Answer(2, (MeterQuantity.Voltage, 231));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        // Meter 1 stops; meter 2 goes on, with a new value every second.
        for (var second = 1; second <= 15; second++)
        {
            await Poll(mqtt, session, 231 + second, meter: 2);
        }

        Assert.Equal(["offline"], mqtt.Connection.Payloads(Availability1));
        Assert.Empty(mqtt.Connection.PublishedTo(State1));
        Assert.Empty(mqtt.Connection.PublishedTo(Availability2));
        Assert.Equal(15, mqtt.Connection.PublishedTo(State2).Length);
    }

    // --- publishing ---

    [Fact]
    public async Task Unchanged_values_are_published_once_per_heartbeat()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        // Five minutes of readings that all say the same.
        for (var second = 1; second <= 300; second++)
        {
            await Poll(mqtt, session, 230);
        }

        Assert.Equal(5, mqtt.Connection.PublishedTo(State1).Length);
        Assert.Empty(mqtt.Connection.PublishedTo(Availability1));
    }

    [Fact]
    public async Task Values_that_differ_only_in_what_is_rounded_away_are_unchanged_values()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230.20));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        for (var second = 1; second <= 30; second++)
        {
            await Poll(mqtt, session, 230.20 + (second % 4 * 0.01)); // noise in the second decimal
        }

        Assert.Empty(mqtt.Connection.PublishedTo(State1));
    }

    [Fact]
    public async Task Changing_values_are_published_at_most_once_per_minimum_interval()
    {
        var mqtt = Mqtt(options => options.MinPublishInterval = TimeSpan.FromSeconds(5));
        var session = await mqtt.StartSessionAsync();
        mqtt.Answer(1, (MeterQuantity.Voltage, 200));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        for (var second = 1; second <= 20; second++)
        {
            await Poll(mqtt, session, 200 + second);
        }

        // Every fifth second, each time with the value of that moment.
        Assert.Equal(
            ["""{"voltage":205,""", """{"voltage":210,""", """{"voltage":215,""", """{"voltage":220,"""],
            mqtt.Connection.Payloads(State1).Select(payload => payload[..15]));
    }

    [Fact]
    public async Task With_the_default_interval_a_value_that_changes_every_second_is_published_every_second()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();
        mqtt.Answer(1, (MeterQuantity.Voltage, 200));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        for (var second = 1; second <= 10; second++)
        {
            await Poll(mqtt, session, 200 + second);
            await Tick(session); // and a tick in between changes nothing
        }

        Assert.Equal(10, mqtt.Connection.PublishedTo(State1).Length);
    }

    [Fact]
    public async Task Nothing_is_published_to_the_state_topic_while_a_device_is_offline()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        // Long past the heartbeat, without a reading.
        for (var minute = 0; minute < 5; minute++)
        {
            mqtt.Time.Advance(TimeSpan.FromMinutes(1));
            await Tick(session);
        }

        Assert.Equal([Availability1], mqtt.Connection.PublishedTopics);
    }

    [Fact]
    public async Task An_unknown_value_is_published_as_null()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();

        mqtt.Answer(1, (MeterQuantity.Voltage, 230.2));
        await Tick(session);

        var payload = Assert.Single(mqtt.Connection.Payloads(State1));
        Assert.Contains("\"voltage\":230.2", payload);
        Assert.Contains("\"active_power\":null", payload);
        Assert.DoesNotContain("\"active_power\":0", payload);
    }

    // --- a new connection ---

    [Fact]
    public async Task A_new_connection_is_told_everything_again()
    {
        var mqtt = Mqtt();
        var first = await mqtt.StartSessionAsync();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(first);
        mqtt.Connection.ClearPublished();

        // The connection is lost and made again: a new session, with nothing "already sent".
        mqtt.Time.Advance(TimeSpan.FromSeconds(2));
        var second = await mqtt.StartSessionAsync();
        await Tick(second);

        Assert.Equal(
            ["powerhub/status", Availability1, State1, Availability2],
            mqtt.Connection.PublishedTopics);
        Assert.Equal(["online", "online"], mqtt.Connection.Published.Take(2).Select(message => message.Payload));
        Assert.Equal("offline", mqtt.Connection.Published[3].Payload);
    }

    [Fact]
    public async Task A_device_that_went_silent_while_the_broker_was_away_is_offline_on_the_new_connection()
    {
        var mqtt = Mqtt();
        var first = await mqtt.StartSessionAsync();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(first);
        mqtt.Connection.ClearPublished();

        mqtt.Time.Advance(TimeSpan.FromMinutes(5));
        var second = await mqtt.StartSessionAsync();
        await Tick(second);

        Assert.Equal(["offline"], mqtt.Connection.Payloads(Availability1));
        Assert.Empty(mqtt.Connection.PublishedTo(State1));
    }

    [Fact]
    public async Task Stopping_says_offline_for_the_hub()
    {
        var mqtt = Mqtt();
        var session = await mqtt.StartSessionAsync();
        mqtt.Connection.ClearPublished();

        await session.StopAsync(CancellationToken.None);

        Assert.Equal(
            new PublishedMessage("powerhub/status", "offline", MqttQos.AtLeastOnce, Retain: true),
            Assert.Single(mqtt.Connection.Published));
    }

    [Fact]
    public async Task Another_topic_prefix_moves_every_topic()
    {
        var mqtt = Mqtt(options => options.TopicPrefix = "garage");
        var session = await mqtt.StartSessionAsync();

        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(session);

        Assert.Equal(
            ["garage/status", "garage/meter1/availability", "garage/meter1/state", "garage/meter2/availability"],
            mqtt.Connection.PublishedTopics);
    }
}
