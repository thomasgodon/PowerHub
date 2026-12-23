using PowerHub.Domain;

namespace PowerHub.Application.Meters;

/// <summary>
/// The knowledge of one meter type: which registers to read and what they mean.
/// <para>
/// A driver is <b>pure</b>. It does no I/O and holds no state: the line client reads the blocks
/// and hands the driver the raw bytes in wire order (two bytes per register, as received). That
/// split makes the part most likely to be wrong, a register map, the part that is easiest to
/// test, straight from the bytes in the vendor's document.
/// </para>
/// </summary>
public interface IMeterDriver
{
    /// <summary>The value of the <c>Type</c> option that selects this driver.</summary>
    string Type { get; }

    /// <summary>The manufacturer, for the device information of the outputs.</summary>
    string Manufacturer { get; }

    /// <summary>The model, for the device information of the outputs.</summary>
    string Model { get; }

    /// <summary>Every quantity this meter type offers, in the order outputs should show them.</summary>
    IReadOnlyList<MeterQuantity> Quantities { get; }

    /// <summary>The blocks that hold the measurements.</summary>
    IReadOnlyList<RegisterBlock> Blocks { get; }

    /// <summary>The blocks that hold the meter's identification; empty when the type has none.</summary>
    IReadOnlyList<RegisterBlock> IdentificationBlocks { get; }

    /// <summary>
    /// The model code a meter of this type reports in its identification, or <c>null</c> when the
    /// type reports none. A different code means the wrong type is configured.
    /// </summary>
    string? ExpectedModelCode { get; }

    /// <summary>The quantities whose registers lie in a block of <see cref="Blocks"/>.</summary>
    IReadOnlyList<MeterQuantity> QuantitiesIn(RegisterBlock block);

    /// <summary>
    /// Decodes one block of <see cref="Blocks"/>: one entry per quantity in the block, with
    /// <c>null</c> for a value the meter did not deliver as a finite number.
    /// </summary>
    /// <param name="block">The block that was read.</param>
    /// <param name="data">Its registers as received: <see cref="RegisterBlock.ByteCount"/> bytes.</param>
    IReadOnlyList<KeyValuePair<MeterQuantity, double?>> Decode(RegisterBlock block, ReadOnlySpan<byte> data);

    /// <summary>
    /// Decodes the identification from whichever of <see cref="IdentificationBlocks"/> could be
    /// read. A block that is missing leaves its part of the identity unknown.
    /// </summary>
    MeterIdentity DecodeIdentity(IReadOnlyDictionary<RegisterBlock, ReadOnlyMemory<byte>> blocks);
}
