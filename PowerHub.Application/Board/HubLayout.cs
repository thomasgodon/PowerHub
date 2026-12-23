using PowerHub.Application.Meters;
using PowerHub.Application.Options;
using PowerHub.Domain;

namespace PowerHub.Application.Board;

/// <summary>
/// The installation as the hub works with it: the enabled lines, the enabled meters on each, and
/// each meter's driver. Built once from the (validated) options; the board and the poll loops
/// both start from it, so they cannot disagree about what exists.
/// </summary>
internal sealed class HubLayout
{
    private HubLayout(IReadOnlyList<LineLayout> lines)
    {
        Lines = lines;
    }

    public IReadOnlyList<LineLayout> Lines { get; }

    public static HubLayout From(PowerHubOptions options, IMeterDriverRegistry drivers)
    {
        var lines = new List<LineLayout>();

        // A disabled line or device does not exist for the rest of the hub.
        foreach (var line in options.Lines.Where(line => line.Enabled))
        {
            var meters = new List<MeterLayout>();
            foreach (var device in line.Devices.Where(device => device.Enabled))
            {
                if (!drivers.TryFind(device.Type, out var driver))
                {
                    // The validator refuses such a configuration before anything gets here.
                    throw new InvalidOperationException(
                        $"No driver for type '{device.Type}' of device '{device.Key}'.");
                }

                var info = new MeterInfo(
                    MeterKey.Parse(device.Key),
                    device.DisplayName,
                    driver.Type,
                    checked((byte)device.UnitId),
                    line.Name,
                    driver.Manufacturer,
                    driver.Model,
                    driver.Quantities);

                meters.Add(new MeterLayout(info, driver));
            }

            var lineInfo = new LineInfo(
                line.Name,
                line.Host.Trim(),
                line.Port,
                line.PollInterval,
                [.. meters.Select(meter => meter.Info.Key)]);

            lines.Add(new LineLayout(line, lineInfo, meters));
        }

        return new HubLayout(lines);
    }
}

internal sealed record LineLayout(LineOptions Options, LineInfo Info, IReadOnlyList<MeterLayout> Meters);

internal sealed record MeterLayout(MeterInfo Info, IMeterDriver Driver);
