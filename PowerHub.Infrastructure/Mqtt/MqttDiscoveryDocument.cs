using System.Text;
using System.Text.Json;
using PowerHub.Application.Board;

namespace PowerHub.Infrastructure.Mqtt;

/// <summary>The hub as it names itself as the origin of a discovery message.</summary>
/// <param name="Name">"PowerHub".</param>
/// <param name="Version">The hub's version.</param>
/// <param name="Url">Where a user finds help.</param>
internal sealed record HubInfo(string Name, string Version, string Url)
{
    public const string ProjectUrl = "https://github.com/thomasgodon/PowerHub";
}

/// <summary>
/// Everything a device's discovery message is built from. The session sends the message when
/// this differs from what it last sent for the device, which covers "first time", "the serial
/// number became known" and "the meter was replaced" with one rule.
/// </summary>
/// <param name="Info">Name, manufacturer, model and offered quantities; never changes while the hub runs.</param>
/// <param name="SerialNumber">Left out of the message until it is known.</param>
/// <param name="FirmwareVersion">The meter's own software version; left out until it is known.</param>
internal sealed record DiscoveryInput(MeterInfo Info, string? SerialNumber, string? FirmwareVersion)
{
    public static DiscoveryInput From(MeterState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new DiscoveryInput(state.Meter, state.Identity.SerialNumber, state.Identity.FirmwareVersion);
    }
}

/// <summary>
/// A device's Home Assistant discovery message (device-based discovery: one message announces
/// the device and all its entities), as a pure function.
/// <para>
/// Rules that keep an installation stable: the device id and the unique ids hold the topic
/// prefix and the device's key, <b>never a serial number</b>, so replacing a meter keeps the
/// device, its entities and their history. The hub <b>never sets an entity id</b>: Home
/// Assistant derives it and the user may rename it. An entity's key is its key in the state
/// document.
/// </para>
/// </summary>
internal static class MqttDiscoveryDocument
{
    public static string Build(DiscoveryInput input, MqttTopics topics, HubInfo hub)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(topics);
        ArgumentNullException.ThrowIfNull(hub);

        var key = input.Info.Key;
        var deviceId = topics.DeviceId(key);

        using var buffer = new MemoryStream(capacity: 4096);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();

            writer.WriteStartObject("dev");
            writer.WriteStartArray("ids");
            writer.WriteStringValue(deviceId);
            writer.WriteEndArray();
            writer.WriteString("name", input.Info.Name);
            writer.WriteString("mf", input.Info.Manufacturer);
            writer.WriteString("mdl", input.Info.Model);
            if (!string.IsNullOrWhiteSpace(input.SerialNumber))
            {
                writer.WriteString("sn", input.SerialNumber);
            }

            if (!string.IsNullOrWhiteSpace(input.FirmwareVersion))
            {
                writer.WriteString("sw", input.FirmwareVersion);
            }

            writer.WriteEndObject();

            writer.WriteStartObject("o");
            writer.WriteString("name", hub.Name);
            writer.WriteString("sw", hub.Version);
            writer.WriteString("url", hub.Url);
            writer.WriteEndObject();

            // Available when the hub is connected and the device delivers values: both.
            writer.WriteStartArray("availability");
            WriteAvailability(writer, topics.Status);
            WriteAvailability(writer, topics.Availability(key));
            writer.WriteEndArray();
            writer.WriteString("availability_mode", "all");

            writer.WriteString("state_topic", topics.State(key));

            writer.WriteStartObject("cmps");
            foreach (var entry in MqttQuantityCatalogue.For(input.Info.Quantities))
            {
                writer.WriteStartObject(entry.Key);
                writer.WriteString("p", "sensor");
                writer.WriteString("unique_id", $"{deviceId}_{entry.Key}");
                writer.WriteString("name", entry.Name);
                if (entry.Unit is { } unit)
                {
                    writer.WriteString("unit_of_measurement", unit);
                }

                writer.WriteString("device_class", entry.DeviceClass);
                writer.WriteString("state_class", entry.StateClass);
                writer.WriteString("value_template", $"{{{{ value_json.{entry.Key} }}}}");
                if (!entry.EnabledByDefault)
                {
                    writer.WriteBoolean("enabled_by_default", false);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static void WriteAvailability(Utf8JsonWriter writer, string topic)
    {
        writer.WriteStartObject();
        writer.WriteString("topic", topic);
        writer.WriteEndObject();
    }
}
