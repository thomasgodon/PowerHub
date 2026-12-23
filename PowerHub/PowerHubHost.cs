using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.Options;
using PowerHub.Application;
using PowerHub.Application.Extensions;
using PowerHub.Application.Options;
using PowerHub.Dashboard;
using PowerHub.Health;
using PowerHub.Infrastructure.Extensions;

namespace PowerHub;

/// <summary>
/// The composition root. <c>Program.cs</c> calls it with the real builder; the tests call it with a
/// builder whose configuration they control, so that the wiring the hub starts with is the wiring
/// that is tested.
/// </summary>
public static class PowerHubHost
{
    /// <summary>Builds the hub. With the dashboard switched on it listens on every interface.</summary>
    public static WebApplication Build(WebApplicationBuilder builder) => Build(builder, listenOn: null);

    /// <param name="builder">The builder, with the configuration the hub runs from.</param>
    /// <param name="listenOn">
    /// The one address to listen on instead of every interface. For tests, which must not open a
    /// port to the network; the hub itself always passes null.
    /// </param>
    internal static WebApplication Build(WebApplicationBuilder builder, IPAddress? listenOn)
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

        // Read here and not from the built provider: whether a port is opened, and what is
        // registered, is decided before there is a provider.
        var dashboardSection = builder.Configuration.GetSection(DashboardOptions.SectionName);
        var dashboard = dashboardSection.Get<DashboardOptions>() ?? new DashboardOptions();
        builder.Services.AddOptions<DashboardOptions>().Bind(dashboardSection);

        // An enabled dashboard with a port that is none does not get as far as listening: the
        // validation below stops the hub with a message.
        var serve = dashboard.Enabled && dashboard.HasValidPort;

        if (dashboard.Enabled)
        {
            builder.Services.AddDashboard();
        }

        if (serve)
        {
            // The port is bound from the option and from nothing else: not from ASPNETCORE_URLS,
            // not from a default.
            builder.WebHost.ConfigureKestrel(kestrel =>
            {
                if (listenOn is null)
                {
                    kestrel.ListenAnyIP(dashboard.Port);
                }
                else
                {
                    kestrel.Listen(listenOn, dashboard.Port);
                }
            });
        }
        else
        {
            // Nothing to serve, so nothing to listen for. Registered after the builder's own web
            // server, so this one is the server the host starts: no port at all. (Kestrel without
            // an address would bind its default port.)
            builder.Services.AddSingleton<IServer, NoListeningServer>();
        }

        var app = builder.Build();

        app.Logger.LogInformation("PowerHub {Version} starting", HubVersion.Current);

        // Check the configuration now rather than when the host starts: the caller then gets the
        // validation failures themselves (Program.cs prints them one by one) instead of the host's
        // "failed to start" with a stack trace.
        app.Services.GetService<IStartupValidator>()?.Validate();

        if (serve)
        {
            app.MapDashboard();
            app.MapHealth();
            app.Lifetime.ApplicationStarted.Register(
                () => app.Logger.LogInformation("Dashboard listening on http://*:{Port}", dashboard.Port));
        }
        else
        {
            app.Logger.LogInformation(
                "The dashboard is switched off (DashboardOptions__Enabled=false): the hub listens on no port");
        }

        return app;
    }
}
