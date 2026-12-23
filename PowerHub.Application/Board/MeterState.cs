using PowerHub.Domain;

namespace PowerHub.Application.Board;

/// <summary>What is known about a meter from configuration and from its driver. Never changes while the hub runs.</summary>
/// <param name="Key">The meter's stable name inside the hub.</param>
/// <param name="Name">What a person calls the meter.</param>
/// <param name="Type">The meter type, as its driver spells it.</param>
/// <param name="UnitId">The meter's Modbus address on its line.</param>
/// <param name="Line">The name of the line the meter is on.</param>
/// <param name="Manufacturer">From the driver.</param>
/// <param name="Model">From the driver.</param>
/// <param name="Quantities">Every quantity the meter type offers, in the driver's order.</param>
public sealed record MeterInfo(
    MeterKey Key,
    string Name,
    string Type,
    byte UnitId,
    string Line,
    string Manufacturer,
    string Model,
    IReadOnlyList<MeterQuantity> Quantities);

/// <summary>
/// The current state of one meter. Immutable: a change is a new state on the board.
/// </summary>
/// <param name="Meter">The meter.</param>
public sealed record MeterState(MeterInfo Meter)
{
    /// <summary>Serial number, model code and firmware; <see cref="MeterIdentity.Unknown"/> until they were read.</summary>
    public MeterIdentity Identity { get; init; } = MeterIdentity.Unknown;

    /// <summary>The latest reading; <c>null</c> until the meter answered for the first time.</summary>
    public MeterReading? Reading { get; init; }

    /// <summary>Whether the meter answers. <c>false</c> until it was reached for the first time.</summary>
    public bool Available { get; init; }

    /// <summary>When the meter last answered; <c>null</c> when it never did.</summary>
    public DateTimeOffset? LastAnswered { get; init; }

    /// <summary>What is wrong, as a short text ("no answer", "exception 2 … on block B"); <c>null</c> when nothing is.</summary>
    public string? Problem { get; init; }
}

/// <summary>What is known about a line from configuration. Never changes while the hub runs.</summary>
/// <param name="Name">The line's name.</param>
/// <param name="Host">The gateway's host name or address.</param>
/// <param name="Port">The gateway's port.</param>
/// <param name="PollInterval">Time from the start of one round to the start of the next.</param>
/// <param name="Meters">The enabled meters on the line, in configuration order.</param>
public sealed record LineInfo(string Name, string Host, int Port, TimeSpan PollInterval, IReadOnlyList<MeterKey> Meters)
{
    public string Endpoint => $"{Host}:{Port}";
}

/// <summary>The current state of one line. Immutable.</summary>
/// <param name="Line">The line.</param>
public sealed record LineState(LineInfo Line)
{
    /// <summary>Whether the connection to the gateway works. <c>false</c> until it was opened for the first time.</summary>
    public bool Connected { get; init; }

    /// <summary>How long the last round over the line's meters took; <c>null</c> before the first.</summary>
    public TimeSpan? LastRoundDuration { get; init; }

    /// <summary>Why there is no connection ("connection refused"); <c>null</c> when there is one.</summary>
    public string? Problem { get; init; }
}
