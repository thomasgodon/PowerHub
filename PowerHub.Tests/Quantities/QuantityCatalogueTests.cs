using System.Text.RegularExpressions;
using PowerHub.Application.Quantities;
using PowerHub.Domain;

namespace PowerHub.Tests.Quantities;

/// <summary>
/// The catalogue every output works from: key, name, unit and rounding per quantity. Written out
/// a second time, because the keys are a public interface.
/// </summary>
public partial class QuantityCatalogueTests
{
    private static readonly (MeterQuantity Quantity, string Key, string Name, string? Unit, int Decimals)[] Expected =
    [
        (MeterQuantity.Voltage, "voltage", "Voltage", "V", 1),
        (MeterQuantity.Current, "current", "Current", "A", 2),
        (MeterQuantity.ActivePower, "active_power", "Power", "W", 0),
        (MeterQuantity.ApparentPower, "apparent_power", "Apparent power", "VA", 0),
        (MeterQuantity.ReactivePower, "reactive_power", "Reactive power", "var", 0),
        (MeterQuantity.PowerFactor, "power_factor", "Power factor", null, 3),
        (MeterQuantity.Frequency, "frequency", "Frequency", "Hz", 2),
        (MeterQuantity.ImportActiveEnergy, "import_active_energy", "Energy import", "kWh", 3),
        (MeterQuantity.ExportActiveEnergy, "export_active_energy", "Energy export", "kWh", 3),
        (MeterQuantity.ImportReactiveEnergy, "import_reactive_energy", "Reactive energy import", "varh", 0),
        (MeterQuantity.ExportReactiveEnergy, "export_reactive_energy", "Reactive energy export", "varh", 0),
        (MeterQuantity.TotalActiveEnergy, "total_active_energy", "Energy total", "kWh", 3),
        (MeterQuantity.TotalReactiveEnergy, "total_reactive_energy", "Reactive energy total", "varh", 0),
        (MeterQuantity.TotalPowerDemand, "total_power_demand", "Power demand", "W", 0),
        (MeterQuantity.MaxTotalPowerDemand, "max_total_power_demand", "Maximum power demand", "W", 0),
        (MeterQuantity.ImportPowerDemand, "import_power_demand", "Import power demand", "W", 0),
        (MeterQuantity.MaxImportPowerDemand, "max_import_power_demand", "Maximum import power demand", "W", 0),
        (MeterQuantity.ExportPowerDemand, "export_power_demand", "Export power demand", "W", 0),
        (MeterQuantity.MaxExportPowerDemand, "max_export_power_demand", "Maximum export power demand", "W", 0),
        (MeterQuantity.CurrentDemand, "current_demand", "Current demand", "A", 2),
        (MeterQuantity.MaxCurrentDemand, "max_current_demand", "Maximum current demand", "A", 2),
    ];

    [GeneratedRegex("^[a-z][a-z0-9]*(_[a-z0-9]+)*$")]
    private static partial Regex SnakeCase();

    [Fact]
    public void The_catalogue_is_this_table_in_this_order()
    {
        var actual = QuantityCatalogue.Entries
            .Select(entry => (entry.Quantity, entry.Key, entry.Name, entry.Unit, entry.Decimals))
            .ToArray();

        Assert.Equal(Expected, actual);
    }

    [Fact]
    public void Every_quantity_of_the_hub_has_a_row()
    {
        foreach (var quantity in Enum.GetValues<MeterQuantity>())
        {
            Assert.True(
                QuantityCatalogue.Contains(quantity),
                $"The quantity {quantity} has no row in the catalogue: no output would show it.");
        }

        Assert.Equal(Enum.GetValues<MeterQuantity>().Length, QuantityCatalogue.Entries.Count);
    }

    [Fact]
    public void A_key_is_unique_and_in_snake_case()
    {
        var keys = QuantityCatalogue.Entries.Select(entry => entry.Key).ToArray();

        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(keys, key => Assert.Matches(SnakeCase(), key));
    }

    [Fact]
    public void The_rows_of_a_meter_type_come_in_catalogue_order_whatever_order_the_type_lists_them_in()
    {
        var rows = QuantityCatalogue.For([MeterQuantity.ImportActiveEnergy, MeterQuantity.Frequency, MeterQuantity.Voltage]);

        Assert.Equal(["voltage", "frequency", "import_active_energy"], rows.Select(row => row.Key));
    }

    [Fact]
    public void A_quantity_without_a_row_is_an_error_that_names_it()
    {
        Assert.Contains("999", Assert.Throws<InvalidOperationException>(() => QuantityCatalogue.Describe((MeterQuantity)999)).Message);
        Assert.Contains("999", Assert.Throws<InvalidOperationException>(() => QuantityCatalogue.For([MeterQuantity.Voltage, (MeterQuantity)999])).Message);
    }

    [Theory]
    [InlineData(1.005, 2, 1.01)]     // as a person would round it, not as the nearest binary number says
    [InlineData(1.004, 2, 1)]
    [InlineData(-412.5, 0, -413)]    // half away from zero
    [InlineData(412.5, 0, 413)]
    [InlineData(230.05, 1, 230.1)]
    [InlineData(0.9995, 3, 1)]
    public void A_value_is_rounded_half_away_from_zero(double value, int decimals, double rounded)
    {
        Assert.Equal(rounded, QuantityCatalogue.Round(value, decimals));
    }

    [Theory]
    [InlineData(-0.4, 0)]
    [InlineData(-0.0, 0)]
    [InlineData(-0.004, 2)]
    public void Minus_zero_is_zero(double value, int decimals)
    {
        var rounded = QuantityCatalogue.Round(value, decimals);

        Assert.Equal(0, rounded);
        Assert.False(double.IsNegative(rounded));
    }

    [Fact]
    public void A_row_rounds_to_its_own_decimals()
    {
        Assert.Equal(230.2, QuantityCatalogue.Describe(MeterQuantity.Voltage).Round(230.2000122));
        Assert.Equal(412, QuantityCatalogue.Describe(MeterQuantity.ActivePower).Round(412.4));
        Assert.Equal(0.957, QuantityCatalogue.Describe(MeterQuantity.PowerFactor).Round(0.95749));
    }
}
