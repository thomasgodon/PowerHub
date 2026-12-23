using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PowerHub.Application.Lines;
using PowerHub.Application.Meters;
using PowerHub.Infrastructure.Meters.Eastron;
using PowerHub.Infrastructure.Modbus;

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

        return services;
    }
}
