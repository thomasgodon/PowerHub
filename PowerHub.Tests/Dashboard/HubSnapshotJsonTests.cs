using System.Text.Json;
using PowerHub.Application.Dashboard;

namespace PowerHub.Tests.Dashboard;

/// <summary>The snapshot as the JSON the page gets.</summary>
public class HubSnapshotJsonTests
{
    private static readonly DateTimeOffset Moment = new(2026, 12, 23, 10, 15, 30, TimeSpan.Zero);

    private static HubSnapshot Snapshot(DeviceSnapshot device) => new(
        "1.0.0",
        Moment,
        [new OutputSnapshot("MQTT", Enabled: true, Active: true, Connected: false)],
        [new LineSnapshot("line1", "gateway.example.lan:502", Connected: true, PollInterval: 1, LastRoundDuration: 0.4, Problem: null, [device])]);

    private static DeviceSnapshot Device(string name = "Meter 1", params ValueSnapshot[] values) => new(
        "meter1", name, "SDM120M", "Eastron", "SDM120M", UnitId: 1, Available: true,
        LastAnswered: Moment.AddSeconds(-1), Problem: null, SerialNumber: "12345678", Firmware: "010A", values);

    [Fact]
    public void A_snapshot_as_json()
    {
        var snapshot = Snapshot(Device(
            "Meter 1",
            new ValueSnapshot("voltage", "Voltage", "V", 230.2, Decimals: 1, Primary: true),
            new ValueSnapshot("power_factor", "Power factor", null, null, Decimals: 3, Primary: false)));

        // One line in the document; broken here only to be readable.
        const string expected = """
            {"hubVersion":"1.0.0","generatedAt":"2026-12-23T10:15:30.000Z",
            "outputs":[{"name":"MQTT","enabled":true,"active":true,"connected":false}],
            "lines":[{"name":"line1","endpoint":"gateway.example.lan:502","connected":true,
            "pollInterval":1,"lastRoundDuration":0.4,"problem":null,
            "devices":[{"key":"meter1","name":"Meter 1","type":"SDM120M","manufacturer":"Eastron","model":"SDM120M",
            "unitId":1,"available":true,"lastAnswered":"2026-12-23T10:15:29.000Z","problem":null,
            "serialNumber":"12345678","firmware":"010A",
            "values":[{"key":"voltage","name":"Voltage","unit":"V","value":230.2,"decimals":1,"primary":true},
            {"key":"power_factor","name":"Power factor","unit":null,"value":null,"decimals":3,"primary":false}]}]}]}
            """;

        Assert.Equal(expected.ReplaceLineEndings(string.Empty), HubSnapshotJson.Serialize(snapshot));
    }

    [Fact]
    public void What_is_not_known_is_null()
    {
        var device = Device() with { Available = false, LastAnswered = null, Problem = "no answer", SerialNumber = null, Firmware = null };
        var snapshot = Snapshot(device) with
        {
            Lines = [new LineSnapshot("line1", "gateway.example.lan:502", false, 1, null, "connection refused", [device])],
        };

        using var document = JsonDocument.Parse(HubSnapshotJson.Serialize(snapshot));
        var line = document.RootElement.GetProperty("lines")[0];
        var written = line.GetProperty("devices")[0];

        Assert.Equal(JsonValueKind.Null, line.GetProperty("lastRoundDuration").ValueKind);
        Assert.Equal("connection refused", line.GetProperty("problem").GetString());
        Assert.Equal(JsonValueKind.Null, written.GetProperty("lastAnswered").ValueKind);
        Assert.Equal(JsonValueKind.Null, written.GetProperty("serialNumber").ValueKind);
        Assert.Equal(JsonValueKind.Null, written.GetProperty("firmware").ValueKind);
        Assert.Equal("no answer", written.GetProperty("problem").GetString());
    }

    [Fact]
    public void A_moment_is_written_in_utc_whatever_offset_it_was_taken_in()
    {
        var elsewhere = new DateTimeOffset(2026, 12, 23, 12, 15, 30, 250, TimeSpan.FromHours(2));

        using var document = JsonDocument.Parse(HubSnapshotJson.Serialize(Snapshot(Device()) with { GeneratedAt = elsewhere }));

        Assert.Equal("2026-12-23T10:15:30.250Z", document.RootElement.GetProperty("generatedAt").GetString());
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_number_that_is_none_is_null_and_the_document_stays_valid(double value)
    {
        var snapshot = Snapshot(Device("Meter 1", new ValueSnapshot("voltage", "Voltage", "V", value, Decimals: 1, Primary: true)));

        using var document = JsonDocument.Parse(HubSnapshotJson.Serialize(snapshot));

        var written = document.RootElement.GetProperty("lines")[0].GetProperty("devices")[0].GetProperty("values")[0];
        Assert.Equal(JsonValueKind.Null, written.GetProperty("value").ValueKind);
    }

    [Fact]
    public void A_duration_is_written_in_seconds_to_the_millisecond()
    {
        var snapshot = Snapshot(Device()) with
        {
            Lines = [new LineSnapshot("line1", "gateway.example.lan:502", true, PollInterval: 0.25, LastRoundDuration: 3.4126789, null, [])],
        };

        using var document = JsonDocument.Parse(HubSnapshotJson.Serialize(snapshot));
        var line = document.RootElement.GetProperty("lines")[0];

        Assert.Equal("0.25", line.GetProperty("pollInterval").GetRawText());
        Assert.Equal("3.413", line.GetProperty("lastRoundDuration").GetRawText());
    }

    [Fact]
    public void A_name_a_user_wrote_arrives_as_the_text_it_is()
    {
        const string name = "<b>Küche</b> \"1\" & co";

        var json = HubSnapshotJson.Serialize(Snapshot(Device(name)));

        using var document = JsonDocument.Parse(json);
        Assert.Equal(name, document.RootElement.GetProperty("lines")[0].GetProperty("devices")[0].GetProperty("name").GetString());
    }
}
