using System.Buffers.Binary;
using PowerHub.Application.Meters;
using PowerHub.Domain;

namespace PowerHub.Tests.Fakes;

/// <summary>
/// A meter type for tests of everything that is not a register map: four small blocks, every
/// value one register holding a whole number.
/// <code>
/// A  input 0x0000 × 2  fast   voltage, current
/// B  input 0x0010 × 1  slow   import active energy
/// C  input 0x0020 × 1  slow   frequency
/// D  input 0x0030 × 1  slow   total active energy
/// identification: holding 0x0100 × 1 (serial number), 0x0101 × 1 (model code, expected 0000)
/// </code>
/// A line that answers everything with zeros is therefore a line of well-behaved fake meters.
/// </summary>
internal sealed class FakeMeterDriver : IMeterDriver
{
    public const string TypeName = "FAKE";

    public static readonly RegisterBlock BlockA = new("A", RegisterTable.Input, 0x0000, 2);
    public static readonly RegisterBlock BlockB = new("B", RegisterTable.Input, 0x0010, 1, BlockCadence.Slow);
    public static readonly RegisterBlock BlockC = new("C", RegisterTable.Input, 0x0020, 1, BlockCadence.Slow);
    public static readonly RegisterBlock BlockD = new("D", RegisterTable.Input, 0x0030, 1, BlockCadence.Slow);
    public static readonly RegisterBlock SerialBlock = new("serial number", RegisterTable.Holding, 0x0100, 1);
    public static readonly RegisterBlock ModelBlock = new("model code", RegisterTable.Holding, 0x0101, 1);

    private static readonly Dictionary<RegisterBlock, MeterQuantity[]> Map = new()
    {
        [BlockA] = [MeterQuantity.Voltage, MeterQuantity.Current],
        [BlockB] = [MeterQuantity.ImportActiveEnergy],
        [BlockC] = [MeterQuantity.Frequency],
        [BlockD] = [MeterQuantity.TotalActiveEnergy],
    };

    /// <summary>Set to make <see cref="Decode"/> fail, as a defective driver would.</summary>
    public string? Defect { get; set; }

    public string Type => TypeName;

    public string Manufacturer => "Fake Meters";

    public string Model => "FM-1";

    public IReadOnlyList<MeterQuantity> Quantities { get; } = [.. Map.Values.SelectMany(quantities => quantities)];

    public IReadOnlyList<RegisterBlock> Blocks { get; } = [BlockA, BlockB, BlockC, BlockD];

    public IReadOnlyList<RegisterBlock> IdentificationBlocks { get; } = [SerialBlock, ModelBlock];

    public string? ExpectedModelCode => "0000";

    public IReadOnlyList<MeterQuantity> QuantitiesIn(RegisterBlock block) => Map[block];

    public IReadOnlyList<KeyValuePair<MeterQuantity, double?>> Decode(RegisterBlock block, ReadOnlySpan<byte> data)
    {
        if (Defect is not null)
        {
            throw new InvalidOperationException(Defect);
        }

        var quantities = Map[block];
        var values = new KeyValuePair<MeterQuantity, double?>[quantities.Length];
        for (var index = 0; index < quantities.Length; index++)
        {
            values[index] = new(quantities[index], BinaryPrimitives.ReadUInt16BigEndian(data.Slice(index * 2, 2)));
        }

        return values;
    }

    public MeterIdentity DecodeIdentity(IReadOnlyDictionary<RegisterBlock, ReadOnlyMemory<byte>> blocks)
    {
        string? Read(RegisterBlock block, string format) => blocks.TryGetValue(block, out var data)
            ? BinaryPrimitives.ReadUInt16BigEndian(data.Span).ToString(format)
            : null;

        return new MeterIdentity(Read(SerialBlock, "D"), Read(ModelBlock, "X4"), null);
    }

    /// <summary>The bytes of a block whose registers hold these numbers.</summary>
    public static byte[] Registers(params ushort[] values)
    {
        var data = new byte[values.Length * 2];
        for (var index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(index * 2, 2), values[index]);
        }

        return data;
    }
}
