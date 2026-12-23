using Microsoft.Extensions.Options;
using PowerHub.Application.Meters;
using PowerHub.Domain;

namespace PowerHub.Application.Options;

/// <summary>
/// Checks the whole installation once, at start, and reports <b>every</b> problem, each naming its
/// entry by position and by name. A hub that started with half its configuration would publish
/// half an installation, and the missing meter would look like a meter that is switched off.
/// Disabled lines and devices are checked like enabled ones (a typo should surface when it is
/// made), except that a disabled line may have no host.
/// </summary>
internal sealed class PowerHubOptionsValidator(IMeterDriverRegistry drivers) : IValidateOptions<PowerHubOptions>
{
    public const int MinUnitId = 1;
    public const int MaxUnitId = 247;

    /// <summary>Shorter than this and a line is asked faster than any meter answers.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(100);

    public ValidateOptionsResult Validate(string? name, PowerHubOptions options)
    {
        var errors = Validate(options, drivers.TypeNames);
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    internal static IReadOnlyList<string> Validate(PowerHubOptions options, IReadOnlyCollection<string> supportedTypes)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        var lineNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var deviceKeys = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var lineIndex = 0; lineIndex < options.Lines.Count; lineIndex++)
        {
            var line = options.Lines[lineIndex];
            var lineLabel = Label("Lines", lineIndex, line.Name);

            ValidateLine(line, lineLabel, lineNames, errors);

            var unitIds = new Dictionary<int, string>();
            for (var deviceIndex = 0; deviceIndex < line.Devices.Count; deviceIndex++)
            {
                var device = line.Devices[deviceIndex];
                var deviceLabel = $"{lineLabel}.{Label("Devices", deviceIndex, device.Key)}";

                ValidateDevice(device, deviceLabel, deviceKeys, unitIds, supportedTypes, errors);
            }
        }

        return errors;
    }

    private static void ValidateLine(LineOptions line, string label, Dictionary<string, string> lineNames, List<string> errors)
    {
        var name = line.Name.Trim();
        if (name.Length == 0)
        {
            errors.Add($"{label}: Name is required.");
        }
        else if (!lineNames.TryAdd(name, label))
        {
            errors.Add($"{label}: Name '{name}' is already used by {lineNames[name]}.");
        }

        if (!string.Equals(line.Protocol, LineOptions.ModbusTcp, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{label}: Protocol '{line.Protocol}' is not supported. Supported: {LineOptions.ModbusTcp}.");
        }

        if (line.Enabled && string.IsNullOrWhiteSpace(line.Host))
        {
            errors.Add($"{label}: Host is required for an enabled line.");
        }

        if (line.Port is < 1 or > 65535)
        {
            errors.Add($"{label}: Port {line.Port} is not a port number (1 to 65535).");
        }

        if (line.PollInterval < MinInterval)
        {
            errors.Add($"{label}: PollInterval {line.PollInterval} is too short (at least {MinInterval}).");
        }

        if (line.SlowPollInterval is { } slow && slow <= TimeSpan.Zero)
        {
            errors.Add($"{label}: SlowPollInterval {slow} must be longer than zero. Leave it out to read every value every round.");
        }

        if (line.ResponseTimeout < MinInterval)
        {
            errors.Add($"{label}: ResponseTimeout {line.ResponseTimeout} is too short (at least {MinInterval}).");
        }

        if (line.OfflineRetryInterval <= TimeSpan.Zero)
        {
            errors.Add($"{label}: OfflineRetryInterval {line.OfflineRetryInterval} must be longer than zero.");
        }
    }

    private static void ValidateDevice(
        DeviceOptions device,
        string label,
        Dictionary<string, string> deviceKeys,
        Dictionary<int, string> unitIds,
        IReadOnlyCollection<string> supportedTypes,
        List<string> errors)
    {
        if (string.IsNullOrEmpty(device.Key))
        {
            errors.Add($"{label}: Key is required ({MeterKey.Rule}).");
        }
        else if (!MeterKey.IsValid(device.Key))
        {
            errors.Add($"{label}: Key '{device.Key}' is not valid ({MeterKey.Rule}).");
        }
        else if (!deviceKeys.TryAdd(device.Key, label))
        {
            errors.Add($"{label}: Key '{device.Key}' is already used by {deviceKeys[device.Key]}. A key is unique in the whole hub.");
        }

        var supported = supportedTypes.Count == 0 ? "none" : string.Join(", ", supportedTypes);
        if (string.IsNullOrWhiteSpace(device.Type))
        {
            errors.Add($"{label}: Type is required. Supported: {supported}.");
        }
        else if (!supportedTypes.Contains(device.Type.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            errors.Add($"{label}: Type '{device.Type}' is not supported. Supported: {supported}.");
        }

        if (device.UnitId is < MinUnitId or > MaxUnitId)
        {
            errors.Add($"{label}: UnitId {device.UnitId} is not a Modbus address ({MinUnitId} to {MaxUnitId}).");
        }
        else if (!unitIds.TryAdd(device.UnitId, Describe(device)))
        {
            errors.Add($"{label}: UnitId {device.UnitId} is already used by {unitIds[device.UnitId]}.");
        }
    }

    /// <summary><c>Lines[0] (line1)</c>, or <c>Lines[0]</c> for an entry without a name.</summary>
    private static string Label(string collection, int index, string name)
        => string.IsNullOrWhiteSpace(name) ? $"{collection}[{index}]" : $"{collection}[{index}] ({name.Trim()})";

    private static string Describe(DeviceOptions device)
        => string.IsNullOrWhiteSpace(device.Key) ? "a device without a key" : device.Key;
}
