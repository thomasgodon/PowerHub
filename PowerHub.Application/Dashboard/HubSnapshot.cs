namespace PowerHub.Application.Dashboard;

/// <summary>
/// The whole hub at one moment, as the dashboard shows it. A snapshot is the complete state, not
/// a change: a page that missed one has lost nothing.
/// <para>
/// It is the hub's own page's document and <b>not a public interface</b>: its shape may change
/// with any release. Integrations use MQTT.
/// </para>
/// </summary>
/// <param name="HubVersion">The hub's version.</param>
/// <param name="GeneratedAt">When the snapshot was built.</param>
/// <param name="Outputs">The hub's outputs (MQTT) and whether they work.</param>
/// <param name="Lines">Every enabled line with its devices, in configuration order.</param>
internal sealed record HubSnapshot(
    string HubVersion,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<OutputSnapshot> Outputs,
    IReadOnlyList<LineSnapshot> Lines);

/// <param name="Name">"MQTT".</param>
/// <param name="Enabled">Switched on in the configuration.</param>
/// <param name="Active">Switched on and configured far enough to work.</param>
/// <param name="Connected">Connected right now.</param>
internal sealed record OutputSnapshot(string Name, bool Enabled, bool Active, bool Connected);

/// <param name="Name">The line's name.</param>
/// <param name="Endpoint">The gateway, as <c>host:port</c>.</param>
/// <param name="Connected">Whether the connection to the gateway works.</param>
/// <param name="PollInterval">Seconds from the start of one round to the start of the next.</param>
/// <param name="LastRoundDuration">Seconds the last round took; null before the first.</param>
/// <param name="Problem">Why there is no connection; null when there is one.</param>
/// <param name="Devices">The line's enabled devices, in configuration order.</param>
internal sealed record LineSnapshot(
    string Name,
    string Endpoint,
    bool Connected,
    double PollInterval,
    double? LastRoundDuration,
    string? Problem,
    IReadOnlyList<DeviceSnapshot> Devices);

/// <param name="Key">The device's key.</param>
/// <param name="Name">What a person calls it.</param>
/// <param name="Type">Its meter type.</param>
/// <param name="Manufacturer">From the type.</param>
/// <param name="Model">From the type.</param>
/// <param name="UnitId">Its Modbus address.</param>
/// <param name="Available">Whether it answers.</param>
/// <param name="LastAnswered">When it last answered; null when it never did.</param>
/// <param name="Problem">What is wrong; null when nothing is.</param>
/// <param name="SerialNumber">Null until it was read.</param>
/// <param name="Firmware">The meter's own software version; null until it was read.</param>
/// <param name="Values">Every quantity the type offers, in catalogue order.</param>
internal sealed record DeviceSnapshot(
    string Key,
    string Name,
    string Type,
    string Manufacturer,
    string Model,
    int UnitId,
    bool Available,
    DateTimeOffset? LastAnswered,
    string? Problem,
    string? SerialNumber,
    string? Firmware,
    IReadOnlyList<ValueSnapshot> Values);

/// <param name="Key">The quantity's key, the same as in the MQTT state document.</param>
/// <param name="Name">The quantity's name.</param>
/// <param name="Unit">Null for a quantity without one.</param>
/// <param name="Value">Rounded as MQTT rounds it; null when the hub does not know it. Never 0 for unknown.</param>
/// <param name="Decimals">How many decimals the page shows it with: the ones it is rounded to.</param>
/// <param name="Primary">Shown large on the device's card; the others are in its detail list.</param>
internal sealed record ValueSnapshot(string Key, string Name, string? Unit, double? Value, int Decimals, bool Primary);
