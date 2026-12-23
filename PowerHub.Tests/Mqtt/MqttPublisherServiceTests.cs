using PowerHub.Infrastructure.Mqtt;
using PowerHub.Tests.Fakes;

namespace PowerHub.Tests.Mqtt;

/// <summary>
/// The service that owns the broker connection, on its own thread, against a fake connection
/// and a fake clock. These tests assert what happens, and for waiting times that nothing
/// happens too early.
/// </summary>
public class MqttPublisherServiceTests
{
    private const string Status = "powerhub/status";

    /// <summary>
    /// A started service. Without Home Assistant discovery unless a test switches it on: these
    /// tests are about the connection, and count what is said on the status topic.
    /// </summary>
    private static async Task<MqttHarness> Started(Action<MqttOptions>? configure = null, Action<MqttHarness>? prepare = null)
    {
        var mqtt = new MqttHarness(options =>
        {
            options.DiscoveryEnabled = false;
            configure?.Invoke(options);
        });
        prepare?.Invoke(mqtt);
        await mqtt.Service.StartAsync(CancellationToken.None);
        return mqtt;
    }

    // --- connecting ---

    [Fact]
    public async Task The_hub_connects_with_its_last_will_and_says_online()
    {
        var mqtt = await Started();
        await mqtt.RunUntilAsync(() => mqtt.Connection.PublishedTo(Status).Length == 1, "online is published");

        var settings = Assert.Single(mqtt.Connection.Connects);
        Assert.Equal("mqtt.example.com", settings.Host);
        Assert.Equal(1883, settings.Port);
        Assert.Equal("powerhub", settings.ClientId);
        Assert.Equal(Status, settings.WillTopic);
        Assert.Equal("offline", settings.WillPayload);
        Assert.Equal(MqttQos.AtLeastOnce, settings.WillQos);
        Assert.True(settings.WillRetain);

        Assert.Equal(new PublishedMessage(Status, "online", MqttQos.AtLeastOnce, Retain: true), mqtt.Connection.Published[0]);
        Assert.Contains(mqtt.Log.Information, message => message == "Connected to the MQTT broker mqtt://mqtt.example.com:1883 (client id powerhub)");

        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Stopping_says_offline_and_disconnects()
    {
        var mqtt = await Started();
        await mqtt.RunUntilAsync(() => mqtt.Connection.PublishedTo(Status).Length == 1, "online is published");

        await mqtt.Service.StopAsync(CancellationToken.None);

        Assert.Equal(["online", "offline"], mqtt.Connection.Payloads(Status));
        Assert.Equal(new PublishedMessage(Status, "offline", MqttQos.AtLeastOnce, Retain: true), mqtt.Connection.Published[^1]);
        Assert.Equal(1, mqtt.Connection.Disconnects);
        Assert.False(mqtt.Connection.IsConnected);
    }

    [Fact]
    public async Task Stopping_without_a_connection_does_nothing_and_does_not_fail()
    {
        var mqtt = await Started(prepare: mqtt => mqtt.Connection.ConnectFailures = int.MaxValue);
        await mqtt.RunUntilAsync(() => mqtt.Connection.Connects.Count >= 2, "the hub tried twice");

        await mqtt.Service.StopAsync(CancellationToken.None);

        Assert.Empty(mqtt.Connection.Published);
        Assert.Equal(0, mqtt.Connection.Disconnects);
    }

    [Fact]
    public async Task A_reading_is_published_as_soon_as_it_is_there_not_at_the_next_tick()
    {
        var mqtt = await Started();
        await mqtt.RunUntilAsync(() => mqtt.Connection.PublishedTo("powerhub/meter1/availability").Length == 1, "the devices are reported");

        // The clock stands still from here on: only the wake-up can make the service publish.
        mqtt.Answer(1, (PowerHub.Domain.MeterQuantity.Voltage, 230.2));
        await Eventually.Holds(() => mqtt.Connection.PublishedTo("powerhub/meter1/state").Length == 1);

        Assert.Equal(["offline", "online"], mqtt.Connection.Payloads("powerhub/meter1/availability"));
        Assert.StartsWith("""{"voltage":230.2,""", mqtt.Connection.Payloads("powerhub/meter1/state")[0]);

        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task After_a_reconnect_the_devices_are_reported_again()
    {
        var mqtt = await Started();
        mqtt.Answer(1, (PowerHub.Domain.MeterQuantity.Voltage, 230.2));
        await mqtt.RunUntilAsync(() => mqtt.Connection.PublishedTo("powerhub/meter1/state").Length == 1, "the state is published");

        mqtt.Connection.SimulateConnectionLoss();
        mqtt.Connection.ClearPublished();

        // The meter keeps answering while the broker is away.
        await mqtt.RunUntilAsync(
            () =>
            {
                mqtt.Answer(1, (PowerHub.Domain.MeterQuantity.Voltage, 230.2));
                return mqtt.Connection.PublishedTo("powerhub/meter1/state").Length == 1;
            },
            "the state is published on the new connection");

        Assert.Equal(
            ["powerhub/status", "powerhub/meter1/availability", "powerhub/meter1/state", "powerhub/meter2/availability"],
            mqtt.Connection.PublishedTopics.Take(4));

        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    // --- Home Assistant ---

    [Fact]
    public async Task With_discovery_the_devices_are_announced_right_after_connecting()
    {
        var mqtt = await Started(options => options.DiscoveryEnabled = true);
        await mqtt.RunUntilAsync(() => mqtt.Connection.PublishedTo("powerhub/meter2/availability").Length == 1, "the devices are reported");

        Assert.Equal(
            [
                Status,
                "homeassistant/device/powerhub_meter1/config", Status, "powerhub/meter1/availability",
                "homeassistant/device/powerhub_meter2/config", Status, "powerhub/meter2/availability",
            ],
            mqtt.Connection.PublishedTopics);
        Assert.Contains(("homeassistant/status", MqttQos.AtLeastOnce), mqtt.Connection.Subscriptions);

        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Home_assistants_birth_message_reaches_the_session_and_the_devices_are_announced_again()
    {
        var mqtt = await Started(options => options.DiscoveryEnabled = true);
        await mqtt.RunUntilAsync(() => mqtt.Connection.PublishedTo("powerhub/meter2/availability").Length == 1, "the devices are reported");
        mqtt.Connection.ClearPublished();

        await mqtt.Connection.DeliverAsync("homeassistant/status", "online");
        await mqtt.RunUntilAsync(
            () => mqtt.Connection.PublishedTo("homeassistant/device/powerhub_meter2/config").Length == 1,
            "the devices are announced again");

        Assert.Single(mqtt.Connection.PublishedTo("homeassistant/device/powerhub_meter1/config"));
        Assert.Single(mqtt.Connection.Connects); // on the same connection

        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    // --- a broker that is not there ---

    [Fact]
    public async Task A_broker_that_is_down_is_tried_again_after_1_2_4_8_16_and_then_every_30_seconds()
    {
        var mqtt = await Started(prepare: mqtt => mqtt.Connection.ConnectFailures = 7);
        await mqtt.RunUntilAsync(() => mqtt.Connection.IsConnected, "the hub connects in the end", TimeSpan.FromMilliseconds(500));

        var times = mqtt.Connection.ConnectTimes;
        Assert.Equal(8, times.Count);

        double[] expected = [1, 2, 4, 8, 16, 30, 30];
        var waits = times.Zip(times.Skip(1), (earlier, later) => (later - earlier).TotalSeconds).ToArray();
        for (var index = 0; index < expected.Length; index++)
        {
            // Never earlier. Later only by as much as this test's own clock steps allow.
            Assert.InRange(waits[index], expected[index], expected[index] + 3);
        }

        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_broker_that_stays_away_is_reported_once_not_at_every_attempt()
    {
        var mqtt = await Started(prepare: mqtt =>
        {
            mqtt.Connection.ConnectFailures = 6;
            mqtt.Connection.ConnectFailure = "Connection refused";
        });
        await mqtt.RunUntilAsync(() => mqtt.Connection.IsConnected, "the hub connects in the end");

        var warning = Assert.Single(mqtt.Log.Warnings);
        Assert.Equal(
            "MQTT broker mqtt://mqtt.example.com:1883 (client id powerhub): Connection refused. The hub keeps trying",
            warning);
        Assert.Single(mqtt.Log.Information, message => message.StartsWith("Connected to the MQTT broker", StringComparison.Ordinal));

        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_lost_connection_is_made_again_and_the_hub_says_online_again()
    {
        var mqtt = await Started();
        await mqtt.RunUntilAsync(() => mqtt.Connection.PublishedTo(Status).Length == 1, "online is published");

        mqtt.Connection.SimulateConnectionLoss();
        await mqtt.RunUntilAsync(() => mqtt.Connection.PublishedTo(Status).Length == 2, "online is published again");

        Assert.Equal(2, mqtt.Connection.Connects.Count);
        Assert.Equal(["online", "online"], mqtt.Connection.Payloads(Status));
        Assert.Single(mqtt.Log.Warnings, message => message.StartsWith("Lost the connection to the MQTT broker", StringComparison.Ordinal));

        // Not before the first wait of the back-off is over.
        Assert.True(mqtt.Connection.ConnectTimes[1] - mqtt.Connection.ConnectTimes[0] >= TimeSpan.FromSeconds(1));

        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_message_the_broker_does_not_take_ends_the_connection_and_starts_a_new_one()
    {
        var mqtt = await Started(prepare: mqtt => mqtt.Connection.PublishFailures = 1);

        await mqtt.RunUntilAsync(() => mqtt.Connection.PublishedTo(Status).Length == 1, "online is published on a second connection");

        Assert.Equal(2, mqtt.Connection.Connects.Count);
        Assert.Equal(1, mqtt.Connection.Disconnects);

        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    // --- configured, but not usable ---

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Without_a_host_the_hub_says_so_once_and_runs_without_mqtt(string? host)
    {
        var mqtt = await Started(options => options.Host = host);
        await mqtt.RunUntilAsync(() => mqtt.Log.Warnings.Length > 0, "the warning is logged");

        mqtt.Time.Advance(TimeSpan.FromMinutes(10));
        await mqtt.Service.StopAsync(CancellationToken.None);

        var warning = Assert.Single(mqtt.Log.Entries).Message;
        Assert.Contains("MqttOptions__Host", warning);
        Assert.Contains("MqttOptions__Enabled=false", warning);
        Assert.Empty(mqtt.Connection.Connects);
    }

    [Fact]
    public async Task Switched_off_the_hub_does_not_connect_and_does_not_warn()
    {
        var mqtt = await Started(options => options.Enabled = false);
        await mqtt.RunUntilAsync(() => mqtt.Log.Entries.Count > 0, "the hub says that MQTT is off");

        mqtt.Time.Advance(TimeSpan.FromMinutes(10));
        await mqtt.Service.StopAsync(CancellationToken.None);

        Assert.Empty(mqtt.Connection.Connects);
        Assert.Empty(mqtt.Log.Warnings);
        Assert.Equal("MQTT is switched off (MqttOptions__Enabled=false)", Assert.Single(mqtt.Log.Information));
    }

    [Fact]
    public async Task A_ca_file_that_cannot_be_read_is_one_error_and_the_hub_runs_without_mqtt()
    {
        var mqtt = await Started(options =>
        {
            options.UseTls = true;
            options.CaCertificatePath = Path.Combine(Path.GetTempPath(), "powerhub-tests-no-such-file.pem");
        });
        await mqtt.RunUntilAsync(() => mqtt.Log.Errors.Length > 0, "the error is logged");

        mqtt.Time.Advance(TimeSpan.FromMinutes(10));
        await mqtt.Service.StopAsync(CancellationToken.None);

        var error = Assert.Single(mqtt.Log.Entries).Message;
        Assert.Contains("MqttOptions__CaCertificatePath", error);
        Assert.Contains("powerhub-tests-no-such-file.pem", error);
        Assert.EndsWith("The hub runs without MQTT", error);
        Assert.Empty(mqtt.Connection.Connects);
    }

    [Fact]
    public async Task A_ca_file_is_not_looked_at_without_tls()
    {
        var mqtt = await Started(options => options.CaCertificatePath = "no-such-file.pem");
        await mqtt.RunUntilAsync(() => mqtt.Connection.IsConnected, "the hub connects");

        Assert.Empty(mqtt.Log.Errors);

        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    // --- the password ---

    [Fact]
    public async Task A_password_sent_unencrypted_to_another_machine_is_warned_about_once()
    {
        var mqtt = await Started(options =>
        {
            options.Username = "hub";
            options.Password = "s3cret-pw";
        });
        await mqtt.RunUntilAsync(() => mqtt.Connection.IsConnected, "the hub connects");
        mqtt.Connection.SimulateConnectionLoss();
        await mqtt.RunUntilAsync(() => mqtt.Connection.Connects.Count == 2 && mqtt.Connection.IsConnected, "the hub connects again");

        Assert.Single(mqtt.Log.Warnings, message => message.Contains("sent unencrypted to 'mqtt.example.com'"));

        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Skipping_the_certificate_check_is_warned_about()
    {
        var mqtt = await Started(options =>
        {
            options.UseTls = true;
            options.AllowUntrustedCertificates = true;
        });
        await mqtt.RunUntilAsync(() => mqtt.Connection.IsConnected, "the hub connects");

        Assert.Single(mqtt.Log.Warnings, message => message.Contains("MqttOptions__AllowUntrustedCertificates"));
        Assert.True(mqtt.Connection.Connects[0].AllowUntrustedCertificates);

        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task No_log_message_contains_the_password()
    {
        const string password = "s3cret-pw-that-must-not-leak";

        var mqtt = await Started(
            options =>
            {
                options.Username = "hub";
                options.Password = password;
            },
            mqtt =>
            {
                mqtt.Connection.ConnectFailures = 2;
                mqtt.Connection.PublishFailures = 1;
            });

        // Failed connects, a connect, a failed publish, another connect, a lost connection, a stop.
        await mqtt.RunUntilAsync(() => mqtt.Connection.PublishedTo(Status).Length == 1, "online is published");
        mqtt.Connection.SimulateConnectionLoss();
        await mqtt.RunUntilAsync(() => mqtt.Connection.PublishedTo(Status).Length == 2, "online is published again");
        await mqtt.Service.StopAsync(CancellationToken.None);

        Assert.Equal(password, mqtt.Connection.Connects[0].Password); // it is used
        Assert.NotEmpty(mqtt.Log.Entries);
        Assert.All(mqtt.Log.Entries, entry =>
        {
            Assert.DoesNotContain(password, entry.Message);
            Assert.DoesNotContain(password, entry.Exception?.ToString() ?? string.Empty);
        });
    }
}
