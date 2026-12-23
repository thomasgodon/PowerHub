using PowerHub.Application.Outputs;
using PowerHub.Domain;
using PowerHub.Tests.Fakes;

namespace PowerHub.Tests.Mqtt;

/// <summary>The MQTT output as a poll loop sees it: something that takes a note and returns.</summary>
public class MqttOutputTests
{
    [Fact]
    public void Every_configured_device_is_known_before_it_answered()
    {
        var mqtt = new MqttHarness(meters: 3, pollInterval: TimeSpan.FromSeconds(5));

        Assert.Equal(["meter1", "meter2", "meter3"], mqtt.Output.Devices.Select(device => device.Info.Key.Value));
        Assert.All(mqtt.Output.Devices, device => Assert.Equal(TimeSpan.FromSeconds(5), device.PollInterval));

        var snapshot = mqtt.Output.Latest(MqttHarness.Key(2));
        Assert.Null(snapshot.State.Reading);
        Assert.Null(snapshot.ReadingReceivedAt);
    }

    [Fact]
    public void A_change_on_the_board_is_noted_without_a_connection()
    {
        var mqtt = new MqttHarness();

        mqtt.Answer(1, (MeterQuantity.Voltage, 230.2));

        var snapshot = mqtt.Output.Latest(MqttHarness.Key(1));
        Assert.Equal(230.2, snapshot.State.Reading![MeterQuantity.Voltage]);
        Assert.Equal(MqttHarness.Start, snapshot.ReadingReceivedAt);
        Assert.Empty(mqtt.Connection.Connects);
    }

    [Fact]
    public void Only_the_newest_state_of_a_device_is_kept()
    {
        var mqtt = new MqttHarness();

        for (var volts = 220; volts <= 240; volts++)
        {
            mqtt.Time.Advance(TimeSpan.FromSeconds(1));
            mqtt.Answer(1, (MeterQuantity.Voltage, volts));
        }

        var snapshot = mqtt.Output.Latest(MqttHarness.Key(1));
        Assert.Equal(240d, snapshot.State.Reading![MeterQuantity.Voltage]);
        Assert.Equal(MqttHarness.Start.AddSeconds(21), snapshot.ReadingReceivedAt);
        Assert.Null(mqtt.Output.Latest(MqttHarness.Key(2)).State.Reading);
    }

    [Fact]
    public void A_change_without_a_new_reading_keeps_the_time_the_reading_arrived()
    {
        var mqtt = new MqttHarness();
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));

        // The meter misses a round: the board keeps the reading and adds a problem.
        mqtt.Time.Advance(TimeSpan.FromSeconds(4));
        mqtt.Board.Update(MqttHarness.Key(1), state => state with { Problem = "no answer" });

        var snapshot = mqtt.Output.Latest(MqttHarness.Key(1));
        Assert.Equal("no answer", snapshot.State.Problem);
        Assert.Equal(MqttHarness.Start, snapshot.ReadingReceivedAt);
    }

    [Fact]
    public async Task A_broker_that_stalls_does_not_delay_a_poll()
    {
        var mqtt = new MqttHarness();
        mqtt.Connection.Stall = new TaskCompletionSource();

        await mqtt.Service.StartAsync(CancellationToken.None);
        await mqtt.RunUntilAsync(() => mqtt.Connection.IsConnected, "the hub connects");

        // The service now hangs in its first publish. A poll loop is not held up by that: its
        // call returns before this line is over, on this thread.
        for (var round = 0; round < 1000; round++)
        {
            mqtt.Answer(1, (MeterQuantity.Voltage, round));
            mqtt.Answer(2, (MeterQuantity.Voltage, round));
        }

        Assert.Equal(999d, mqtt.Output.Latest(MqttHarness.Key(1)).State.Reading![MeterQuantity.Voltage]);
        Assert.Empty(mqtt.Connection.Published);

        mqtt.Connection.Stall.SetResult();
        await mqtt.Service.StopAsync(CancellationToken.None);
    }

    // --- what the output says about itself ---

    [Fact]
    public async Task The_status_follows_the_options_and_the_connection()
    {
        var mqtt = new MqttHarness();
        IOutputStatus status = mqtt.Output;

        Assert.Equal("MQTT", status.Name);
        Assert.True(status.Enabled);
        Assert.True(status.Active);
        Assert.False(status.Connected);

        await mqtt.StartSessionAsync();

        Assert.True(status.Connected);
    }

    [Fact]
    public void Without_a_host_the_output_is_enabled_but_not_active()
    {
        var mqtt = new MqttHarness(options => options.Host = "");
        IOutputStatus status = mqtt.Output;

        Assert.True(status.Enabled);
        Assert.False(status.Active);
        Assert.False(status.Connected);

        // And it keeps no notes: nobody will ever read them.
        mqtt.Answer(1, (MeterQuantity.Voltage, 230));
        Assert.Null(mqtt.Output.Latest(MqttHarness.Key(1)).State.Reading);
    }

    [Fact]
    public void Switched_off_the_output_is_neither_enabled_nor_active()
    {
        var mqtt = new MqttHarness(options => options.Enabled = false);
        IOutputStatus status = mqtt.Output;

        Assert.False(status.Enabled);
        Assert.False(status.Active);
        Assert.False(status.Connected);
    }
}
