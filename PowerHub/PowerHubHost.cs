using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.Options;
using PowerHub.Application;
using PowerHub.Application.Extensions;
using PowerHub.Application.Options;
using PowerHub.Infrastructure.Extensions;

namespace PowerHub;

/// <summary>
/// The composition root. <c>Program.cs</c> calls it with the real builder; the tests call it with a
/// builder whose configuration they control, so that the wiring the hub starts with is the wiring
/// that is tested.
/// </summary>
public static class PowerHubHost
{
    public static WebApplication Build(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // A service that cannot be constructed fails here, at start, and not when it is first used.
        builder.Host.UseDefaultServiceProvider(options =>
        {
            options.ValidateOnBuild = true;
            options.ValidateScopes = true;
        });

        builder.Services
            .AddApplication()
            .AddInfrastructure(builder.Configuration);

        builder.Services
            .AddOptions<PowerHubOptions>()
            .Bind(builder.Configuration.GetSection(PowerHubOptions.SectionName));

        // Read here and not from the built provider: what is registered depends on it. With the
        // dashboard switched off nothing observes the board for it and nothing is built.
        var dashboardSection = builder.Configuration.GetSection(DashboardOptions.SectionName);
        var dashboard = dashboardSection.Get<DashboardOptions>() ?? new DashboardOptions();
        builder.Services.AddOptions<DashboardOptions>().Bind(dashboardSection);
        if (dashboard.Enabled)
        {
            builder.Services.AddDashboard();
        }

        // Nothing is served yet, so nothing to listen for. Registered after the builder's own web
        // server, so this one is the server the host starts.
        builder.Services.AddSingleton<IServer, NoListeningServer>();

        var app = builder.Build();

        app.Logger.LogInformation("PowerHub {Version} starting", HubVersion.Current);

        // Check the configuration now rather than when the host starts: the caller then gets the
        // validation failures themselves (Program.cs prints them one by one) instead of the host's
        // "failed to start" with a stack trace.
        app.Services.GetService<IStartupValidator>()?.Validate();

        return app;
    }
}
