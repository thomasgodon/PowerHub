using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PowerHub.Application.Dashboard;
using PowerHub.Application.Options;
using PowerHub.Application.Outputs;
using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests;

/// <summary>
/// Starts the hub's real wiring (<see cref="PowerHubHost"/>) from the configuration a user gets
/// without doing anything: the committed <c>appsettings.json</c>, and nothing at all. A service
/// that cannot be constructed, or an option that cannot be bound from its default, fails here
/// instead of in a container.
/// </summary>
public class DefaultConfigurationTests
{
    private static readonly string CommittedSettings =
        Path.Combine(AppContext.BaseDirectory, "committed", "appsettings.json");

    [Fact]
    public async Task The_hub_builds_from_the_committed_configuration()
    {
        Assert.True(File.Exists(CommittedSettings), $"{CommittedSettings} was not copied to the test output");

        var builder = NewBuilder();
        builder.Configuration.AddJsonFile(CommittedSettings, optional: false);

        await using var app = PowerHubHost.Build(builder);

        Assert.NotNull(app.Services);
    }

    [Fact]
    public async Task The_hub_builds_from_no_configuration_at_all()
    {
        var builder = NewBuilder();

        await using var app = PowerHubHost.Build(builder);

        Assert.NotNull(app.Services);
    }

    [Fact]
    public async Task The_hub_starts_and_stops()
    {
        var builder = NewBuilder();
        builder.Configuration.AddJsonFile(CommittedSettings, optional: false);

        await using var app = PowerHubHost.Build(builder);

        await app.StartAsync();
        await app.StopAsync();
    }

    [Fact]
    public async Task With_the_dashboard_switched_off_the_hub_listens_on_no_port()
    {
        // Without the test server of NewBuilder: this is about the server the hub itself chooses.
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("DashboardOptions:Enabled", "false")]);

        await using var app = PowerHubHost.Build(builder);

        Assert.IsType<NoListeningServer>(app.Services.GetRequiredService<IServer>());

        // No address feature either: the host has nothing to report as "listening on".
        Assert.Null(app.Services.GetRequiredService<IServer>().Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>());

        // And starting it opens nothing.
        await app.StartAsync();
        await app.StopAsync();
    }

    [Fact]
    public async Task By_default_the_dashboard_is_served_by_kestrel()
    {
        // Built, not started: a test does not open the default port.
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();

        await using var app = PowerHubHost.Build(builder);

        Assert.Contains("Kestrel", app.Services.GetRequiredService<IServer>().GetType().Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Mqtt_is_on_and_inactive_until_a_broker_is_given(bool fromTheCommittedFile)
    {
        var builder = NewBuilder();
        if (fromTheCommittedFile)
        {
            builder.Configuration.AddJsonFile(CommittedSettings, optional: false);
        }

        await using var app = PowerHubHost.Build(builder);

        var options = app.Services.GetRequiredService<IOptions<MqttOptions>>().Value;
        Assert.True(options.Enabled);
        Assert.False(options.IsActive);
        Assert.Equal(1883, options.EffectivePort);
        Assert.Equal("powerhub", options.EffectiveTopicPrefix);
        Assert.Equal("powerhub", options.EffectiveClientId);
        Assert.Equal("homeassistant", options.EffectiveDiscoveryPrefix);
        Assert.True(options.DiscoveryEnabled);
        Assert.False(options.UseTls);
        Assert.False(options.AllowUntrustedCertificates);
        Assert.Equal(TimeSpan.FromSeconds(1), options.MinPublishInterval);
        Assert.Equal(TimeSpan.FromMinutes(1), options.HeartbeatInterval);

        var output = Assert.Single(app.Services.GetServices<IOutputStatus>());
        Assert.Equal("MQTT", output.Name);
        Assert.True(output.Enabled);
        Assert.False(output.Active);
        Assert.False(output.Connected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_dashboard_is_on_and_on_port_8080(bool fromTheCommittedFile)
    {
        var builder = NewBuilder();
        if (fromTheCommittedFile)
        {
            builder.Configuration.AddJsonFile(CommittedSettings, optional: false);
        }

        await using var app = PowerHubHost.Build(builder);

        var options = app.Services.GetRequiredService<IOptions<DashboardOptions>>().Value;
        Assert.True(options.Enabled);
        Assert.Equal(8080, options.Port);
        Assert.NotNull(app.Services.GetService<IDashboardFeed>());
    }

    [Fact]
    public async Task A_broker_host_from_the_environment_makes_mqtt_active()
    {
        var builder = NewBuilder();
        builder.Configuration.AddJsonFile(CommittedSettings, optional: false);
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("MqttOptions:Host", "mqtt.example.com")]);

        await using var app = PowerHubHost.Build(builder);

        Assert.True(app.Services.GetRequiredService<IOptions<MqttOptions>>().Value.IsActive);
        Assert.True(Assert.Single(app.Services.GetServices<IOutputStatus>()).Active);
    }

    /// <summary>A builder that reads no file, no environment variable and no argument of its own.</summary>
    private static WebApplicationBuilder NewBuilder()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseTestServer(); // no test opens a port
        return builder;
    }
}
