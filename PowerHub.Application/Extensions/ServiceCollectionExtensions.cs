using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PowerHub.Application.Board;
using PowerHub.Application.Dashboard;
using PowerHub.Application.Health;
using PowerHub.Application.Meters;
using PowerHub.Application.Options;
using PowerHub.Application.Outputs;
using PowerHub.Application.Polling;

namespace PowerHub.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the application layer. The one place that knows how this layer is wired.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<HubHeartbeat>();

        services.AddSingleton<IMeterDriverRegistry, MeterDriverRegistry>();

        // The installation is checked once, at start; a mistake stops the hub (see the validator).
        services.AddOptions<PowerHubOptions>().ValidateOnStart();
        services.AddSingleton<IValidateOptions<PowerHubOptions>, PowerHubOptionsValidator>();

        // The installation as the hub works with it, the board that holds every meter's state,
        // and the loops that fill it.
        services.AddSingleton(provider => HubLayout.From(
            provider.GetRequiredService<IOptions<PowerHubOptions>>().Value,
            provider.GetRequiredService<IMeterDriverRegistry>()));
        services.AddSingleton<MeterBoard>();
        services.AddSingleton<IMeterBoard>(provider => provider.GetRequiredService<MeterBoard>());
        services.AddHostedService<PollingService>();

        // Checked at start like the installation, whether or not the dashboard is served.
        services.AddOptions<DashboardOptions>().ValidateOnStart();
        services.AddSingleton<IValidateOptions<DashboardOptions>, DashboardOptionsValidator>();

        return services;
    }

    /// <summary>
    /// Registers what feeds the dashboard: an observer of the board and the service that turns
    /// its notes into snapshots. Called by the host only when the dashboard is switched on, so
    /// that a hub without it observes nothing and builds nothing.
    /// </summary>
    public static IServiceCollection AddDashboard(this IServiceCollection services)
    {
        services.AddSingleton(provider => new DashboardFeed(
            provider.GetRequiredService<IMeterBoard>(),
            provider.GetServices<IOutputStatus>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IDashboardFeed>(provider => provider.GetRequiredService<DashboardFeed>());
        services.AddSingleton<IMeterBoardObserver>(provider => provider.GetRequiredService<DashboardFeed>());
        services.AddHostedService<DashboardService>();

        return services;
    }
}
