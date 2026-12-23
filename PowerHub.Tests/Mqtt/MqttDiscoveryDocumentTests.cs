using System.Text.Json;
using System.Text.Json.Nodes;
using PowerHub.Application.Board;
using PowerHub.Domain;
using PowerHub.Infrastructure.Meters.Eastron;
using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Mqtt;

/// <summary>
/// The Home Assistant discovery message of a device. The messages are written out in full: they
/// are what an installation's devices, entities and their history hang on.
/// </summary>
public class MqttDiscoveryDocumentTests
{
    private static readonly HubInfo Hub = new("PowerHub", "1.2.3", "https://github.com/thomasgodon/PowerHub");
    private static readonly MqttTopics Topics = new(new MqttOptions());

    /// <summary>A meter type with three values: one with a unit, one without, one that is disabled by default.</summary>
    private static MeterInfo Small(string name = "Meter 1") => new(
        MeterKey.Parse("meter1"),
        name,
        "SMALL",
        UnitId: 1,
        Line: "line1",
        Manufacturer: "Example Meters",
        Model: "EM-1",
        Quantities: [MeterQuantity.ImportReactiveEnergy, MeterQuantity.PowerFactor, MeterQuantity.Voltage]);

    private static MeterInfo Sdm120m()
    {
        var driver = new Sdm120mDriver();
        return new MeterInfo(MeterKey.Parse("meter1"), "Meter 1", driver.Type, 1, "line1", driver.Manufacturer, driver.Model, driver.Quantities);
    }

    private static JsonNode Parse(string json) => JsonNode.Parse(json)!;

    private static void AssertSameJson(string expected, string actual)
        => Assert.True(JsonNode.DeepEquals(Parse(expected), Parse(actual)), $"Expected:\n{expected}\n\nActual:\n{actual}");

    [Fact]
    public void The_message_of_a_device_whose_identity_is_not_known_yet()
    {
        var json = MqttDiscoveryDocument.Build(new DiscoveryInput(Small(), null, null), Topics, Hub);

        AssertSameJson(
            """
            {
              "dev": { "ids": ["powerhub_meter1"], "name": "Meter 1", "mf": "Example Meters", "mdl": "EM-1" },
              "o": { "name": "PowerHub", "sw": "1.2.3", "url": "https://github.com/thomasgodon/PowerHub" },
              "availability": [ { "topic": "powerhub/status" }, { "topic": "powerhub/meter1/availability" } ],
              "availability_mode": "all",
              "state_topic": "powerhub/meter1/state",
              "cmps": {
                "voltage": {
                  "p": "sensor",
                  "unique_id": "powerhub_meter1_voltage",
                  "name": "Voltage",
                  "unit_of_measurement": "V",
                  "device_class": "voltage",
                  "state_class": "measurement",
                  "value_template": "{{ value_json.voltage }}"
                },
                "power_factor": {
                  "p": "sensor",
                  "unique_id": "powerhub_meter1_power_factor",
                  "name": "Power factor",
                  "device_class": "power_factor",
                  "state_class": "measurement",
                  "value_template": "{{ value_json.power_factor }}"
                },
                "import_reactive_energy": {
                  "p": "sensor",
                  "unique_id": "powerhub_meter1_import_reactive_energy",
                  "name": "Reactive energy import",
                  "unit_of_measurement": "varh",
                  "device_class": "reactive_energy",
                  "state_class": "total_increasing",
                  "value_template": "{{ value_json.import_reactive_energy }}",
                  "enabled_by_default": false
                }
              }
            }
            """,
            json);
    }

    [Fact]
    public void The_message_as_text_is_compact_and_in_a_fixed_order()
    {
        var info = Small() with { Quantities = [MeterQuantity.Voltage] };

        var json = MqttDiscoveryDocument.Build(new DiscoveryInput(info, "12345678", "010A"), Topics, Hub);

        // One line in the message; broken here only to be readable.
        const string expected = """
            {"dev":{"ids":["powerhub_meter1"],"name":"Meter 1","mf":"Example Meters","mdl":"EM-1","sn":"12345678","sw":"010A"},
            "o":{"name":"PowerHub","sw":"1.2.3","url":"https://github.com/thomasgodon/PowerHub"},
            "availability":[{"topic":"powerhub/status"},{"topic":"powerhub/meter1/availability"}],
            "availability_mode":"all",
            "state_topic":"powerhub/meter1/state",
            "cmps":{"voltage":{"p":"sensor","unique_id":"powerhub_meter1_voltage","name":"Voltage",
            "unit_of_measurement":"V","device_class":"voltage","state_class":"measurement",
            "value_template":"{{ value_json.voltage }}"}}}
            """;

        Assert.Equal(expected.ReplaceLineEndings(string.Empty), json);
    }

    [Fact]
    public void Serial_number_and_firmware_are_in_the_device_information_once_they_are_known()
    {
        var unknown = Parse(MqttDiscoveryDocument.Build(new DiscoveryInput(Small(), null, null), Topics, Hub));
        var known = Parse(MqttDiscoveryDocument.Build(new DiscoveryInput(Small(), "12345678", "010A"), Topics, Hub));
        var serialOnly = Parse(MqttDiscoveryDocument.Build(new DiscoveryInput(Small(), "12345678", " "), Topics, Hub));

        Assert.Null(unknown["dev"]!["sn"]);
        Assert.Null(unknown["dev"]!["sw"]);
        Assert.Equal("12345678", known["dev"]!["sn"]!.GetValue<string>());
        Assert.Equal("010A", known["dev"]!["sw"]!.GetValue<string>());
        Assert.Equal("12345678", serialOnly["dev"]!["sn"]!.GetValue<string>());
        Assert.Null(serialOnly["dev"]!["sw"]);

        // Nothing else differs: the same device, the same entities.
        known["dev"]!.AsObject().Remove("sn");
        known["dev"]!.AsObject().Remove("sw");
        Assert.True(JsonNode.DeepEquals(unknown, known));
    }

    [Fact]
    public void The_ids_hold_the_prefix_and_the_key_and_never_the_serial_number()
    {
        var json = MqttDiscoveryDocument.Build(new DiscoveryInput(Sdm120m(), "98765432", "010A"), Topics, Hub);
        var message = Parse(json);

        Assert.Equal(["powerhub_meter1"], message["dev"]!["ids"]!.AsArray().Select(id => id!.GetValue<string>()));
        Assert.All(message["cmps"]!.AsObject(), component =>
        {
            var uniqueId = component.Value!["unique_id"]!.GetValue<string>();
            Assert.Equal($"powerhub_meter1_{component.Key}", uniqueId);
            Assert.DoesNotContain("98765432", uniqueId);
        });

        // The serial number is in the message exactly once: as device information.
        Assert.Equal(1, json.Split("98765432").Length - 1);
    }

    [Fact]
    public void The_hub_never_sets_an_entity_id()
    {
        var json = MqttDiscoveryDocument.Build(new DiscoveryInput(Sdm120m(), "98765432", "010A"), Topics, Hub);

        Assert.DoesNotContain("entity_id", json);
        Assert.DoesNotContain("object_id", json);
        Assert.DoesNotContain("obj_id", json);
        Assert.DoesNotContain("default_entity_id", json);
    }

    [Fact]
    public void An_sdm120m_announces_exactly_its_quantities_with_the_keys_of_its_state_document()
    {
        var info = Sdm120m();
        var message = Parse(MqttDiscoveryDocument.Build(new DiscoveryInput(info, null, null), Topics, Hub));
        var components = message["cmps"]!.AsObject();

        var reading = new MeterReading(info.Key, DateTimeOffset.UnixEpoch, info.Quantities.Select(quantity => KeyValuePair.Create(quantity, (double?)1)));
        using var state = JsonDocument.Parse(MqttStateDocument.Build(MqttQuantityCatalogue.For(info.Quantities), reading));

        Assert.Equal(21, components.Count);
        Assert.Equal(state.RootElement.EnumerateObject().Select(property => property.Name), components.Select(component => component.Key));

        Assert.All(components, component =>
        {
            Assert.Equal("sensor", component.Value!["p"]!.GetValue<string>());
            Assert.Equal($"{{{{ value_json.{component.Key} }}}}", component.Value["value_template"]!.GetValue<string>());
        });

        Assert.Equal("Eastron", message["dev"]!["mf"]!.GetValue<string>());
        Assert.Equal(info.Model, message["dev"]!["mdl"]!.GetValue<string>());
    }

    [Fact]
    public void Seven_entities_are_enabled_and_the_others_are_offered_disabled()
    {
        var message = Parse(MqttDiscoveryDocument.Build(new DiscoveryInput(Sdm120m(), null, null), Topics, Hub));
        var components = message["cmps"]!.AsObject();

        // Enabled is Home Assistant's default: only "disabled" is written.
        var enabled = components.Where(component => component.Value!["enabled_by_default"] is null).Select(component => component.Key);
        var disabled = components.Where(component => component.Value!["enabled_by_default"] is not null).ToArray();

        Assert.Equal(
            ["voltage", "current", "active_power", "power_factor", "frequency", "import_active_energy", "export_active_energy"],
            enabled);
        Assert.Equal(14, disabled.Length);
        Assert.All(disabled, component => Assert.False(component.Value!["enabled_by_default"]!.GetValue<bool>()));
    }

    [Fact]
    public void The_two_totals_can_go_down_and_are_not_declared_as_always_increasing()
    {
        var message = Parse(MqttDiscoveryDocument.Build(new DiscoveryInput(Sdm120m(), null, null), Topics, Hub));
        var components = message["cmps"]!.AsObject();

        Assert.Equal("total", components["total_active_energy"]!["state_class"]!.GetValue<string>());
        Assert.Equal("total", components["total_reactive_energy"]!["state_class"]!.GetValue<string>());
        Assert.Equal("total_increasing", components["import_active_energy"]!["state_class"]!.GetValue<string>());
        Assert.Equal("total_increasing", components["export_active_energy"]!["state_class"]!.GetValue<string>());
    }

    [Fact]
    public void A_value_without_a_unit_is_announced_without_one()
    {
        var message = Parse(MqttDiscoveryDocument.Build(new DiscoveryInput(Sdm120m(), null, null), Topics, Hub));

        Assert.Null(message["cmps"]!["power_factor"]!["unit_of_measurement"]);
        Assert.Equal("kWh", message["cmps"]!["import_active_energy"]!["unit_of_measurement"]!.GetValue<string>());
        Assert.Equal("varh", message["cmps"]!["import_reactive_energy"]!["unit_of_measurement"]!.GetValue<string>());
    }

    [Fact]
    public void Another_prefix_changes_the_topics_and_the_ids()
    {
        var topics = new MqttTopics(new MqttOptions { TopicPrefix = "garage" });

        var message = Parse(MqttDiscoveryDocument.Build(new DiscoveryInput(Small(), null, null), topics, Hub));

        Assert.Equal("garage_meter1", message["dev"]!["ids"]![0]!.GetValue<string>());
        Assert.Equal("garage/meter1/state", message["state_topic"]!.GetValue<string>());
        Assert.Equal(
            ["garage/status", "garage/meter1/availability"],
            message["availability"]!.AsArray().Select(entry => entry!["topic"]!.GetValue<string>()));
        Assert.Equal("garage_meter1_voltage", message["cmps"]!["voltage"]!["unique_id"]!.GetValue<string>());
    }

    [Fact]
    public void A_name_with_characters_of_its_own_is_written_as_it_is()
    {
        var json = MqttDiscoveryDocument.Build(new DiscoveryInput(Small("Café \"A\" <1> & más"), null, null), Topics, Hub);

        Assert.Equal("Café \"A\" <1> & más", Parse(json)["dev"]!["name"]!.GetValue<string>());
        Assert.Contains("Café \\\"A\\\" <1> & más", json); // only what JSON requires is escaped: a person reads these messages
    }

    [Fact]
    public void The_same_input_gives_the_same_text()
    {
        var first = MqttDiscoveryDocument.Build(new DiscoveryInput(Sdm120m(), "1", "2"), Topics, Hub);
        var second = MqttDiscoveryDocument.Build(new DiscoveryInput(Sdm120m(), "1", "2"), Topics, Hub);

        Assert.Equal(first, second);
    }
}
