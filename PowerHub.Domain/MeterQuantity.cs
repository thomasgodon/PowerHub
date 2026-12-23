namespace PowerHub.Domain;

/// <summary>
/// One kind of measured value. The hub's list is the union of what its meter drivers offer; a
/// meter type offers a subset. A new kind of value (a second phase, say) is a new member here,
/// never a new meaning for an existing one.
/// </summary>
public enum MeterQuantity
{
    Voltage,
    Current,
    ActivePower,
    ApparentPower,
    ReactivePower,
    PowerFactor,
    Frequency,
    ImportActiveEnergy,
    ExportActiveEnergy,
    ImportReactiveEnergy,
    ExportReactiveEnergy,
    TotalActiveEnergy,
    TotalReactiveEnergy,
    TotalPowerDemand,
    MaxTotalPowerDemand,
    ImportPowerDemand,
    MaxImportPowerDemand,
    ExportPowerDemand,
    MaxExportPowerDemand,
    CurrentDemand,
    MaxCurrentDemand,
}

public static class MeterQuantityExtensions
{
    /// <summary>The unit every meter type's value of this quantity is in.</summary>
    public static MeterUnit Unit(this MeterQuantity quantity) => quantity switch
    {
        MeterQuantity.Voltage => MeterUnit.Volt,

        MeterQuantity.Current
            or MeterQuantity.CurrentDemand
            or MeterQuantity.MaxCurrentDemand => MeterUnit.Ampere,

        MeterQuantity.ActivePower
            or MeterQuantity.TotalPowerDemand
            or MeterQuantity.MaxTotalPowerDemand
            or MeterQuantity.ImportPowerDemand
            or MeterQuantity.MaxImportPowerDemand
            or MeterQuantity.ExportPowerDemand
            or MeterQuantity.MaxExportPowerDemand => MeterUnit.Watt,

        MeterQuantity.ApparentPower => MeterUnit.VoltAmpere,
        MeterQuantity.ReactivePower => MeterUnit.Var,
        MeterQuantity.PowerFactor => MeterUnit.None,
        MeterQuantity.Frequency => MeterUnit.Hertz,

        MeterQuantity.ImportActiveEnergy
            or MeterQuantity.ExportActiveEnergy
            or MeterQuantity.TotalActiveEnergy => MeterUnit.KilowattHour,

        MeterQuantity.ImportReactiveEnergy
            or MeterQuantity.ExportReactiveEnergy
            or MeterQuantity.TotalReactiveEnergy => MeterUnit.VarHour,

        _ => throw new ArgumentOutOfRangeException(nameof(quantity), quantity, null),
    };
}
