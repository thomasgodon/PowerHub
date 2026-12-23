using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PowerHub.Application.Meters;
using PowerHub.Domain;
using PowerHub.Infrastructure.Meters.Eastron;
using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Mqtt;

/// <summary>The JSON document on a device's state topic.</summary>
public class MqttStateDocumentTests
{
    private static readonly MeterKey Meter = MeterKey.Parse("meter1");
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyList<QuantityEntry> Sdm120m = MqttQuantityCatalogue.For(new Sdm120mDriver().Quantities);

    private static MeterReading Reading(IEnumerable<MeterQuantity> offered, params (MeterQuantity Quantity, double? Value)[] values)
    {
        var given = values.ToDictionary(value => value.Quantity, value => value.Value);
        return new MeterReading(Meter, Now, offered.Select(quantity => KeyValuePair.Create(quantity, given.GetValueOrDefault(quantity))));
    }

    private static string Document(MeterQuantity quantity, double? value)
    {
        MeterQuantity[] offered = [quantity];
        return MqttStateDocument.Build(MqttQuantityCatalogue.For(offered), Reading(offered, (quantity, value)));
    }

    [Fact]
    public void The_document_of_a_complete_sdm120m_reading()
    {
        var reading = Reading(
            new Sdm120mDriver().Quantities,
            (MeterQuantity.Voltage, 230.2000122),
            (MeterQuantity.Current, 1.8749),
            (MeterQuantity.ActivePower, 412.4),
            (MeterQuantity.ApparentPower, 431.6),
            (MeterQuantity.ReactivePower, -127.5),
            (MeterQuantity.PowerFactor, 0.95749),
            (MeterQuantity.Frequency, 50.0099),
            (MeterQuantity.ImportActiveEnergy, 1284.3374),
            (MeterQuantity.ExportActiveEnergy, 0),
            (MeterQuantity.ImportReactiveEnergy, 312450.4),
            (MeterQuantity.ExportReactiveEnergy, 12),
            (MeterQuantity.TotalActiveEnergy, 1284.3374),
            (MeterQuantity.TotalReactiveEnergy, 312462.4),
            (MeterQuantity.TotalPowerDemand, 398.2),
            (MeterQuantity.MaxTotalPowerDemand, 2210.7),
            (MeterQuantity.ImportPowerDemand, 398.2),
            (MeterQuantity.MaxImportPowerDemand, 2210.7),
            (MeterQuantity.ExportPowerDemand, 0),
            (MeterQuantity.MaxExportPowerDemand, 0),
            (MeterQuantity.CurrentDemand, 1.731),
            (MeterQuantity.MaxCurrentDemand, 9.606));

        Assert.Equal(
            """{"voltage":230.2,"current":1.87,"active_power":412,"apparent_power":432,"reactive_power":-128""" +
            ""","power_factor":0.957,"frequency":50.01,"import_active_energy":1284.337,"export_active_energy":0""" +
            ""","import_reactive_energy":312450,"export_reactive_energy":12,"total_active_energy":1284.337""" +
            ""","total_reactive_energy":312462,"total_power_demand":398,"max_total_power_demand":2211""" +
            ""","import_power_demand":398,"max_import_power_demand":2211,"export_power_demand":0""" +
            ""","max_export_power_demand":0,"current_demand":1.73,"max_current_demand":9.61}""",
            MqttStateDocument.Build(Sdm120m, reading));
    }

    // --- unknown, and not offered ---

    [Fact]
    public void A_value_the_hub_does_not_know_is_null_never_zero()
    {
        var reading = Reading(new Sdm120mDriver().Quantities, (MeterQuantity.Voltage, 230.2), (MeterQuantity.ActivePower, 0));

        using var document = JsonDocument.Parse(MqttStateDocument.Build(Sdm120m, reading));

        Assert.Equal(230.2, document.RootElement.GetProperty("voltage").GetDouble());
        Assert.Equal(JsonValueKind.Number, document.RootElement.GetProperty("active_power").ValueKind); // a real zero stays a zero
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("current").ValueKind);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("import_active_energy").ValueKind);
        Assert.Equal(21, document.RootElement.EnumerateObject().Count());
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void A_number_a_meter_cannot_mean_is_null(double value)
    {
        Assert.Equal("""{"voltage":null}""", Document(MeterQuantity.Voltage, value));
    }

    [Fact]
    public void Without_a_reading_every_value_is_null()
    {
        using var document = JsonDocument.Parse(MqttStateDocument.Build(Sdm120m, reading: null));

        Assert.Equal(21, document.RootElement.EnumerateObject().Count());
        Assert.All(document.RootElement.EnumerateObject(), property => Assert.Equal(JsonValueKind.Null, property.Value.ValueKind));
    }

    [Fact]
    public void A_quantity_the_meter_type_does_not_offer_has_no_key()
    {
        MeterQuantity[] offered = [MeterQuantity.ActivePower, MeterQuantity.ImportActiveEnergy];

        var json = MqttStateDocument.Build(
            MqttQuantityCatalogue.For(offered),
            Reading(offered, (MeterQuantity.ActivePower, 412), (MeterQuantity.ImportActiveEnergy, null)));

        Assert.Equal("""{"active_power":412,"import_active_energy":null}""", json);
    }

    // --- one text for one set of values ---

    [Fact]
    public void The_key_order_is_the_catalogues_whatever_order_the_values_come_in()
    {
        MeterQuantity[] oneWay = [MeterQuantity.Voltage, MeterQuantity.Frequency, MeterQuantity.ActivePower];
        MeterQuantity[] otherWay = [MeterQuantity.ActivePower, MeterQuantity.Voltage, MeterQuantity.Frequency];
        (MeterQuantity, double?)[] values = [(MeterQuantity.Frequency, 50), (MeterQuantity.Voltage, 230), (MeterQuantity.ActivePower, 412)];

        var first = MqttStateDocument.Build(MqttQuantityCatalogue.For(oneWay), Reading(oneWay, values));
        var second = MqttStateDocument.Build(MqttQuantityCatalogue.For(otherWay), Reading(otherWay, values));

        Assert.Equal("""{"voltage":230,"active_power":412,"frequency":50}""", first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Values_that_differ_only_in_what_is_rounded_away_give_the_same_text()
    {
        var one = Reading(new Sdm120mDriver().Quantities, (MeterQuantity.Voltage, 230.21), (MeterQuantity.ActivePower, 412.2));
        var other = Reading(new Sdm120mDriver().Quantities, (MeterQuantity.Voltage, 230.24), (MeterQuantity.ActivePower, 411.6));

        Assert.Equal(MqttStateDocument.Build(Sdm120m, one), MqttStateDocument.Build(Sdm120m, other));
    }

    // --- rounding, at the boundaries of each unit ---

    [Theory]
    // W, VA, var and varh: whole numbers.
    [InlineData(MeterQuantity.ActivePower, 412.49, "412")]
    [InlineData(MeterQuantity.ActivePower, 412.5, "413")]
    [InlineData(MeterQuantity.ActivePower, -412.5, "-413")]
    [InlineData(MeterQuantity.ApparentPower, 0.5, "1")]
    [InlineData(MeterQuantity.ReactivePower, -0.5, "-1")]
    [InlineData(MeterQuantity.TotalPowerDemand, 1999.5, "2000")]
    [InlineData(MeterQuantity.ImportReactiveEnergy, 1234567.4, "1234567")]
    [InlineData(MeterQuantity.TotalReactiveEnergy, 1234567.5, "1234568")]
    // V: one decimal.
    [InlineData(MeterQuantity.Voltage, 230.04, "230")]
    [InlineData(MeterQuantity.Voltage, 230.05, "230.1")]
    [InlineData(MeterQuantity.Voltage, 229.95, "230")]
    // A: two decimals.
    [InlineData(MeterQuantity.Current, 1.004, "1")]
    [InlineData(MeterQuantity.Current, 1.005, "1.01")]
    [InlineData(MeterQuantity.Current, 0.005, "0.01")]
    [InlineData(MeterQuantity.CurrentDemand, 0.004, "0")]
    [InlineData(MeterQuantity.MaxCurrentDemand, 31.995, "32")]
    // Hz: two decimals.
    [InlineData(MeterQuantity.Frequency, 49.994, "49.99")]
    [InlineData(MeterQuantity.Frequency, 49.995, "50")]
    // Power factor: three decimals.
    [InlineData(MeterQuantity.PowerFactor, 0.9994, "0.999")]
    [InlineData(MeterQuantity.PowerFactor, 0.9995, "1")]
    [InlineData(MeterQuantity.PowerFactor, -0.9995, "-1")]
    [InlineData(MeterQuantity.PowerFactor, 0.0004, "0")]
    // kWh: three decimals.
    [InlineData(MeterQuantity.ImportActiveEnergy, 1284.3374, "1284.337")]
    [InlineData(MeterQuantity.ImportActiveEnergy, 1284.3375, "1284.338")]
    [InlineData(MeterQuantity.ExportActiveEnergy, 0.0005, "0.001")]
    [InlineData(MeterQuantity.TotalActiveEnergy, 99999.9995, "100000")]
    public void A_value_is_rounded_half_away_from_zero_to_the_decimals_of_its_unit(MeterQuantity quantity, double value, string written)
    {
        var key = MqttQuantityCatalogue.For([quantity])[0].Key;

        Assert.Equal($$"""{"{{key}}":{{written}}}""", Document(quantity, value));
    }

    [Theory]
    [InlineData(MeterQuantity.ActivePower, -0.4)]
    [InlineData(MeterQuantity.ActivePower, -0.0)]
    [InlineData(MeterQuantity.Voltage, -0.04)]
    [InlineData(MeterQuantity.Current, -0.004)]
    [InlineData(MeterQuantity.PowerFactor, -0.0004)]
    [InlineData(MeterQuantity.ImportActiveEnergy, -0.0004)]
    public void A_value_that_rounds_to_minus_zero_is_written_as_zero(MeterQuantity quantity, double value)
    {
        var key = MqttQuantityCatalogue.For([quantity])[0].Key;

        Assert.Equal($$"""{"{{key}}":0}""", Document(quantity, value));
    }

    [Fact]
    public void A_value_a_meter_reports_as_a_32_bit_float_is_written_as_a_person_would_write_it()
    {
        // 230.2 as the meter's float, widened to a double, is 230.199996948…
        Assert.Equal("""{"voltage":230.2}""", Document(MeterQuantity.Voltage, 230.2f));
        Assert.Equal("""{"import_active_energy":1284.337}""", Document(MeterQuantity.ImportActiveEnergy, 1284.337f));
    }

    [Fact]
    public void A_number_far_beyond_any_meter_is_still_valid_json()
    {
        using var document = JsonDocument.Parse(Document(MeterQuantity.ActivePower, 1.5e300));

        Assert.Equal(1.5e300, document.RootElement.GetProperty("active_power").GetDouble());
    }

    // --- completeness ---

    [Fact]
    public async Task Every_registered_meter_types_document_holds_exactly_the_quantities_it_offers()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseTestServer(); // no test opens a port
        await using var app = PowerHubHost.Build(builder);

        foreach (var driver in app.Services.GetServices<IMeterDriver>())
        {
            var reading = new MeterReading(Meter, Now, driver.Quantities.Select(quantity => KeyValuePair.Create(quantity, (double?)1)));

            using var document = JsonDocument.Parse(MqttStateDocument.Build(MqttQuantityCatalogue.For(driver.Quantities), reading));

            var keys = document.RootElement.EnumerateObject().Select(property => property.Name).ToArray();
            var expected = MqttQuantityCatalogue.Entries
                .Where(entry => driver.Quantities.Contains(entry.Quantity))
                .Select(entry => entry.Key)
                .ToArray();

            Assert.Equal(expected, keys);
            Assert.Equal(driver.Quantities.Count, keys.Length);
            Assert.All(document.RootElement.EnumerateObject(), property => Assert.Equal(1, property.Value.GetDouble()));
        }
    }
}
