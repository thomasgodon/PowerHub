using System.Collections.Frozen;
using PowerHub.Domain;

namespace PowerHub.Application.Quantities;

/// <summary>One quantity as every output names and writes it.</summary>
/// <param name="Quantity">The quantity.</param>
/// <param name="Key">Its key: in the MQTT state document, in the dashboard's snapshot, in ids. Never changes.</param>
/// <param name="Name">What a person reads: short, sentence case, without the device's name.</param>
public sealed record QuantityDescription(MeterQuantity Quantity, string Key, string Name)
{
    /// <summary>The unit as it is written next to a value; null for a quantity without one.</summary>
    public string? Unit => Quantity.Unit() is MeterUnit.None ? null : Quantity.Unit().Symbol();

    /// <summary>
    /// How many decimals a value is shown and published with: what a meter can resolve and a
    /// person reads. Noise in a further digit would make every document different from the one
    /// before.
    /// </summary>
    public int Decimals => Quantity.Unit() switch
    {
        MeterUnit.Watt or MeterUnit.VoltAmpere or MeterUnit.Var => 0,
        MeterUnit.Volt => 1,
        MeterUnit.Ampere => 2,
        MeterUnit.Hertz => 2,
        MeterUnit.None => 3, // the power factor
        MeterUnit.KilowattHour => 3,
        MeterUnit.VarHour => 0,
        _ => throw new InvalidOperationException($"No rounding is defined for {Quantity.Unit()}."),
    };

    /// <summary>A value of this quantity as every output writes it.</summary>
    public double Round(double value) => QuantityCatalogue.Round(value, Decimals);
}

/// <summary>
/// Every quantity the hub can show or publish, in the order in which it does. The one list every
/// output works from, so that the dashboard and MQTT show the same key, name, unit and number
/// for the same thing. What only one output needs (Home Assistant's classes, for example) is kept
/// by that output, next to this list.
/// <para>
/// <b>The keys are a public interface.</b> A row can be added; a key is never renamed or removed.
/// </para>
/// </summary>
public static class QuantityCatalogue
{
    public static IReadOnlyList<QuantityDescription> Entries { get; } =
    [
        new(MeterQuantity.Voltage, "voltage", "Voltage"),
        new(MeterQuantity.Current, "current", "Current"),
        new(MeterQuantity.ActivePower, "active_power", "Power"),
        new(MeterQuantity.ApparentPower, "apparent_power", "Apparent power"),
        new(MeterQuantity.ReactivePower, "reactive_power", "Reactive power"),
        new(MeterQuantity.PowerFactor, "power_factor", "Power factor"),
        new(MeterQuantity.Frequency, "frequency", "Frequency"),
        new(MeterQuantity.ImportActiveEnergy, "import_active_energy", "Energy import"),
        new(MeterQuantity.ExportActiveEnergy, "export_active_energy", "Energy export"),
        new(MeterQuantity.ImportReactiveEnergy, "import_reactive_energy", "Reactive energy import"),
        new(MeterQuantity.ExportReactiveEnergy, "export_reactive_energy", "Reactive energy export"),
        new(MeterQuantity.TotalActiveEnergy, "total_active_energy", "Energy total"),
        new(MeterQuantity.TotalReactiveEnergy, "total_reactive_energy", "Reactive energy total"),
        new(MeterQuantity.TotalPowerDemand, "total_power_demand", "Power demand"),
        new(MeterQuantity.MaxTotalPowerDemand, "max_total_power_demand", "Maximum power demand"),
        new(MeterQuantity.ImportPowerDemand, "import_power_demand", "Import power demand"),
        new(MeterQuantity.MaxImportPowerDemand, "max_import_power_demand", "Maximum import power demand"),
        new(MeterQuantity.ExportPowerDemand, "export_power_demand", "Export power demand"),
        new(MeterQuantity.MaxExportPowerDemand, "max_export_power_demand", "Maximum export power demand"),
        new(MeterQuantity.CurrentDemand, "current_demand", "Current demand"),
        new(MeterQuantity.MaxCurrentDemand, "max_current_demand", "Maximum current demand"),
    ];

    private static readonly FrozenDictionary<MeterQuantity, QuantityDescription> ByQuantity =
        Entries.ToFrozenDictionary(entry => entry.Quantity);

    public static bool Contains(MeterQuantity quantity) => ByQuantity.ContainsKey(quantity);

    /// <summary>The row of a quantity. A quantity without one is a defect, and the error names it.</summary>
    public static QuantityDescription Describe(MeterQuantity quantity)
        => ByQuantity.TryGetValue(quantity, out var description)
            ? description
            : throw new InvalidOperationException(
                // A value that would silently never be shown. QuantityCatalogueTests fails for it
                // long before this line can be reached in a running hub.
                $"The quantity {quantity} has no row in the catalogue. Add one to {nameof(QuantityCatalogue)}.");

    /// <summary>The rows of the quantities a meter type offers, in the catalogue's order whatever order they are given in.</summary>
    public static IReadOnlyList<QuantityDescription> For(IEnumerable<MeterQuantity> offered)
    {
        ArgumentNullException.ThrowIfNull(offered);

        var set = offered.ToFrozenSet();
        foreach (var quantity in set)
        {
            Describe(quantity);
        }

        return [.. Entries.Where(entry => set.Contains(entry.Quantity))];
    }

    /// <summary>
    /// Rounds half away from zero, on the number as a person would write it: 1.005 A is
    /// 1.01 A, although the nearest binary number lies a hair below. Minus zero is zero.
    /// </summary>
    public static double Round(double value, int decimals)
    {
        // Through decimal, which keeps the fifteen digits a double is good for. Far outside
        // anything a meter reports the type does not reach, and the digits do not matter.
        var rounded = Math.Abs(value) < 1e15
            ? (double)Math.Round((decimal)value, decimals, MidpointRounding.AwayFromZero)
            : Math.Round(value, decimals, MidpointRounding.AwayFromZero);

        return rounded == 0 ? 0 : rounded;
    }
}
