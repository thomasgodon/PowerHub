using System.Collections.Frozen;
using PowerHub.Application.Board;
using PowerHub.Application.Outputs;
using PowerHub.Application.Quantities;
using PowerHub.Domain;

namespace PowerHub.Application.Dashboard;

/// <summary>
/// Builds the dashboard's snapshot from the meter board, the outputs' status and the hub's
/// version, as a pure function. The dashboard asks no meter anything: it shows what the hub
/// knows.
/// </summary>
internal static class HubSnapshotBuilder
{
    /// <summary>
    /// The values shown large on a device's card: what somebody standing at the distribution
    /// board checks first. A meter type that offers none of them simply has none.
    /// </summary>
    private static readonly FrozenSet<MeterQuantity> Primary =
    [
        MeterQuantity.Voltage,
        MeterQuantity.Current,
        MeterQuantity.ActivePower,
        MeterQuantity.ImportActiveEnergy,
        MeterQuantity.ExportActiveEnergy,
    ];

    public static HubSnapshot Build(
        IMeterBoard board,
        IEnumerable<IOutputStatus> outputs,
        string hubVersion,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(outputs);

        var meters = board.Meters.ToDictionary(meter => meter.Meter.Key);

        return new HubSnapshot(
            hubVersion,
            now,
            [.. outputs.Select(output => new OutputSnapshot(output.Name, output.Enabled, output.Active, output.Connected))],
            [
                .. board.Lines.Select(line => new LineSnapshot(
                    line.Line.Name,
                    line.Line.Endpoint,
                    line.Connected,
                    line.Line.PollInterval.TotalSeconds,
                    line.LastRoundDuration?.TotalSeconds,
                    line.Problem,
                    [.. line.Line.Meters.Where(meters.ContainsKey).Select(key => Device(meters[key]))])),
            ]);
    }

    private static DeviceSnapshot Device(MeterState state) => new(
        state.Meter.Key.Value,
        state.Meter.Name,
        state.Meter.Type,
        state.Meter.Manufacturer,
        state.Meter.Model,
        state.Meter.UnitId,
        state.Available,
        state.LastAnswered,
        state.Problem,
        Text(state.Identity.SerialNumber),
        Text(state.Identity.FirmwareVersion),
        [.. QuantityCatalogue.For(state.Meter.Quantities).Select(description => Value(description, state.Reading))]);

    private static ValueSnapshot Value(QuantityDescription description, MeterReading? reading)
    {
        // Unknown stays null. An unavailable device keeps its last reading on the board, and so
        // its last values here: the page says that they are old.
        double? value = reading is not null && reading.TryGet(description.Quantity, out var known) && known is { } number
            ? description.Round(number)
            : null;

        return new ValueSnapshot(description.Key, description.Name, description.Unit, value, description.Decimals, Primary.Contains(description.Quantity));
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
