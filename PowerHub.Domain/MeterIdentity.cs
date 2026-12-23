namespace PowerHub.Domain;

/// <summary>
/// What a meter says about itself. Every part is optional: a meter type may not offer it, and a
/// read may fail. It goes into the device information of the outputs, never into a topic or id,
/// so that replacing a meter keeps its place in the receiving system.
/// </summary>
/// <param name="SerialNumber">The meter's serial number as text.</param>
/// <param name="ModelCode">The code by which the meter identifies its model, as the meter type writes it.</param>
/// <param name="FirmwareVersion">The meter's own software version.</param>
public sealed record MeterIdentity(string? SerialNumber, string? ModelCode, string? FirmwareVersion)
{
    public static MeterIdentity Unknown { get; } = new(null, null, null);

    public bool IsUnknown => SerialNumber is null && ModelCode is null && FirmwareVersion is null;
}
