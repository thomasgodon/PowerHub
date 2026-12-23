using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PowerHub.Application;
using PowerHub.Application.Board;
using PowerHub.Application.Lines;
using PowerHub.Application.Meters;
using PowerHub.Application.Outputs;
using PowerHub.Infrastructure.Meters.Eastron;
using PowerHub.Infrastructure.Modbus;
using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the infrastructure layer. The one place that knows how this layer is wired.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // One line per supported meter type. The type name comes from the driver itself.
        services.AddSingleton<IMeterDriver, Sdm120mDriver>();

        // Lines: Modbus TCP through FluentModbus.
        services.AddSingleton<IModbusConnector, FluentModbusConnector>();
        services.AddSingleton<ILineClientFactory, ModbusTcpLineClientFactory>();

        // MQTT: an observer of the board that takes notes, and a service that publishes them.
        services.AddOptions<MqttOptions>().Bind(configuration.GetSection(MqttOptions.SectionName));
        services.AddSingleton<IMqttConnection, MqttNetConnection>();
        services.AddSingleton<MqttOutput>();
        services.AddSingleton<IMeterBoardObserver>(provider => provider.GetRequiredService<MqttOutput>());
        services.AddSingleton<IOutputStatus>(provider => provider.GetRequiredService<MqttOutput>());
        services.AddSingleton(new HubInfo("PowerHub", HubVersion.Current, HubInfo.ProjectUrl));
        services.AddSingleton<Func<MqttSession>>(provider => () => ActivatorUtilities.CreateInstance<MqttSession>(provider));
        services.AddHostedService<MqttPublisherService>();

        return services;
    }
}
