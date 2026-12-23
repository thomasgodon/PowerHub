using PowerHub.Application.Lines;
using PowerHub.Application.Meters;
using PowerHub.Domain;
using PowerHub.Tests.Fakes;
using static PowerHub.Tests.Fakes.FakeMeterDriver;

namespace PowerHub.Tests.Polling;

/// <summary>
/// Who a meter is: read when it is first reached and again when it comes back, and never in the
/// way of its values.
/// </summary>
public class IdentificationTests
{
    /// <summary>A meter with serial number 4711 and the model code its type expects.</summary>
    private static BlockReadResult Identified(RegisterBlock block, ushort serial = 4711, ushort model = 0)
        => block == SerialBlock ? BlockReadResult.Success(Registers(serial))
            : block == ModelBlock ? BlockReadResult.Success(Registers(model))
            : FakeLineClient.Zeros(block);

    [Fact]
    public async Task The_identification_is_on_the_board_together_with_the_first_reading()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Unit(1, block => Identified(block));

        await rig.Round();

        // After the first block, which shows that the meter is there, and before the rest.
        Assert.Equal(["1:A", "1:serial number", "1:model code", "1:B", "1:C", "1:D"], rig.Client.Trace);

        var announced = Assert.Single(rig.Observer.MeterChanges);
        Assert.NotNull(announced.Reading);
        Assert.Equal("4711", announced.Identity.SerialNumber);
        Assert.Equal("0000", announced.Identity.ModelCode);
        Assert.Null(announced.Identity.FirmwareVersion); // this meter type has none
    }

    [Fact]
    public async Task The_identification_is_read_once_not_every_round()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Unit(1, block => Identified(block));

        await rig.Rounds(10);

        Assert.Single(rig.Client.Requests, request => request.Block == SerialBlock);
        Assert.Equal("4711", rig.Meter(1).Identity.SerialNumber);
    }

    [Fact]
    public async Task A_meter_that_is_not_there_costs_one_timeout_also_when_its_identification_is_due()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Silent(1);

        await rig.Round();

        Assert.Equal(["1:A"], rig.Client.Trace);
        Assert.True(rig.Meter(1).Identity.IsUnknown);
    }

    [Fact]
    public async Task The_identification_is_read_again_when_a_meter_comes_back_after_being_unavailable()
    {
        var rig = PollingRig.WithMeters(1, offlineRetryInterval: TimeSpan.FromSeconds(5));
        rig.Client.Unit(1, block => Identified(block, serial: 1));
        await rig.Round();

        rig.Client.Silent(1);
        await rig.Rounds(3);
        Assert.False(rig.Meter(1).Available);
        Assert.Equal("1", rig.Meter(1).Identity.SerialNumber); // still what was last known

        // The meter was replaced by another one at the same address.
        rig.Client.Unit(1, block => Identified(block, serial: 2));
        rig.Time.Advance(TimeSpan.FromSeconds(5));
        rig.Observer.Clear();
        await rig.Round();

        var announced = Assert.Single(rig.Observer.MeterChanges);
        Assert.True(announced.Available);
        Assert.Equal("2", announced.Identity.SerialNumber);
    }

    [Fact]
    public async Task A_round_that_is_missed_does_not_cause_a_new_identification()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Unit(1, block => Identified(block));
        await rig.Round();

        rig.Client.Silent(1);
        await rig.Rounds(2);
        rig.Client.Unit(1, block => Identified(block));
        await rig.Rounds(2);

        Assert.Single(rig.Client.Requests, request => request.Block == SerialBlock);
    }

    [Fact]
    public async Task A_meter_that_does_not_answer_its_identification_still_delivers_readings()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Unit(1, block => block.Table == RegisterTable.Holding
            ? BlockReadResult.NoAnswer()
            : BlockReadResult.Success(Registers(230, 5)[..block.ByteCount]));

        await rig.Rounds(5);

        var meter = rig.Meter(1);
        Assert.True(meter.Available);
        Assert.Null(meter.Problem);
        Assert.True(meter.Identity.IsUnknown);
        Assert.Equal(230d, meter.Reading![MeterQuantity.Voltage]);
        Assert.Equal(230d, meter.Reading[MeterQuantity.TotalActiveEnergy]);

        // One timeout, once: the rest of the identification is not waited for, and it is not
        // tried again every round.
        Assert.Single(rig.Client.Requests, request => request.Block == SerialBlock);
        Assert.DoesNotContain(rig.Client.Requests, request => request.Block == ModelBlock);
        Assert.Empty(rig.Log.Warnings);
    }

    [Fact]
    public async Task An_identification_register_the_meter_refuses_leaves_its_part_unknown()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Unit(1, block => block == SerialBlock ? BlockReadResult.DeviceException(2) : Identified(block, model: 0));

        await rig.Rounds(3);

        var meter = rig.Meter(1);
        Assert.Null(meter.Identity.SerialNumber);
        Assert.Equal("0000", meter.Identity.ModelCode);
        Assert.Null(meter.Problem); // not a problem of the meter's values
        Assert.Empty(rig.Log.Warnings);
        Assert.Single(rig.Client.Requests, request => request.Block == SerialBlock);
    }

    [Fact]
    public async Task A_model_code_that_is_not_the_types_is_warned_about_once_and_the_meter_is_still_read()
    {
        var rig = PollingRig.WithMeters(1, offlineRetryInterval: TimeSpan.FromSeconds(5));
        rig.Client.Unit(1, block => Identified(block, model: 0x0042));

        await rig.Rounds(3);

        var warning = Assert.Single(rig.Log.Warnings);
        Assert.Contains("meter1", warning);
        Assert.Contains("model code 0042", warning);
        Assert.Contains("a FAKE reports 0000", warning);
        Assert.True(rig.Meter(1).Available);
        Assert.NotNull(rig.Meter(1).Reading);
        Assert.Equal("0042", rig.Meter(1).Identity.ModelCode);

        // Not again when the same meter comes back after being away.
        rig.Client.Silent(1);
        await rig.Rounds(3);
        rig.Client.Unit(1, block => Identified(block, model: 0x0042));
        rig.Time.Advance(TimeSpan.FromSeconds(5));
        await rig.Round();

        Assert.True(rig.Meter(1).Available);
        Assert.Single(rig.Log.Warnings, message => message.Contains("model code"));
    }

    [Fact]
    public async Task The_expected_model_code_is_not_warned_about()
    {
        var rig = PollingRig.WithMeters(1);
        rig.Client.Unit(1, block => Identified(block));

        await rig.Rounds(3);

        Assert.Empty(rig.Log.Warnings);
    }

    [Fact]
    public async Task A_connection_that_breaks_during_the_identification_takes_the_line_down_and_asks_again_later()
    {
        var rig = PollingRig.WithMeters(2);
        var broken = true;
        rig.Client.Unit(1, block => broken && block == SerialBlock
            ? BlockReadResult.ConnectionFailed("connection reset")
            : Identified(block));

        await rig.Round();

        Assert.Equal(["1:A", "1:serial number"], rig.Client.Trace);
        Assert.False(rig.Line.Connected);
        Assert.Equal("connection reset", rig.Meter(2).Problem);
        Assert.True(rig.Meter(1).Identity.IsUnknown);

        broken = false;
        await rig.Round();

        Assert.Equal("4711", rig.Meter(1).Identity.SerialNumber);
        Assert.True(rig.Line.Connected);
    }
}
