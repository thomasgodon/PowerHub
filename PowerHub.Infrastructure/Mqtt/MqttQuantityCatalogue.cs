using System.Collections.Frozen;
using PowerHub.Application.Quantities;
using PowerHub.Domain;

namespace PowerHub.Infrastructure.Mqtt;

/// <summary>One quantity as MQTT publishes it and as Home Assistant is told about it.</summary>
/// <param name="Description">Key, name, unit and rounding: the hub's shared row for the quantity.</param>
/// <param name="DeviceClass">Home Assistant's device class.</param>
/// <param name="StateClass">Home Assistant's state class.</param>
/// <param name="EnabledByDefault">Whether the entity is enabled when Home Assistant first sees it.</param>
internal sealed record QuantityEntry(
    QuantityDescription Description,
    string DeviceClass,
    string StateClass,
    bool EnabledByDefault)
{
    public MeterQuantity Quantity => Description.Quantity;

    /// <summary>The key in the state document and the last part of the entity's unique id. Never changes.</summary>
    public string Key => Description.Key;

    /// <summary>The entity's name.</summary>
    public string Name => Description.Name;

    /// <summary>The unit as Home Assistant is told; null for a quantity without one.</summary>
    public string? Unit => Description.Unit;

    public int Decimals => Description.Decimals;
}

/// <summary>
/// What MQTT adds to the hub's quantity catalogue (<see cref="QuantityCatalogue"/>, application
/// layer): Home Assistant's device class and state class, and whether an entity is enabled by
/// default. Keys, names, units, rounding and the order come from the shared catalogue, so the
/// dashboard and MQTT cannot disagree about them. The state document and the discovery message
/// are both built from this one list, so a key cannot exist in one and not in the other.
/// <para>
/// "Enabled by default" only applies the first time Home Assistant sees an entity, so changing
/// it later affects new installations only. Check a new device class or unit against Home
/// Assistant's sensor documentation: an entity with one it does not know is rejected.
/// </para>
/// </summary>
internal static class MqttQuantityCatalogue
{
    private const string Measurement = "measurement";
    private const string TotalIncreasing = "total_increasing";

    // Depending on a setting of the meter a "total" is import + export or import - export, and
    // the second can go down. Declared as always increasing, every decrease would be counted
    // as a reset of the counter.
    private const string Total = "total";

    private static readonly FrozenDictionary<MeterQuantity, (string DeviceClass, string StateClass, bool EnabledByDefault)> HomeAssistant =
        new Dictionary<MeterQuantity, (string, string, bool)>
        {
            [MeterQuantity.Voltage] = ("voltage", Measurement, true),
            [MeterQuantity.Current] = ("current", Measurement, true),
            [MeterQuantity.ActivePower] = ("power", Measurement, true),
            [MeterQuantity.ApparentPower] = ("apparent_power", Measurement, false),
            [MeterQuantity.ReactivePower] = ("reactive_power", Measurement, false),
            [MeterQuantity.PowerFactor] = ("power_factor", Measurement, true),
            [MeterQuantity.Frequency] = ("frequency", Measurement, true),
            [MeterQuantity.ImportActiveEnergy] = ("energy", TotalIncreasing, true),
            [MeterQuantity.ExportActiveEnergy] = ("energy", TotalIncreasing, true),
            [MeterQuantity.ImportReactiveEnergy] = ("reactive_energy", TotalIncreasing, false),
            [MeterQuantity.ExportReactiveEnergy] = ("reactive_energy", TotalIncreasing, false),
            [MeterQuantity.TotalActiveEnergy] = ("energy", Total, false),
            [MeterQuantity.TotalReactiveEnergy] = ("reactive_energy", Total, false),
            [MeterQuantity.TotalPowerDemand] = ("power", Measurement, false),
            [MeterQuantity.MaxTotalPowerDemand] = ("power", Measurement, false),
            [MeterQuantity.ImportPowerDemand] = ("power", Measurement, false),
            [MeterQuantity.MaxImportPowerDemand] = ("power", Measurement, false),
            [MeterQuantity.ExportPowerDemand] = ("power", Measurement, false),
            [MeterQuantity.MaxExportPowerDemand] = ("power", Measurement, false),
            [MeterQuantity.CurrentDemand] = ("current", Measurement, false),
            [MeterQuantity.MaxCurrentDemand] = ("current", Measurement, false),
        }.ToFrozenDictionary();

    /// <summary>
    /// The shared catalogue's rows, in its order, each with what Home Assistant needs. A shared
    /// row without Home Assistant columns is not here; <c>QuantityCatalogueTests</c> fails for it.
    /// </summary>
    public static IReadOnlyList<QuantityEntry> Entries { get; } =
    [
        .. QuantityCatalogue.Entries
            .Where(description => HomeAssistant.ContainsKey(description.Quantity))
            .Select(description =>
            {
                var (deviceClass, stateClass, enabled) = HomeAssistant[description.Quantity];
                return new QuantityEntry(description, deviceClass, stateClass, enabled);
            }),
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
                    $"The quantity {quantity} has no row in the MQTT catalogue. Add one to {nameof(MqttQuantityCatalogue)}.");
            }
        }

        return [.. Entries.Where(entry => set.Contains(entry.Quantity))];
    }
}
