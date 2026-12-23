using System.Text.Json;
using PowerHub.Application.Dashboard;
using PowerHub.Domain;
using PowerHub.Infrastructure.Meters.Eastron;
using PowerHub.Infrastructure.Mqtt;
using PowerHub.Tests.Fakes;

namespace PowerHub.Tests.Dashboard;

/// <summary>The dashboard's snapshot, built from the board.</summary>
public class HubSnapshotBuilderTests
{
    [Fact]
    public void A_hub_without_lines_has_a_snapshot_without_lines()
    {
        var rig = new DashboardRig();

        var snapshot = rig.Snapshot();

        Assert.Equal("1.2.3", snapshot.HubVersion);
        Assert.Equal(DashboardRig.Start, snapshot.GeneratedAt);
        Assert.Empty(snapshot.Lines);
        Assert.Equal(new OutputSnapshot("MQTT", Enabled: true, Active: true, Connected: true), Assert.Single(snapshot.Outputs));
    }

    [Fact]
    public void Every_configured_line_and_device_is_there_before_any_meter_answered()
    {
        var rig = new DashboardRig(2, 1);

        var snapshot = rig.Snapshot();

        Assert.Equal(["line1", "line2"], snapshot.Lines.Select(line => line.Name));
        Assert.Equal(["meter1", "meter2"], snapshot.Lines[0].Devices.Select(device => device.Key));
        Assert.Equal(["meter3"], snapshot.Lines[1].Devices.Select(device => device.Key));

        var line = snapshot.Lines[0];
        Assert.Equal("gateway1.example.lan:502", line.Endpoint);
        Assert.False(line.Connected);
        Assert.Equal(1.0, line.PollInterval);
        Assert.Null(line.LastRoundDuration);
        Assert.Null(line.Problem);

        var device = line.Devices[1];
        Assert.Equal("Meter 2", device.Name);
        Assert.Equal("SDM120M", device.Type);
        Assert.Equal("Eastron", device.Manufacturer);
        Assert.Equal(new Sdm120mDriver().Model, device.Model);
        Assert.Equal(2, device.UnitId);
        Assert.False(device.Available);
        Assert.Null(device.LastAnswered);
        Assert.Null(device.Problem);
        Assert.Null(device.SerialNumber);
        Assert.Null(device.Firmware);

        // Every value of the type is listed, and none is known. Not one of them is zero.
        Assert.Equal(21, device.Values.Count);
        Assert.All(device.Values, value => Assert.Null(value.Value));
    }

    [Fact]
    public void A_reading_is_in_the_next_snapshot_rounded_as_its_unit_is()
    {
        var rig = new DashboardRig(1);
        rig.Time.Advance(TimeSpan.FromSeconds(3));

        rig.Answer(
            1,
            (MeterQuantity.Voltage, 230.2000122),
            (MeterQuantity.Current, 1.8749),
            (MeterQuantity.ActivePower, 412.4),
            (MeterQuantity.PowerFactor, 0.95749),
            (MeterQuantity.ImportActiveEnergy, 1284.3374));

        var device = rig.Snapshot().Lines[0].Devices[0];
        var values = device.Values.ToDictionary(value => value.Key);

        Assert.True(device.Available);
        Assert.Equal(DashboardRig.Start.AddSeconds(3), device.LastAnswered);
        Assert.Equal(new ValueSnapshot("voltage", "Voltage", "V", 230.2, Decimals: 1, Primary: true), values["voltage"]);
        Assert.Equal(new ValueSnapshot("current", "Current", "A", 1.87, Decimals: 2, Primary: true), values["current"]);
        Assert.Equal(new ValueSnapshot("active_power", "Power", "W", 412, Decimals: 0, Primary: true), values["active_power"]);
        Assert.Equal(new ValueSnapshot("power_factor", "Power factor", null, 0.957, Decimals: 3, Primary: false), values["power_factor"]);
        Assert.Equal(new ValueSnapshot("import_active_energy", "Energy import", "kWh", 1284.337, Decimals: 3, Primary: true), values["import_active_energy"]);
    }

    [Fact]
    public void The_values_come_in_catalogue_order_and_five_of_them_are_primary()
    {
        var rig = new DashboardRig(1);

        var values = rig.Snapshot().Lines[0].Devices[0].Values;

        Assert.Equal(
            MqttQuantityCatalogue.For(new Sdm120mDriver().Quantities).Select(entry => entry.Key),
            values.Select(value => value.Key));
        Assert.Equal(
            ["voltage", "current", "active_power", "import_active_energy", "export_active_energy"],
            values.Where(value => value.Primary).Select(value => value.Key));
    }

    [Fact]
    public void A_value_the_hub_does_not_know_is_null_and_a_real_zero_is_zero()
    {
        var rig = new DashboardRig(1);

        rig.Answer(1, (MeterQuantity.Voltage, 230.2), (MeterQuantity.ActivePower, 0), (MeterQuantity.Current, double.NaN));

        var values = rig.Snapshot().Lines[0].Devices[0].Values.ToDictionary(value => value.Key, value => value.Value);
        Assert.Equal(230.2, values["voltage"]);
        Assert.Equal(0, values["active_power"]);
        Assert.Null(values["current"]);
        Assert.Null(values["import_active_energy"]);
    }

    [Fact]
    public void An_unavailable_device_keeps_its_last_values_and_says_why()
    {
        var rig = new DashboardRig(1);
        rig.Answer(1, (MeterQuantity.Voltage, 230.2));
        rig.Time.Advance(TimeSpan.FromSeconds(30));

        rig.Board.Update(DashboardRig.Key(1), state => state with { Available = false, Problem = "no answer" });

        var device = rig.Snapshot().Lines[0].Devices[0];
        Assert.False(device.Available);
        Assert.Equal("no answer", device.Problem);
        Assert.Equal(DashboardRig.Start, device.LastAnswered);
        Assert.Equal(230.2, device.Values.Single(value => value.Key == "voltage").Value);
    }

    [Fact]
    public void A_devices_identity_is_shown_once_it_is_known()
    {
        var rig = new DashboardRig(1);

        rig.Board.Update(DashboardRig.Key(1), state => state with { Identity = new MeterIdentity("12345678", "0020", "010A") });

        var device = rig.Snapshot().Lines[0].Devices[0];
        Assert.Equal("12345678", device.SerialNumber);
        Assert.Equal("010A", device.Firmware);
    }

    [Fact]
    public void A_line_that_is_down_says_so_and_a_line_that_works_says_how_long_a_round_takes()
    {
        var rig = new DashboardRig(1, 1);

        rig.Board.UpdateLine("line1", state => state with { Connected = false, Problem = "connection refused" });
        rig.Board.UpdateLine("line2", state => state with { Connected = true, LastRoundDuration = TimeSpan.FromMilliseconds(412) });

        var snapshot = rig.Snapshot();
        Assert.False(snapshot.Lines[0].Connected);
        Assert.Equal("connection refused", snapshot.Lines[0].Problem);
        Assert.True(snapshot.Lines[1].Connected);
        Assert.Null(snapshot.Lines[1].Problem);
        Assert.Equal(0.412, snapshot.Lines[1].LastRoundDuration);
    }

    [Theory]
    [InlineData(false, false, false)] // switched off
    [InlineData(true, false, false)]  // on, without a broker
    [InlineData(true, true, false)]   // connecting
    [InlineData(true, true, true)]    // connected
    public void An_output_is_shown_in_each_of_its_states(bool enabled, bool active, bool connected)
    {
        var rig = new DashboardRig(1);
        rig.Mqtt.Enabled = enabled;
        rig.Mqtt.Active = active;
        rig.Mqtt.Connected = connected;

        Assert.Equal(new OutputSnapshot("MQTT", enabled, active, connected), Assert.Single(rig.Snapshot().Outputs));
    }

    [Fact]
    public void A_hub_without_an_output_has_none()
    {
        var rig = new DashboardRig(1);
        rig.Outputs.Clear();

        Assert.Empty(rig.Snapshot().Outputs);
    }

    [Fact]
    public void The_page_and_mqtt_show_the_same_key_and_the_same_number_for_the_same_thing()
    {
        var rig = new DashboardRig(1);
        var quantities = new Sdm120mDriver().Quantities;

        // Awkward numbers: each one sits on or next to a rounding boundary of some unit.
        var state = rig.Answer(1, [.. quantities.Select((quantity, index) => (quantity, (double?)(1.0049999 + (index * 37.4505))))]);

        using var page = JsonDocument.Parse(HubSnapshotJson.Serialize(rig.Snapshot()));
        using var mqtt = JsonDocument.Parse(MqttStateDocument.Build(MqttQuantityCatalogue.For(quantities), state.Reading));

        var onThePage = page.RootElement.GetProperty("lines")[0].GetProperty("devices")[0].GetProperty("values")
            .EnumerateArray()
            .Select(value => (Key: value.GetProperty("key").GetString(), Number: value.GetProperty("value").GetRawText()))
            .ToArray();
        var onMqtt = mqtt.RootElement.EnumerateObject()
            .Select(property => (Key: (string?)property.Name, Number: property.Value.GetRawText()))
            .ToArray();

        Assert.Equal(21, onMqtt.Length);
        Assert.Equal(onMqtt, onThePage);

        // And the same unit and name as Home Assistant is told.
        var entries = MqttQuantityCatalogue.For(quantities);
        var values = rig.Snapshot().Lines[0].Devices[0].Values;
        Assert.Equal(entries.Select(entry => (entry.Key, entry.Name, entry.Unit)), values.Select(value => (value.Key, value.Name, value.Unit)));
    }
}
