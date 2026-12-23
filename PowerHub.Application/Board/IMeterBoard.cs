using System.Diagnostics.CodeAnalysis;
using PowerHub.Domain;

namespace PowerHub.Application.Board;

/// <summary>
/// The current state of every enabled meter and line, in memory. What the outputs read.
/// <para>
/// The board is filled from configuration when the hub starts, before any meter was asked
/// anything: an output can show or announce every configured meter at once, as "not yet reached".
/// Everything it returns is immutable and can be read from any thread.
/// </para>
/// </summary>
public interface IMeterBoard
{
    /// <summary>Every enabled line, in configuration order.</summary>
    IReadOnlyList<LineState> Lines { get; }

    /// <summary>Every enabled meter on an enabled line, in configuration order.</summary>
    IReadOnlyList<MeterState> Meters { get; }

    bool TryGetMeter(MeterKey key, [NotNullWhen(true)] out MeterState? state);

    /// <summary>Adds an observer. It is told about every change from now on, not about the current state.</summary>
    void Subscribe(IMeterBoardObserver observer);
}

/// <summary>
/// Told what changed on the board. An output.
/// <para>
/// Called on the thread of a line's poll loop, one call at a time per line but concurrently for
/// different lines. <b>Return quickly</b>: an observer that needs time (a network, a disk) takes
/// a note and does its work on a thread of its own. An exception is caught and logged; it does
/// not reach the poll loop or the other observers.
/// </para>
/// </summary>
public interface IMeterBoardObserver
{
    void MeterChanged(MeterState state);

    void LineChanged(LineState state);
}
