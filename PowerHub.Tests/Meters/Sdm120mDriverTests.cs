using System.Buffers.Binary;
using PowerHub.Application.Meters;
using PowerHub.Domain;
using PowerHub.Infrastructure.Meters.Eastron;

namespace PowerHub.Tests.Meters;

/// <summary>
/// The SDM120M register map, checked against Eastron's "SDM120 Modbus Protocol Implementation
/// V2.4" (see the <c>power-meter-modbus</c> skill's <c>references/eastron-sdm120m.md</c>). The addresses in
/// <see cref="Map"/> are written out here a second time on purpose: a typo in the driver must not
/// be able to hide behind the same typo in its test.
/// </summary>
public class Sdm120mDriverTests
{
    private static readonly Sdm120mDriver Driver = new();

    /// <summary>Quantity, zero-based input register address, factor from the meter's unit to the hub's.</summary>
    public static readonly TheoryData<MeterQuantity, int, double> Map = new()
    {
        { MeterQuantity.Voltage, 0x0000, 1 },
        { MeterQuantity.Current, 0x0006, 1 },
        { MeterQuantity.ActivePower, 0x000C, 1 },
        { MeterQuantity.ApparentPower, 0x0012, 1 },
        { MeterQuantity.ReactivePower, 0x0018, 1 },
        { MeterQuantity.PowerFactor, 0x001E, 1 },
        { MeterQuantity.Frequency, 0x0046, 1 },
        { MeterQuantity.ImportActiveEnergy, 0x0048, 1 },
        { MeterQuantity.ExportActiveEnergy, 0x004A, 1 },
        { MeterQuantity.ImportReactiveEnergy, 0x004C, 1000 },
        { MeterQuantity.ExportReactiveEnergy, 0x004E, 1000 },
        { MeterQuantity.TotalPowerDemand, 0x0054, 1 },
        { MeterQuantity.MaxTotalPowerDemand, 0x0056, 1 },
        { MeterQuantity.ImportPowerDemand, 0x0058, 1 },
        { MeterQuantity.MaxImportPowerDemand, 0x005A, 1 },
        { MeterQuantity.ExportPowerDemand, 0x005C, 1 },
        { MeterQuantity.MaxExportPowerDemand, 0x005E, 1 },
        { MeterQuantity.CurrentDemand, 0x0102, 1 },
        { MeterQuantity.MaxCurrentDemand, 0x0108, 1 },
        { MeterQuantity.TotalActiveEnergy, 0x0156, 1 },
        { MeterQuantity.TotalReactiveEnergy, 0x0158, 1000 },
    };

    // --- what the driver says about itself ---

    [Fact]
    public void It_describes_the_meter()
    {
        Assert.Equal("SDM120M", Driver.Type);
        Assert.Equal("Eastron", Driver.Manufacturer);
        Assert.Equal("SDM120M", Driver.Model);
        Assert.Equal("0020", Driver.ExpectedModelCode);
    }

    [Fact]
    public void It_offers_the_21_values_of_the_protocol_document()
    {
        Assert.Equal(21, Driver.Quantities.Count);
        Assert.Equal(Driver.Quantities.Count, Driver.Quantities.Distinct().Count());
        Assert.Equal(Map.Select(row => (MeterQuantity)row[0]).Order(), Driver.Quantities.Order());
    }

    [Fact]
    public void Every_measurement_block_starts_and_ends_on_a_whole_float()
    {
        // The meter answers a request that starts or ends in the middle of a float with an error.
        foreach (var block in Driver.Blocks)
        {
            Assert.Equal(RegisterTable.Input, block.Table);
            Assert.True(block.Start % 2 == 0, $"block {block} starts at an odd address");
            Assert.True(block.Count % 2 == 0, $"block {block} has an odd number of registers");
            Assert.InRange(block.Count, 2, 80);
        }
    }

    [Fact]
    public void Only_block_A_is_read_every_round()
    {
        Assert.Equal(
            [("A", BlockCadence.Fast), ("B", BlockCadence.Slow), ("C", BlockCadence.Slow), ("D", BlockCadence.Slow)],
            Driver.Blocks.Select(block => (block.Name, block.Cadence)));

        Assert.Equal(
            [
                MeterQuantity.Voltage, MeterQuantity.Current, MeterQuantity.ActivePower,
                MeterQuantity.ApparentPower, MeterQuantity.ReactivePower, MeterQuantity.PowerFactor,
            ],
            Driver.QuantitiesIn(Sdm120mDriver.BlockA));
    }

    [Fact]
    public void Every_quantity_is_in_exactly_one_block()
    {
        var inBlocks = Driver.Blocks.SelectMany(Driver.QuantitiesIn).ToArray();

        Assert.Equal(inBlocks.Length, inBlocks.Distinct().Count());
        Assert.Equal(Driver.Quantities.Order(), inBlocks.Order());
    }

    // --- decoding ---

    [Fact]
    public void The_example_of_the_protocol_document_decodes_to_230_2_volts()
    {
        // Response to "read input register 30001": 01 04 04 43 66 33 34 1B 38.
        var data = new byte[Sdm120mDriver.BlockA.ByteCount];
        new byte[] { 0x43, 0x66, 0x33, 0x34 }.CopyTo(data, 0);

        var voltage = Decode(Sdm120mDriver.BlockA, data)[MeterQuantity.Voltage];

        Assert.NotNull(voltage);
        Assert.Equal(230.2, voltage.Value, precision: 4);
    }

    [Theory]
    [MemberData(nameof(Map))]
    public void Each_quantity_is_decoded_from_its_own_address(MeterQuantity quantity, int address, double scale)
    {
        // Every register pair of every block holds a different number, derived from its address,
        // so a quantity read from a neighbouring address gets a recognisably wrong value.
        var decoded = new Dictionary<MeterQuantity, double?>();
        foreach (var block in Driver.Blocks)
        {
            foreach (var (key, value) in Driver.Decode(block, FillWithAddresses(block)))
            {
                decoded.Add(key, value);
            }
        }

        Assert.Equal(ValueAt(address) * scale, decoded[quantity]);
    }

    [Fact]
    public void Reactive_energy_is_converted_from_kvarh_to_varh()
    {
        var data = new byte[Sdm120mDriver.BlockB.ByteCount];
        WriteFloat(data, Sdm120mDriver.BlockB, 0x004C, 1.25f);

        var values = Decode(Sdm120mDriver.BlockB, data);

        Assert.Equal(1250d, values[MeterQuantity.ImportReactiveEnergy]);
    }

    [Fact]
    public void Active_energy_stays_in_kwh()
    {
        var data = new byte[Sdm120mDriver.BlockB.ByteCount];
        WriteFloat(data, Sdm120mDriver.BlockB, 0x0048, 1.25f);

        var values = Decode(Sdm120mDriver.BlockB, data);

        Assert.Equal(1.25d, values[MeterQuantity.ImportActiveEnergy]);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void A_value_that_is_not_a_finite_number_is_unknown_not_zero(float raw)
    {
        var data = new byte[Sdm120mDriver.BlockA.ByteCount];
        WriteFloat(data, Sdm120mDriver.BlockA, 0x000C, raw);
        WriteFloat(data, Sdm120mDriver.BlockA, 0x0000, 230f);

        var values = Decode(Sdm120mDriver.BlockA, data);

        Assert.True(values.ContainsKey(MeterQuantity.ActivePower));
        Assert.Null(values[MeterQuantity.ActivePower]);
        Assert.Equal(230d, values[MeterQuantity.Voltage]);
    }

    [Fact]
    public void A_zero_from_the_meter_is_a_zero()
    {
        var values = Decode(Sdm120mDriver.BlockA, new byte[Sdm120mDriver.BlockA.ByteCount]);

        Assert.Equal(0d, values[MeterQuantity.ActivePower]);
    }

    [Fact]
    public void A_negative_power_keeps_its_sign()
    {
        var data = new byte[Sdm120mDriver.BlockA.ByteCount];
        WriteFloat(data, Sdm120mDriver.BlockA, 0x000C, -412.5f);

        Assert.Equal(-412.5d, Decode(Sdm120mDriver.BlockA, data)[MeterQuantity.ActivePower]);
    }

    [Fact]
    public void A_block_decodes_only_its_own_quantities()
    {
        var values = Decode(Sdm120mDriver.BlockD, new byte[Sdm120mDriver.BlockD.ByteCount]);

        Assert.Equal(
            [MeterQuantity.TotalActiveEnergy, MeterQuantity.TotalReactiveEnergy],
            values.Keys.Order());
    }

    [Fact]
    public void Data_of_the_wrong_length_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Driver.Decode(Sdm120mDriver.BlockA, new byte[10]));
    }

    [Fact]
    public void A_block_of_another_meter_is_refused()
    {
        var foreign = new RegisterBlock("X", RegisterTable.Input, 0x0000, 32);

        Assert.Throws<ArgumentException>(() => Driver.Decode(foreign, new byte[foreign.ByteCount]));
        Assert.Throws<ArgumentException>(() => Driver.QuantitiesIn(foreign));
    }

    // --- identification ---

    [Fact]
    public void The_identification_registers_are_the_documented_ones()
    {
        Assert.Equal(
            [
                new RegisterBlock("serial number", RegisterTable.Holding, 0xFC00, 2),
                new RegisterBlock("meter code", RegisterTable.Holding, 0xFC02, 1),
                new RegisterBlock("software version", RegisterTable.Holding, 0xFC03, 1),
            ],
            Driver.IdentificationBlocks);
    }

    [Fact]
    public void The_identity_is_decoded_from_the_three_registers()
    {
        var identity = Driver.DecodeIdentity(new Dictionary<RegisterBlock, ReadOnlyMemory<byte>>
        {
            [Sdm120mDriver.SerialNumberBlock] = new byte[] { 0x01, 0x23, 0x45, 0x67 },
            [Sdm120mDriver.MeterCodeBlock] = new byte[] { 0x00, 0x20 },
            [Sdm120mDriver.SoftwareVersionBlock] = new byte[] { 0x01, 0x0A },
        });

        Assert.Equal("19088743", identity.SerialNumber); // 0x01234567, unsigned 32-bit, high word first
        Assert.Equal("0020", identity.ModelCode);
        Assert.Equal(Driver.ExpectedModelCode, identity.ModelCode);
        Assert.Equal("010A", identity.FirmwareVersion);
    }

    [Fact]
    public void A_serial_number_above_the_signed_range_is_not_negative()
    {
        var identity = Driver.DecodeIdentity(new Dictionary<RegisterBlock, ReadOnlyMemory<byte>>
        {
            [Sdm120mDriver.SerialNumberBlock] = new byte[] { 0xFF, 0xFF, 0xFF, 0xFE },
        });

        Assert.Equal("4294967294", identity.SerialNumber);
    }

    [Fact]
    public void A_missing_identification_block_leaves_its_part_unknown()
    {
        var identity = Driver.DecodeIdentity(new Dictionary<RegisterBlock, ReadOnlyMemory<byte>>
        {
            [Sdm120mDriver.MeterCodeBlock] = new byte[] { 0x00, 0x20 },
        });

        Assert.Null(identity.SerialNumber);
        Assert.Equal("0020", identity.ModelCode);
        Assert.Null(identity.FirmwareVersion);
        Assert.False(identity.IsUnknown);
    }

    [Fact]
    public void No_identification_at_all_is_an_unknown_identity()
    {
        var identity = Driver.DecodeIdentity(new Dictionary<RegisterBlock, ReadOnlyMemory<byte>>());

        Assert.True(identity.IsUnknown);
        Assert.Equal(MeterIdentity.Unknown, identity);
    }

    // --- helpers ---

    private static Dictionary<MeterQuantity, double?> Decode(RegisterBlock block, byte[] data)
        => Driver.Decode(block, data).ToDictionary(pair => pair.Key, pair => pair.Value);

    /// <summary>The number a test puts in the register pair at an address: exact as a float.</summary>
    private static double ValueAt(int address) => 1000 + address;

    private static byte[] FillWithAddresses(RegisterBlock block)
    {
        var data = new byte[block.ByteCount];
        for (var address = block.Start; address < block.Start + block.Count; address += 2)
        {
            WriteFloat(data, block, address, (float)ValueAt(address));
        }

        return data;
    }

    private static void WriteFloat(byte[] data, RegisterBlock block, int address, float value)
        => BinaryPrimitives.WriteSingleBigEndian(data.AsSpan((address - block.Start) * 2, 4), value);
}
