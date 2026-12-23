using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace PowerHub.Application.Dashboard;

/// <summary>
/// A snapshot as the JSON the page gets: camelCase names, durations as seconds, moments as UTC
/// in ISO 8601, unknown as <c>null</c>. Written by hand, so that what the page reads is decided
/// here and not by how a type happens to be declared.
/// </summary>
internal static class HubSnapshotJson
{
    // The text ends up in JSON over HTTP and is inserted by the page as text, never as markup;
    // only what JSON requires is escaped, so that a name stays readable in /api/snapshot.
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Serialize(HubSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        using var buffer = new MemoryStream(capacity: 4096);
        using (var writer = new Utf8JsonWriter(buffer, Options))
        {
            writer.WriteStartObject();
            writer.WriteString("hubVersion", snapshot.HubVersion);
            writer.WriteString("generatedAt", Moment(snapshot.GeneratedAt));

            writer.WriteStartArray("outputs");
            foreach (var output in snapshot.Outputs)
            {
                writer.WriteStartObject();
                writer.WriteString("name", output.Name);
                writer.WriteBoolean("enabled", output.Enabled);
                writer.WriteBoolean("active", output.Active);
                writer.WriteBoolean("connected", output.Connected);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WriteStartArray("lines");
            foreach (var line in snapshot.Lines)
            {
                Write(writer, line);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static void Write(Utf8JsonWriter writer, LineSnapshot line)
    {
        writer.WriteStartObject();
        writer.WriteString("name", line.Name);
        writer.WriteString("endpoint", line.Endpoint);
        writer.WriteBoolean("connected", line.Connected);
        writer.WriteNumber("pollInterval", Seconds(line.PollInterval));
        WriteNumberOrNull(writer, "lastRoundDuration", line.LastRoundDuration is { } duration ? Seconds(duration) : null);
        writer.WriteString("problem", line.Problem);

        writer.WriteStartArray("devices");
        foreach (var device in line.Devices)
        {
            Write(writer, device);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter writer, DeviceSnapshot device)
    {
        writer.WriteStartObject();
        writer.WriteString("key", device.Key);
        writer.WriteString("name", device.Name);
        writer.WriteString("type", device.Type);
        writer.WriteString("manufacturer", device.Manufacturer);
        writer.WriteString("model", device.Model);
        writer.WriteNumber("unitId", device.UnitId);
        writer.WriteBoolean("available", device.Available);
        writer.WriteString("lastAnswered", device.LastAnswered is { } answered ? Moment(answered) : null);
        writer.WriteString("problem", device.Problem);
        writer.WriteString("serialNumber", device.SerialNumber);
        writer.WriteString("firmware", device.Firmware);

        writer.WriteStartArray("values");
        foreach (var value in device.Values)
        {
            writer.WriteStartObject();
            writer.WriteString("key", value.Key);
            writer.WriteString("name", value.Name);
            writer.WriteString("unit", value.Unit);
            WriteNumberOrNull(writer, "value", value.Value);
            writer.WriteNumber("decimals", value.Decimals);
            writer.WriteBoolean("primary", value.Primary);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteNumberOrNull(Utf8JsonWriter writer, string name, double? value)
    {
        // JSON has no NaN and no infinity; a number that is none is unknown.
        if (value is { } number && double.IsFinite(number))
        {
            writer.WriteNumber(name, number);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    /// <summary>Milliseconds are as fine as a duration on a serial line means anything.</summary>
    private static double Seconds(double seconds) => Math.Round(seconds, 3, MidpointRounding.AwayFromZero);

    private static string Moment(DateTimeOffset moment)
        => moment.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
