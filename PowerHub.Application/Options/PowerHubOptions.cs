namespace PowerHub.Application.Options;

/// <summary>
/// The installation: which lines there are and which meters sit on each. Bound from the
/// <c>PowerHubOptions</c> configuration section and checked once, at start, by
/// <see cref="PowerHubOptionsValidator"/>.
/// </summary>
public sealed class PowerHubOptions
{
    public const string SectionName = nameof(PowerHubOptions);

    public List<LineOptions> Lines { get; init; } = [];
}

/// <summary>One Modbus TCP endpoint (a gateway) and the RS485 bus behind it.</summary>
public sealed class LineOptions
{
    /// <summary>The only protocol in this version.</summary>
    public const string ModbusTcp = "ModbusTcp";

    /// <summary>Shown in logs and on the dashboard. Required, unique.</summary>
    public string Name { get; init; } = "";

    /// <summary>A disabled line is not connected to and its devices do not exist for the outputs.</summary>
    public bool Enabled { get; init; } = true;

    public string Protocol { get; init; } = ModbusTcp;

    /// <summary>The gateway's host name or address. Required when the line is enabled.</summary>
    public string Host { get; init; } = "";

    public int Port { get; init; } = 502;

    /// <summary>Time from the start of one round over the line's devices to the start of the next.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Not set (the default): every value of a meter is read every round. Set to something
    /// longer than <see cref="PollInterval"/>: a meter's slowly changing values (energy
    /// counters, demand values) are read only that often, which makes a round shorter on a slow
    /// line. A value no longer than <see cref="PollInterval"/> is the same as not set.
    /// </summary>
    public TimeSpan? SlowPollInterval { get; init; }

    /// <summary>How long to wait for the answer to one request.</summary>
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How often a device that has stopped answering is tried again.</summary>
    public TimeSpan OfflineRetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    public List<DeviceOptions> Devices { get; init; } = [];
}

/// <summary>One meter on a line.</summary>
public sealed class DeviceOptions
{
    /// <summary>The meter's stable name inside the hub; see <c>MeterKey</c>. Required, unique in the whole hub.</summary>
    public string Key { get; init; } = "";

    /// <summary>What a person calls the meter. Defaults to the key.</summary>
    public string Name { get; init; } = "";

    /// <summary>The meter type; selects the driver. Compared without regard to case.</summary>
    public string Type { get; init; } = "";

    /// <summary>The meter's Modbus address on the line, 1 to 247. Required, unique on its line.</summary>
    public int UnitId { get; init; }

    /// <summary>A disabled device is not polled and does not exist for the outputs.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>The name to show: <see cref="Name"/>, or the key when no name was given.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Key : Name.Trim();
}
