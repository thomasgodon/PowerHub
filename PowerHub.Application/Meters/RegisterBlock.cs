namespace PowerHub.Application.Meters;

/// <summary>Which of a meter's two register tables a block is in. They are separate address spaces.</summary>
public enum RegisterTable
{
    /// <summary>Input registers, read with function code 04. Usually the measurements.</summary>
    Input,

    /// <summary>Holding registers, read with function code 03. Usually settings and identification.</summary>
    Holding,
}

/// <summary>How often a block is read.</summary>
public enum BlockCadence
{
    /// <summary>Every round: what changes from second to second.</summary>
    Fast,

    /// <summary>Once per slow interval: counters and averages that change slowly by nature.</summary>
    Slow,
}

/// <summary>
/// A run of adjacent registers that is read in one request.
/// </summary>
/// <param name="Name">A short name for logs and status texts, for example <c>A</c>.</param>
/// <param name="Table">The register table.</param>
/// <param name="Start">The zero-based address of the first register, as it goes on the wire.</param>
/// <param name="Count">The number of 16-bit registers.</param>
/// <param name="Cadence">How often the block is read.</param>
public sealed record RegisterBlock(
    string Name,
    RegisterTable Table,
    ushort Start,
    ushort Count,
    BlockCadence Cadence = BlockCadence.Fast)
{
    /// <summary>The number of bytes a successful read of this block returns.</summary>
    public int ByteCount => Count * 2;

    /// <summary>Whether a register address lies in this block.</summary>
    public bool Contains(ushort address, int registers = 1)
        => address >= Start && address + registers <= Start + Count;

    public override string ToString() => $"{Name} ({Table} 0x{Start:X4}, {Count} registers)";
}
