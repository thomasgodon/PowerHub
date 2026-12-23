using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PowerHub.Application.Board;
using PowerHub.Application.Dashboard;
using PowerHub.Application.Meters;
using PowerHub.Application.Options;
using PowerHub.Application.Outputs;
using PowerHub.Domain;
using PowerHub.Infrastructure.Meters.Eastron;

namespace PowerHub.Tests.Fakes;

/// <summary>An output whose status a test sets.</summary>
internal sealed class FakeOutputStatus(string name = "MQTT") : IOutputStatus
{
    public string Name { get; } = name;

    public bool Enabled { get; set; } = true;

    public bool Active { get; set; } = true;

    public bool Connected { get; set; } = true;
}

/// <summary>
/// The dashboard's feed on the real board with the real meter type, a fake clock and an output
/// whose status the test sets. Lines are <c>line1</c>, <c>line2</c> …; meters are numbered
/// through all lines: <c>meter1</c>, <c>meter2</c> …, named "Meter N", with unit id N.
/// </summary>
internal sealed class DashboardRig
{
    public const string Version = "1.2.3";

    public static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <param name="metersPerLine">One number per line: how many meters it has. None: a hub without a line.</param>
    public DashboardRig(params int[] metersPerLine)
    {
        var number = 0;
        var lines = metersPerLine.Select((count, index) => new LineOptions
        {
            Name = $"line{index + 1}",
            Host = $"gateway{index + 1}.example.lan",
            PollInterval = TimeSpan.FromSeconds(1),
            Devices =
            [
                .. Enumerable.Range(0, count).Select(_ =>
                {
                    number++;
                    return new DeviceOptions { Key = $"meter{number}", Name = $"Meter {number}", Type = "SDM120M", UnitId = number };
                }),
            ],
        }).ToList();

        var layout = HubLayout.From(new PowerHubOptions { Lines = lines }, new MeterDriverRegistry([new Sdm120mDriver()]));
        Board = new MeterBoard(layout, new RecordingLogger<MeterBoard>());
        Feed = new DashboardFeed(Board, Outputs, Time, Version);
        Board.Subscribe(Feed);
    }

    public FakeTimeProvider Time { get; } = new(Start);

    public MeterBoard Board { get; }

    public List<IOutputStatus> Outputs { get; } = [new FakeOutputStatus()];

    public FakeOutputStatus Mqtt => (FakeOutputStatus)Outputs[0];

    public DashboardFeed Feed { get; }

    public static MeterKey Key(int number) => MeterKey.Parse($"meter{number}");

    /// <summary>The snapshot of this moment, as the records the JSON is written from.</summary>
    public HubSnapshot Snapshot() => HubSnapshotBuilder.Build(Board, Outputs, Version, Time.GetUtcNow());

    /// <summary>A meter answered: a new reading on the board. Quantities that are not given are unknown.</summary>
    public MeterState Answer(int meter, params (MeterQuantity Quantity, double? Value)[] values)
    {
        var now = Time.GetUtcNow();
        return Board.Update(Key(meter), state =>
        {
            var given = values.ToDictionary(value => value.Quantity, value => value.Value);
            var reading = new MeterReading(
                state.Meter.Key,
                now,
                state.Meter.Quantities.Select(quantity => KeyValuePair.Create(quantity, given.GetValueOrDefault(quantity))));

            return state with { Reading = reading, Available = true, LastAnswered = now, Problem = null };
        });
    }

    /// <summary>Everything that waits in a listener's queue, parsed, oldest first.</summary>
    public static List<JsonElement> Read(IDashboardSubscription subscription)
    {
        var snapshots = new List<JsonElement>();
        while (subscription.Snapshots.TryRead(out var json))
        {
            using var document = JsonDocument.Parse(json);
            snapshots.Add(document.RootElement.Clone());
        }

        return snapshots;
    }
}
