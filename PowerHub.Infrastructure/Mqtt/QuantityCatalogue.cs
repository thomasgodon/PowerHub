using System.Collections.Frozen;
using PowerHub.Domain;

namespace PowerHub.Infrastructure.Mqtt;

/// <summary>One quantity as MQTT publishes it and as Home Assistant is told about it.</summary>
/// <param name="Quantity">The quantity.</param>
/// <param name="Key">The key in the state document and the last part of the entity's unique id. Never changes.</param>
/// <param name="Name">The entity's name: short, sentence case, without the device's name.</param>
/// <param name="DeviceClass">Home Assistant's device class.</param>
/// <param name="StateClass">Home Assistant's state class.</param>
/// <param name="EnabledByDefault">Whether the entity is enabled when Home Assistant first sees it.</param>
internal sealed record QuantityEntry(
    MeterQuantity Quantity,
    string Key,
    string Name,
    string DeviceClass,
    string StateClass,
    bool EnabledByDefault)
{
    /// <summary>The unit as Home Assistant is told; null for a quantity without one.</summary>
    public string? Unit => Quantity.Unit() is MeterUnit.None ? null : Quantity.Unit().Symbol();

    /// <summary>
    /// How many decimals a value is published with: what a meter can resolve and a person reads.
    /// Noise in a further digit would make every state document different from the one before.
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
}

/// <summary>
/// Every quantity the hub can publish, in the order in which it is published. The state document
/// and the discovery message are both built from this one list, so a key cannot exist in one
/// and not in the other.
/// <para>
/// <b>The keys are a public interface.</b> A row can be added; a key is never renamed or
/// removed. "Enabled by default" only applies the first time Home Assistant sees an entity, so
/// changing it later affects new installations only.
/// </para>
/// </summary>
internal static class QuantityCatalogue
{
    private const string Measurement = "measurement";
    private const string TotalIncreasing = "total_increasing";

    // Depending on a setting of the meter a "total" is import + export or import - export, and
    // the second can go down. Declared as always increasing, every decrease would be counted
    // as a reset of the counter.
    private const string Total = "total";

    public static IReadOnlyList<QuantityEntry> Entries { get; } =
    [
        new(MeterQuantity.Voltage, "voltage", "Voltage", "voltage", Measurement, EnabledByDefault: true),
        new(MeterQuantity.Current, "current", "Current", "current", Measurement, EnabledByDefault: true),
        new(MeterQuantity.ActivePower, "active_power", "Power", "power", Measurement, EnabledByDefault: true),
        new(MeterQuantity.ApparentPower, "apparent_power", "Apparent power", "apparent_power", Measurement, EnabledByDefault: false),
        new(MeterQuantity.ReactivePower, "reactive_power", "Reactive power", "reactive_power", Measurement, EnabledByDefault: false),
        new(MeterQuantity.PowerFactor, "power_factor", "Power factor", "power_factor", Measurement, EnabledByDefault: true),
        new(MeterQuantity.Frequency, "frequency", "Frequency", "frequency", Measurement, EnabledByDefault: true),
        new(MeterQuantity.ImportActiveEnergy, "import_active_energy", "Energy import", "energy", TotalIncreasing, EnabledByDefault: true),
        new(MeterQuantity.ExportActiveEnergy, "export_active_energy", "Energy export", "energy", TotalIncreasing, EnabledByDefault: true),
        new(MeterQuantity.ImportReactiveEnergy, "import_reactive_energy", "Reactive energy import", "reactive_energy", TotalIncreasing, EnabledByDefault: false),
        new(MeterQuantity.ExportReactiveEnergy, "export_reactive_energy", "Reactive energy export", "reactive_energy", TotalIncreasing, EnabledByDefault: false),
        new(MeterQuantity.TotalActiveEnergy, "total_active_energy", "Energy total", "energy", Total, EnabledByDefault: false),
        new(MeterQuantity.TotalReactiveEnergy, "total_reactive_energy", "Reactive energy total", "reactive_energy", Total, EnabledByDefault: false),
        new(MeterQuantity.TotalPowerDemand, "total_power_demand", "Power demand", "power", Measurement, EnabledByDefault: false),
        new(MeterQuantity.MaxTotalPowerDemand, "max_total_power_demand", "Maximum power demand", "power", Measurement, EnabledByDefault: false),
        new(MeterQuantity.ImportPowerDemand, "import_power_demand", "Import power demand", "power", Measurement, EnabledByDefault: false),
        new(MeterQuantity.MaxImportPowerDemand, "max_import_power_demand", "Maximum import power demand", "power", Measurement, EnabledByDefault: false),
        new(MeterQuantity.ExportPowerDemand, "export_power_demand", "Export power demand", "power", Measurement, EnabledByDefault: false),
        new(MeterQuantity.MaxExportPowerDemand, "max_export_power_demand", "Maximum export power demand", "power", Measurement, EnabledByDefault: false),
        new(MeterQuantity.CurrentDemand, "current_demand", "Current demand", "current", Measurement, EnabledByDefault: false),
        new(MeterQuantity.MaxCurrentDemand, "max_current_demand", "Maximum current demand", "current", Measurement, EnabledByDefault: false),
    ];

    private static readonly FrozenSet<MeterQuantity> Known = Entries.Select(entry => entry.Quantity).ToFrozenSet();

    public static bool Contains(MeterQuantity quantity) => Known.Contains(quantity);

    /// <summary>The rows of the quantities a meter type offers, in the catalogue's order whatever order they are given in.</summary>
    public static IReadOnlyList<QuantityEntry> For(IEnumerable<MeterQuantity> offered)
    {
        ArgumentNullException.ThrowIfNull(offered);

        var set = offered.ToFrozenSet();
        foreach (var quantity in set)
        {
            if (!Known.Contains(quantity))
            {
                // A value that would silently never be published. QuantityCatalogueTests fails
                // for it long before this line can be reached in a running hub.
                throw new InvalidOperationException(
                    $"The quantity {quantity} has no row in the MQTT catalogue. Add one to {nameof(QuantityCatalogue)}.");
            }
        }

        return [.. Entries.Where(entry => set.Contains(entry.Quantity))];
    }
}
