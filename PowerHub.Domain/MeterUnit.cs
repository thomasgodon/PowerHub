namespace PowerHub.Domain;

/// <summary>
/// The unit of a <see cref="MeterQuantity"/>. Fixed per quantity and the same for every meter
/// type: a driver converts what its meter reports, nothing after the driver does.
/// </summary>
public enum MeterUnit
{
    None,
    Volt,
    Ampere,
    Watt,
    VoltAmpere,
    Var,
    Hertz,
    KilowattHour,
    VarHour,
}

public static class MeterUnitExtensions
{
    /// <summary>The unit as it is written next to a value; empty for <see cref="MeterUnit.None"/>.</summary>
    public static string Symbol(this MeterUnit unit) => unit switch
    {
        MeterUnit.None => "",
        MeterUnit.Volt => "V",
        MeterUnit.Ampere => "A",
        MeterUnit.Watt => "W",
        MeterUnit.VoltAmpere => "VA",
        MeterUnit.Var => "var",
        MeterUnit.Hertz => "Hz",
        MeterUnit.KilowattHour => "kWh",
        MeterUnit.VarHour => "varh",
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, null),
    };
}
