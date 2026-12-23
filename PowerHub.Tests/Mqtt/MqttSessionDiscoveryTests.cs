using System.Text.Json.Nodes;
using PowerHub.Domain;
using PowerHub.Infrastructure.Mqtt;
using PowerHub.Tests.Fakes;

namespace PowerHub.Tests.Mqtt;

/// <summary>
/// When a device is announced to Home Assistant, and what follows the announcement: a session
/// with two meters, driven by the test, on a fake clock.
/// </summary>
public class MqttSessionDiscoveryTests
{
    private const string Status = "powerhub/status";
    private const string Discovery1 = "homeassistant/device/powerhub_meter1/config";
    private const string Discovery2 = "homeassistant/device/powerhub_meter2/config";
    private const string Availability1 = "powerhub/meter1/availability";
    private const string Availability2 = "powerhub/meter2/availability";
    private const string State1 = "powerhub/meter1/state";
    private const string HomeAssistantStatus = "homeassistant/status";

    private static Task Tick(MqttSession session) => session.TickAsync(CancellationToken.None);

    private static JsonNode Device(PublishedMessage discovery) => JsonNode.Parse(discovery.Payload)!["dev"]!;

    /// <summary>A session that has said everything there is to say, with nothing published left to look at.</summary>
    private static async Task<(MqttHarness Mqtt, MqttSession Session)> Settled(Action<MqttOptions>? configure = null)
    {
        var mqtt = new MqttHarness(configure);
        var session = await mqtt.StartSessionAsync();
        await Tick(session);
        mqtt.Connection.ClearPublished();
        return (mqtt, session);
    }

    // --- after connecting ---

    [Fact]
    public async Task After_connecting_every_device_is_announced_without_waiting_for_its_first_reading()
    {
        var mqtt = new MqttHarness();
        var session = await mqtt.StartSessionAsync();

        await Tick(session);

        // Per device: discovery, the hub's status again, the device's availability.
        Assert.Equal(
            [Status, Discovery1, Status, Availability1, Discovery2, Status, Availability2],
            mqtt.Connection.PublishedTopics);

        var discovery = mqtt.Connection.PublishedTo(Discovery1)[0];
        Assert.Equal(MqttQos.AtLeastOnce, discovery.Qos);
        Assert.False(discovery.Retain); // retained discovery brings deleted devices back
        Assert.Equal("Meter 1", Device(discovery)["name"]!.GetValue<string>());
        Assert.Null(Device(discovery)["sn"]);

        Assert.Equal(["offline"], mqtt.Connection.Payloads(Availability1));
        Assert.Equal(["offline"], mqtt.Connection.Payloads(Availability2));
        Assert.All(mqtt.Connection.PublishedTo(Status), message => Assert.Equal("online", message.Payload));
    }

    [Fact]
    public async Task The_hub_listens_for_home_assistants_birth_message()
    {
        var mqtt = new MqttHarness();

        await mqtt.StartSessionAsync();

        Assert.Equal((HomeAssistantStatus, MqttQos.AtLeastOnce), Assert.Single(mqtt.Connection.Subscriptions));
    }

    [Fact]
    public async Task A_device_is_not_announced_again_at_every_tick_or_with_every_reading()
    {
        var (mqtt, session) = await Settled();

        for (var second = 1; second <= 120; second++)
        {
            mqtt.Time.Advance(TimeSpan.FromSeconds(1));
            mqtt.Answer(1, (MeterQuantity.Voltage, 230 + (second % 3)));
            await Tick(session);
        }

        Assert.Empty(mqtt.Connection.PublishedTo(Discovery1));
        Assert.Empty(mqtt.Connection.PublishedTo(Discovery2));
        Assert.Empty(mqtt.Connection.PublishedTo(Status));
    }

    // --- changed device information ---

    [Fact]
    public async Task Once_the_serial_number_is_known_the_device_is_announced_again_with_it()
    {
        var (mqtt, session) = await Settled();

        // A poll loop stores the identification together with the first reading.
        mqtt.Identify(1, serialNumber: "12345678", firmwareVersion: "010A");
        mqtt.Answer(1, (MeterQuantity.Voltage, 230.2));
        await Tick(session);

        // Discovery, then what the new entities need at once: status, availability, state.
        Assert.Equal([Discovery1, Status, Availability1, State1], mqtt.Connection.PublishedTopics);

        var device = Device(mqtt.Connection.Published[0]);
        Assert.Equal("12345678", device["sn"]!.GetValue<string>());
        Assert.Equal("010A", device["sw"]!.GetValue<string>());
        Assert.Equal("online", mqtt.Connection.Published[2].Payload);
        Assert.StartsWith("""{"voltage":230.2,""", mqtt.Connection.Published[3].Payload);
        Assert.Contains(mqtt.Log.Information, message => message == "MQTT: announced 1 device(s) to Home Assistant");
    }

    [Fact]
    public async Task A_meter_that_was_replaced_is_announced_again_as_the_same_device()
    {
        var (mqtt, session) = await Settled();
        mqtt.Identify(1, "11111111", "010A");
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        mqtt.Time.Advance(TimeSpan.FromMinutes(2));
        mqtt.Identify(1, "22222222", "010B");
        mqtt.Answer(1, (MeterQuantity.Voltage, 231));
        await Tick(session);

        var discovery = Assert.Single(mqtt.Connection.PublishedTo(Discovery1));
        Assert.Equal("22222222", Device(discovery)["sn"]!.GetValue<string>());
        Assert.Equal("010B", Device(discovery)["sw"]!.GetValue<string>());
        Assert.Equal("powerhub_meter1", Device(discovery)["ids"]![0]!.GetValue<string>());
        Assert.Empty(mqtt.Connection.PublishedTo(Discovery2));
    }

    [Fact]
    public async Task A_model_code_alone_is_not_device_information()
    {
        var (mqtt, session) = await Settled();

        mqtt.Board.Update(MqttHarness.Key(1), state => state with { Identity = new MeterIdentity(null, "0020", null) });
        await Tick(session);

        Assert.Empty(mqtt.Connection.Published);
    }

    [Fact]
    public async Task After_an_announcement_the_state_is_published_again_although_it_did_not_change()
    {
        var (mqtt, session) = await Settled();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(session);
        mqtt.Connection.ClearPublished();

        // Same reading, same values, well inside the heartbeat: only the announcement is new.
        mqtt.Identify(1, "12345678", "010A");
        await Tick(session);

        Assert.Equal([Discovery1, Status, Availability1, State1], mqtt.Connection.PublishedTopics);
    }

    // --- Home Assistant's birth message ---

    [Fact]
    public async Task After_home_assistants_birth_message_every_device_is_announced_again_after_its_own_delay()
    {
        var (mqtt, session) = await Settled();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(session);
        mqtt.Connection.ClearPublished();
        mqtt.BirthDelays.Enqueue(TimeSpan.FromSeconds(2));
        mqtt.BirthDelays.Enqueue(TimeSpan.FromSeconds(4));

        await MqttHarness.DeliverAsync(session, HomeAssistantStatus, "online");
        await Tick(session);
        Assert.Empty(mqtt.Connection.Published); // not in the same instant

        mqtt.Time.Advance(TimeSpan.FromSeconds(2) - TimeSpan.FromMilliseconds(1));
        await Tick(session);
        Assert.Empty(mqtt.Connection.Published);

        mqtt.Time.Advance(TimeSpan.FromMilliseconds(1));
        await Tick(session);
        Assert.Equal([Discovery1, Status, Availability1, State1], mqtt.Connection.PublishedTopics);
        mqtt.Connection.ClearPublished();

        mqtt.Time.Advance(TimeSpan.FromSeconds(2));
        await Tick(session);
        Assert.Equal([Discovery2, Status, Availability2], mqtt.Connection.PublishedTopics);
        mqtt.Connection.ClearPublished();

        // And then it is over: once per birth message.
        mqtt.Time.Advance(TimeSpan.FromMinutes(1));
        await Tick(session);
        Assert.Empty(mqtt.Connection.PublishedTo(Discovery1));
        Assert.Empty(mqtt.Connection.PublishedTo(Discovery2));
    }

    [Fact]
    public async Task Several_birth_messages_in_a_row_do_not_push_the_announcement_further_away()
    {
        var (mqtt, session) = await Settled();
        mqtt.BirthDelay = TimeSpan.FromSeconds(3);

        await MqttHarness.DeliverAsync(session, HomeAssistantStatus, "online");
        mqtt.Time.Advance(TimeSpan.FromSeconds(2));
        await MqttHarness.DeliverAsync(session, HomeAssistantStatus, "online");
        mqtt.Time.Advance(TimeSpan.FromSeconds(1));
        await Tick(session);

        Assert.Single(mqtt.Connection.PublishedTo(Discovery1));
        Assert.Single(mqtt.Connection.PublishedTo(Discovery2));

        // The second message did not order a second round either.
        mqtt.Connection.ClearPublished();
        mqtt.Time.Advance(TimeSpan.FromSeconds(10));
        await Tick(session);
        Assert.Empty(mqtt.Connection.PublishedTo(Discovery1));
    }

    [Theory]
    [InlineData("ONLINE")]
    [InlineData(" online\n")]
    public async Task The_birth_message_is_recognised_whatever_its_case_or_surrounding_space(string payload)
    {
        var (mqtt, session) = await Settled();

        await MqttHarness.DeliverAsync(session, HomeAssistantStatus, payload);
        mqtt.Time.Advance(TimeSpan.FromSeconds(5));
        await Tick(session);

        Assert.Single(mqtt.Connection.PublishedTo(Discovery1));
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("")]
    [InlineData("{\"state\":\"online\"}")]
    public async Task Home_assistant_going_away_or_saying_something_else_announces_nothing(string payload)
    {
        var (mqtt, session) = await Settled();

        await MqttHarness.DeliverAsync(session, HomeAssistantStatus, payload);
        mqtt.Time.Advance(TimeSpan.FromSeconds(10));
        await Tick(session);

        Assert.Empty(mqtt.Connection.Published);
    }

    [Fact]
    public async Task A_message_on_another_topic_is_ignored()
    {
        var (mqtt, session) = await Settled();

        await MqttHarness.DeliverAsync(session, "homeassistant/other", "online");
        await MqttHarness.DeliverAsync(session, "powerhub/meter1/set", "1");
        mqtt.Time.Advance(TimeSpan.FromSeconds(10));
        await Tick(session);

        Assert.Empty(mqtt.Connection.Published);
    }

    [Fact]
    public void The_real_delay_is_between_one_and_five_seconds()
    {
        var mqtt = new MqttHarness();
        var session = new MqttSession(
            mqtt.Connection, mqtt.Output, mqtt.OptionsWrapper, mqtt.Time, mqtt.Hub, new RecordingLogger<MqttSession>());

        var delays = Enumerable.Range(0, 2000).Select(_ => session.BirthDelay()).ToArray();

        Assert.All(delays, delay => Assert.InRange(delay, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)));
        Assert.True(delays.Distinct().Count() > 100, "The delays are not spread.");
    }

    // --- a new connection ---

    [Fact]
    public async Task After_a_reconnect_everything_is_said_again_in_order_per_device()
    {
        var (mqtt, first) = await Settled();
        mqtt.Identify(1, "12345678", "010A");
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        await Tick(first);
        mqtt.Connection.ClearPublished();

        mqtt.Time.Advance(TimeSpan.FromSeconds(3));
        var second = await mqtt.StartSessionAsync();
        await Tick(second);

        Assert.Equal(
            [Status, Discovery1, Status, Availability1, State1, Discovery2, Status, Availability2],
            mqtt.Connection.PublishedTopics);
        Assert.Equal("12345678", Device(mqtt.Connection.Published[1])["sn"]!.GetValue<string>()); // what is known is not forgotten
        Assert.Equal("online", mqtt.Connection.Published[3].Payload);
        Assert.Equal("offline", mqtt.Connection.Published[7].Payload);
    }

    // --- switched off ---

    [Fact]
    public async Task With_discovery_switched_off_nothing_is_published_under_the_discovery_prefix()
    {
        var mqtt = new MqttHarness(options => options.DiscoveryEnabled = false);
        var session = await mqtt.StartSessionAsync();
        mqtt.Identify(1, "12345678", "010A");
        mqtt.Answer(1, (MeterQuantity.Voltage, 230.2));
        await Tick(session);

        await MqttHarness.DeliverAsync(session, HomeAssistantStatus, "online");
        mqtt.Time.Advance(TimeSpan.FromSeconds(10));
        mqtt.Answer(1, (MeterQuantity.Voltage, 231));
        await Tick(session);

        Assert.DoesNotContain(mqtt.Connection.PublishedTopics, topic => topic.StartsWith("homeassistant/", StringComparison.Ordinal));
        Assert.Empty(mqtt.Connection.Subscriptions);

        // State and availability are what they are with discovery.
        Assert.Equal(
            [Status, Availability1, State1, Availability2, State1],
            mqtt.Connection.PublishedTopics);
    }

    [Fact]
    public async Task Another_discovery_prefix_moves_the_announcement_and_the_birth_topic()
    {
        var mqtt = new MqttHarness(options => options.DiscoveryPrefix = "ha");
        var session = await mqtt.StartSessionAsync();
        await Tick(session);

        Assert.Single(mqtt.Connection.PublishedTo("ha/device/powerhub_meter1/config"));
        Assert.Equal("ha/status", Assert.Single(mqtt.Connection.Subscriptions).Filter);

        mqtt.Connection.ClearPublished();
        await MqttHarness.DeliverAsync(session, "ha/status", "online");
        mqtt.Time.Advance(TimeSpan.FromSeconds(5));
        await Tick(session);

        Assert.Single(mqtt.Connection.PublishedTo("ha/device/powerhub_meter1/config"));
    }
}
