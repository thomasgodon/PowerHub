using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
    public async Task The_hub_listens_on_no_port()
    {
        var builder = NewBuilder();

        await using var app = PowerHubHost.Build(builder);

        Assert.IsType<NoListeningServer>(app.Services.GetRequiredService<IServer>());

        // No address feature either: the host has nothing to report as "listening on".
        Assert.Null(app.Services.GetRequiredService<IServer>().Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>());
    }

    /// <summary>A builder that reads no file, no environment variable and no argument of its own.</summary>
    private static WebApplicationBuilder NewBuilder()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        return builder;
    }
}
