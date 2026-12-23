using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PowerHub.Application.Meters;
using PowerHub.Domain;
using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Mqtt;

/// <summary>
/// The catalogue is the hub's public MQTT interface, so it is written out here a second time,
/// with the shared catalogue's columns (key, name, unit, decimals) and Home Assistant's:
/// a change to a key, a unit, a class or to what is enabled by default is a change to this file,
/// made on purpose.
/// </summary>
public partial class MqttQuantityCatalogueTests
{
    private static readonly (string Key, string Name, string? Unit, string DeviceClass, string StateClass, bool Enabled, int Decimals)[] Expected =
    [
        ("voltage", "Voltage", "V", "voltage", "measurement", true, 1),
        ("current", "Current", "A", "current", "measurement", true, 2),
        ("active_power", "Power", "W", "power", "measurement", true, 0),
        ("apparent_power", "Apparent power", "VA", "apparent_power", "measurement", false, 0),
        ("reactive_power", "Reactive power", "var", "reactive_power", "measurement", false, 0),
        ("power_factor", "Power factor", null, "power_factor", "measurement", true, 3),
        ("frequency", "Frequency", "Hz", "frequency", "measurement", true, 2),
        ("import_active_energy", "Energy import", "kWh", "energy", "total_increasing", true, 3),
        ("export_active_energy", "Energy export", "kWh", "energy", "total_increasing", true, 3),
        ("import_reactive_energy", "Reactive energy import", "varh", "reactive_energy", "total_increasing", false, 0),
        ("export_reactive_energy", "Reactive energy export", "varh", "reactive_energy", "total_increasing", false, 0),
        ("total_active_energy", "Energy total", "kWh", "energy", "total", false, 3),
        ("total_reactive_energy", "Reactive energy total", "varh", "reactive_energy", "total", false, 0),
        ("total_power_demand", "Power demand", "W", "power", "measurement", false, 0),
        ("max_total_power_demand", "Maximum power demand", "W", "power", "measurement", false, 0),
        ("import_power_demand", "Import power demand", "W", "power", "measurement", false, 0),
        ("max_import_power_demand", "Maximum import power demand", "W", "power", "measurement", false, 0),
        ("export_power_demand", "Export power demand", "W", "power", "measurement", false, 0),
        ("max_export_power_demand", "Maximum export power demand", "W", "power", "measurement", false, 0),
        ("current_demand", "Current demand", "A", "current", "measurement", false, 2),
        ("max_current_demand", "Maximum current demand", "A", "current", "measurement", false, 2),
    ];

    [GeneratedRegex("^[a-z][a-z0-9]*(_[a-z0-9]+)*$")]
    private static partial Regex SnakeCase();

    [Fact]
    public void The_catalogue_is_the_documented_table_in_its_order()
    {
        var actual = MqttQuantityCatalogue.Entries
            .Select(entry => (entry.Key, entry.Name, entry.Unit, entry.DeviceClass, entry.StateClass, entry.EnabledByDefault, entry.Decimals))
            .ToArray();

        Assert.Equal(Expected, actual);
    }

    [Fact]
    public void The_seven_values_a_user_looks_at_or_adds_up_are_enabled_by_default()
    {
        Assert.Equal(
            ["voltage", "current", "active_power", "power_factor", "frequency", "import_active_energy", "export_active_energy"],
            MqttQuantityCatalogue.Entries.Where(entry => entry.EnabledByDefault).Select(entry => entry.Key));
    }

    [Fact]
    public void Every_quantity_of_the_hub_has_a_row()
    {
        foreach (var quantity in Enum.GetValues<MeterQuantity>())
        {
            Assert.True(
                MqttQuantityCatalogue.Contains(quantity),
                $"The quantity {quantity} has no row in the MQTT catalogue: it would never be published.");
        }

        Assert.Equal(Enum.GetValues<MeterQuantity>().Length, MqttQuantityCatalogue.Entries.Count);
    }

    [Fact]
    public void A_key_is_unique_and_in_snake_case()
    {
        var keys = MqttQuantityCatalogue.Entries.Select(entry => entry.Key).ToArray();

        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(keys, key => Assert.Matches(SnakeCase(), key));
        Assert.Equal(
            MqttQuantityCatalogue.Entries.Count,
            MqttQuantityCatalogue.Entries.Select(entry => entry.Quantity).Distinct().Count());
    }

    [Fact]
    public void A_name_is_short_and_in_sentence_case()
    {
        Assert.All(MqttQuantityCatalogue.Entries, entry =>
        {
            Assert.True(char.IsUpper(entry.Name[0]), entry.Name);
            Assert.Equal(entry.Name[1..], entry.Name[1..].ToLowerInvariant());
            Assert.True(entry.Name.Length <= 30, entry.Name);
        });
    }

    [Fact]
    public void Every_unit_of_the_hub_has_a_rounding()
    {
        // A unit without one throws; a new unit must decide how it is rounded.
        Assert.All(MqttQuantityCatalogue.Entries, entry => Assert.InRange(entry.Decimals, 0, 3));
    }

    [Fact]
    public void The_rows_of_a_meter_type_come_in_catalogue_order_whatever_order_the_type_lists_them_in()
    {
        var rows = MqttQuantityCatalogue.For([MeterQuantity.ImportActiveEnergy, MeterQuantity.Frequency, MeterQuantity.Voltage]);

        Assert.Equal(["voltage", "frequency", "import_active_energy"], rows.Select(row => row.Key));
    }

    [Fact]
    public void A_quantity_without_a_row_is_an_error_that_names_it()
    {
        var error = Assert.Throws<InvalidOperationException>(() => MqttQuantityCatalogue.For([MeterQuantity.Voltage, (MeterQuantity)999]));

        Assert.Contains("999", error.Message);
    }

    [Fact]
    public async Task Every_registered_meter_type_offers_only_quantities_with_a_row()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseTestServer(); // no test opens a port
        await using var app = PowerHubHost.Build(builder);

        var drivers = app.Services.GetServices<IMeterDriver>().ToArray();
        Assert.NotEmpty(drivers);

        foreach (var driver in drivers)
        {
            foreach (var quantity in driver.Quantities)
            {
                Assert.True(
                    MqttQuantityCatalogue.Contains(quantity),
                    $"{driver.Type} offers {quantity}, which has no row in the MQTT catalogue.");
            }
        }
    }
}
