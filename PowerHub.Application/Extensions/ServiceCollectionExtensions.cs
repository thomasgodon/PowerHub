using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PowerHub.Application.Meters;
using PowerHub.Application.Options;

namespace PowerHub.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the application layer. The one place that knows how this layer is wired.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton<IMeterDriverRegistry, MeterDriverRegistry>();

        // The installation is checked once, at start; a mistake stops the hub (see the validator).
        services.AddOptions<PowerHubOptions>().ValidateOnStart();
        services.AddSingleton<IValidateOptions<PowerHubOptions>, PowerHubOptionsValidator>();

        return services;
    }
}
