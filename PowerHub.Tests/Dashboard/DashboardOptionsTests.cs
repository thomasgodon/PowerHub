using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PowerHub.Application.Board;
using PowerHub.Application.Dashboard;
using PowerHub.Application.Options;

namespace PowerHub.Tests.Dashboard;

public class DashboardOptionsTests
{
    private static WebApplicationBuilder Builder(params (string Key, string? Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseTestServer(); // no test opens a port
        builder.Configuration.AddInMemoryCollection(settings.Select(setting => KeyValuePair.Create(setting.Key, setting.Value)));
        return builder;
    }

    [Fact]
    public void The_dashboard_is_on_and_on_port_8080_by_default()
    {
        var options = new DashboardOptions();

        Assert.True(options.Enabled);
        Assert.Equal(8080, options.Port);
        Assert.Equal("DashboardOptions", DashboardOptions.SectionName);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(80)]
    [InlineData(8080)]
    [InlineData(65535)]
    public void A_port_a_server_can_listen_on_is_valid(int port)
    {
        var result = new DashboardOptionsValidator().Validate(null, new DashboardOptions { Port = port });

        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void Another_port_is_a_mistake_that_says_what_to_do(int port)
    {
        var result = new DashboardOptionsValidator().Validate(null, new DashboardOptions { Port = port });

        Assert.Equal(
            [$"DashboardOptions: Port {port} must be between 1 and 65535. To run without the dashboard, set DashboardOptions__Enabled=false."],
            result.Failures);
    }

    [Fact]
    public void The_port_of_a_dashboard_that_is_switched_off_does_not_matter()
    {
        var result = new DashboardOptionsValidator().Validate(null, new DashboardOptions { Enabled = false, Port = 0 });

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void An_invalid_port_stops_the_hub_at_start_with_that_message()
    {
        var builder = Builder(("DashboardOptions:Port", "70000"));

        var error = Assert.Throws<OptionsValidationException>(() => PowerHubHost.Build(builder));

        Assert.Contains("DashboardOptions: Port 70000 must be between 1 and 65535.", Assert.Single(error.Failures));
    }

    [Fact]
    public async Task The_options_are_read_from_the_configuration()
    {
        var builder = Builder(("DashboardOptions:Port", "9000"));

        await using var app = PowerHubHost.Build(builder);

        var options = app.Services.GetRequiredService<IOptions<DashboardOptions>>().Value;
        Assert.True(options.Enabled);
        Assert.Equal(9000, options.Port);
    }

    [Fact]
    public async Task Switched_on_the_dashboard_observes_the_board()
    {
        await using var app = PowerHubHost.Build(Builder());

        var feed = app.Services.GetRequiredService<IDashboardFeed>();
        Assert.Contains(app.Services.GetServices<IMeterBoardObserver>(), observer => ReferenceEquals(observer, feed));
        Assert.Equal(0, feed.Listeners);
    }

    [Fact]
    public async Task Switched_off_nothing_observes_the_board_for_it_and_nothing_is_built()
    {
        await using var app = PowerHubHost.Build(Builder(("DashboardOptions:Enabled", "false")));

        Assert.Null(app.Services.GetService<IDashboardFeed>());
        Assert.DoesNotContain(app.Services.GetServices<IMeterBoardObserver>(), observer => observer is DashboardFeed);
        Assert.DoesNotContain(
            app.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>(),
            service => service is DashboardService);
    }
}
