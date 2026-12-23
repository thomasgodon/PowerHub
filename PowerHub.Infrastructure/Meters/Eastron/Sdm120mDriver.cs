using System.Buffers.Binary;
using System.Globalization;
using PowerHub.Application.Meters;
using PowerHub.Domain;

namespace PowerHub.Infrastructure.Meters.Eastron;

/// <summary>
/// Eastron SDM120 Modbus: a single-phase meter. Every address, format and unit here comes from
/// Eastron's "SDM120 Modbus Protocol Implementation V2.4" by way of the
/// <c>power-meter-modbus</c> skill's <c>references/eastron-sdm120m.md</c> (the skill is in the
/// repository <c>thomasgodon/claude-skills</c>). Keep the two in step: a register is added to
/// both.
/// <para>
/// Measurements are input registers holding 32-bit IEEE 754 floats, two registers each,
/// big-endian with the high word first. A request must start at an even address and ask for an
/// even number of registers, which every block below does.
/// </para>
/// </summary>
internal sealed class Sdm120mDriver : IMeterDriver
{
    /// <summary>The model code this meter reports in holding register 0xFC02.</summary>
    internal const string MeterCode = "0020";

    // Block A holds what changes from second to second. The others hold counters and averages
    // that the meter updates slowly by nature, and the mains frequency.
    internal static readonly RegisterBlock BlockA = new("A", RegisterTable.Input, 0x0000, 32, BlockCadence.Fast);
    internal static readonly RegisterBlock BlockB = new("B", RegisterTable.Input, 0x0046, 26, BlockCadence.Slow);
    internal static readonly RegisterBlock BlockC = new("C", RegisterTable.Input, 0x0102, 8, BlockCadence.Slow);
    internal static readonly RegisterBlock BlockD = new("D", RegisterTable.Input, 0x0156, 4, BlockCadence.Slow);

    // The identification registers are single 16-bit registers (the serial number is two), unlike
    // the float pairs of the measurements, so each is read on its own.
    internal static readonly RegisterBlock SerialNumberBlock = new("serial number", RegisterTable.Holding, 0xFC00, 2);
    internal static readonly RegisterBlock MeterCodeBlock = new("meter code", RegisterTable.Holding, 0xFC02, 1);
    internal static readonly RegisterBlock SoftwareVersionBlock = new("software version", RegisterTable.Holding, 0xFC03, 1);

    /// <summary>The meter reports reactive energy in kvarh; the hub's unit is varh.</summary>
    private const double KiloToBase = 1000;

    private static readonly Field[] Fields =
    [
        new(MeterQuantity.Voltage, 0x0000),
        new(MeterQuantity.Current, 0x0006),
        new(MeterQuantity.ActivePower, 0x000C),
        new(MeterQuantity.ApparentPower, 0x0012),
        new(MeterQuantity.ReactivePower, 0x0018),
        new(MeterQuantity.PowerFactor, 0x001E),
        new(MeterQuantity.Frequency, 0x0046),
        new(MeterQuantity.ImportActiveEnergy, 0x0048),
        new(MeterQuantity.ExportActiveEnergy, 0x004A),
        new(MeterQuantity.ImportReactiveEnergy, 0x004C, KiloToBase),
        new(MeterQuantity.ExportReactiveEnergy, 0x004E, KiloToBase),
        new(MeterQuantity.TotalPowerDemand, 0x0054),
        new(MeterQuantity.MaxTotalPowerDemand, 0x0056),
        new(MeterQuantity.ImportPowerDemand, 0x0058),
        new(MeterQuantity.MaxImportPowerDemand, 0x005A),
        new(MeterQuantity.ExportPowerDemand, 0x005C),
        new(MeterQuantity.MaxExportPowerDemand, 0x005E),
        new(MeterQuantity.CurrentDemand, 0x0102),
        new(MeterQuantity.MaxCurrentDemand, 0x0108),
        new(MeterQuantity.TotalActiveEnergy, 0x0156),
        new(MeterQuantity.TotalReactiveEnergy, 0x0158, KiloToBase),
    ];

    private static readonly RegisterBlock[] MeasurementBlocks = [BlockA, BlockB, BlockC, BlockD];

    private static readonly Dictionary<RegisterBlock, Field[]> FieldsByBlock = MeasurementBlocks.ToDictionary(
        block => block,
        block => Fields.Where(field => block.Contains(field.Address, Field.Registers)).ToArray());

    public string Type => "SDM120M";

    public string Manufacturer => "Eastron";

    public string Model => "SDM120M";

    public IReadOnlyList<MeterQuantity> Quantities { get; } = [.. Fields.Select(field => field.Quantity).Order()];

    public IReadOnlyList<RegisterBlock> Blocks => MeasurementBlocks;

    public IReadOnlyList<RegisterBlock> IdentificationBlocks { get; } =
        [SerialNumberBlock, MeterCodeBlock, SoftwareVersionBlock];

    public string? ExpectedModelCode => MeterCode;

    public IReadOnlyList<MeterQuantity> QuantitiesIn(RegisterBlock block)
        => [.. FieldsOf(block).Select(field => field.Quantity)];

    public IReadOnlyList<KeyValuePair<MeterQuantity, double?>> Decode(RegisterBlock block, ReadOnlySpan<byte> data)
    {
        var fields = FieldsOf(block);
        if (data.Length != block.ByteCount)
        {
            throw new ArgumentException(
                $"Block {block} is {block.ByteCount} bytes, but {data.Length} bytes were given.", nameof(data));
        }

        var values = new KeyValuePair<MeterQuantity, double?>[fields.Length];
        for (var index = 0; index < fields.Length; index++)
        {
            var field = fields[index];
            var offset = (field.Address - block.Start) * 2;
            var raw = BinaryPrimitives.ReadSingleBigEndian(data.Slice(offset, Field.Registers * 2));

            // A value that is not a finite number is unknown, never zero. Widen before scaling.
            double? value = float.IsFinite(raw) ? raw * field.Scale : null;
            values[index] = new KeyValuePair<MeterQuantity, double?>(field.Quantity, value);
        }

        return values;
    }

    public MeterIdentity DecodeIdentity(IReadOnlyDictionary<RegisterBlock, ReadOnlyMemory<byte>> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);

        string? serialNumber = null;
        if (TryGet(blocks, SerialNumberBlock, out var serial))
        {
            serialNumber = BinaryPrimitives.ReadUInt32BigEndian(serial).ToString(CultureInfo.InvariantCulture);
        }

        return new MeterIdentity(
            serialNumber,
            TryGet(blocks, MeterCodeBlock, out var code) ? Hex(code) : null,
            TryGet(blocks, SoftwareVersionBlock, out var version) ? Hex(version) : null);
    }

    private static Field[] FieldsOf(RegisterBlock block)
        => FieldsByBlock.TryGetValue(block, out var fields)
            ? fields
            : throw new ArgumentException($"{block} is not a measurement block of the SDM120M.", nameof(block));

    private static bool TryGet(
        IReadOnlyDictionary<RegisterBlock, ReadOnlyMemory<byte>> blocks, RegisterBlock block, out ReadOnlySpan<byte> data)
    {
        if (blocks.TryGetValue(block, out var memory) && memory.Length == block.ByteCount)
        {
            data = memory.Span;
            return true;
        }

        data = default;
        return false;
    }

    /// <summary>One register as four hex digits, the way the vendor's document writes these values.</summary>
    private static string Hex(ReadOnlySpan<byte> register)
        => BinaryPrimitives.ReadUInt16BigEndian(register).ToString("X4", CultureInfo.InvariantCulture);

    /// <param name="Quantity">What the value is.</param>
    /// <param name="Address">The zero-based address of its first register.</param>
    /// <param name="Scale">The factor from the meter's unit to the hub's unit.</param>
    private readonly record struct Field(MeterQuantity Quantity, ushort Address, double Scale = 1)
    {
        /// <summary>Every measurement of this meter is a float in two registers.</summary>
        public const int Registers = 2;
    }
}
