namespace PowerHub.Application.Outputs;

/// <summary>
/// What an output says about itself to the rest of the hub (the dashboard shows it). Read from
/// any thread.
/// </summary>
public interface IOutputStatus
{
    /// <summary>What a person calls the output: "MQTT".</summary>
    string Name { get; }

    /// <summary>Whether the output is switched on in the configuration.</summary>
    bool Enabled { get; }

    /// <summary>Whether it really runs: switched on and given what it needs (a broker, say).</summary>
    bool Active { get; }

    /// <summary>Whether its connection is up right now.</summary>
    bool Connected { get; }
}
