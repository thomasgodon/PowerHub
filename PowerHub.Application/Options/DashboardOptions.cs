using Microsoft.Extensions.Options;

namespace PowerHub.Application.Options;

/// <summary>The read-only web page that shows every meter's live values and status.</summary>
public sealed class DashboardOptions
{
    public const string SectionName = "DashboardOptions";

    public const int DefaultPort = 8080;

    /// <summary>Serve the dashboard. When <c>false</c> the hub listens on no port at all.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The port the hub listens on, on all interfaces.</summary>
    public int Port { get; set; } = DefaultPort;

    /// <summary>Whether <see cref="Port"/> is a port a server can listen on.</summary>
    public bool HasValidPort => Port is >= 1 and <= 65535;
}

/// <summary>Checked once, at start, like the lines and devices: a mistake stops the hub with a message.</summary>
internal sealed class DashboardOptionsValidator : IValidateOptions<DashboardOptions>
{
    public ValidateOptionsResult Validate(string? name, DashboardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // A switched-off dashboard listens nowhere: its port does not matter.
        return !options.Enabled || options.HasValidPort
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"DashboardOptions: Port {options.Port} must be between 1 and 65535. " +
                "To run without the dashboard, set DashboardOptions__Enabled=false.");
    }
}
