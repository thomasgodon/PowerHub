using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PowerHub.Application.Options;

namespace PowerHub.Tests.Options;

/// <summary>
/// The options as a user writes them (a JSON file, environment variables), through the hub's real
/// wiring.
/// </summary>
public class PowerHubOptionsBindingTests
{
    private const string Example = """
        {
          "PowerHubOptions": {
            "Lines": [
              {
                "Name": "line1",
                "Host": "gateway.example.lan",
                "Devices": [
                  { "Key": "meter1", "Name": "Meter 1", "Type": "SDM120M", "UnitId": 1 },
                  { "Key": "meter2", "Type": "sdm120m", "UnitId": 2, "Enabled": false }
                ]
              },
              {
                "Name": "line2",
                "Enabled": false,
                "Protocol": "ModbusTcp",
                "Host": "gateway2.example.lan",
                "Port": 1502,
                "PollInterval": "00:00:05",
                "SlowPollInterval": "00:01:00",
                "ResponseTimeout": "00:00:02",
                "OfflineRetryInterval": "00:01:00",
                "Devices": []
              }
            ]
          }
        }
        """;

    private static async Task<PowerHubOptions> Bind(Action<IConfigurationBuilder> configure)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseTestServer(); // no test opens a port
        configure(builder.Configuration);

        await using var app = PowerHubHost.Build(builder);
        return app.Services.GetRequiredService<IOptions<PowerHubOptions>>().Value;
    }

    private static Stream Json(string json) => new MemoryStream(Encoding.UTF8.GetBytes(json));

    [Fact]
    public async Task Without_configuration_there_are_no_lines()
    {
        var options = await Bind(_ => { });

        Assert.Empty(options.Lines);
    }

    [Fact]
    public async Task A_line_has_defaults()
    {
        var options = await Bind(configuration => configuration.AddJsonStream(Json(Example)));

        var line = options.Lines[0];
        Assert.Equal("line1", line.Name);
        Assert.True(line.Enabled);
        Assert.Equal("ModbusTcp", line.Protocol);
        Assert.Equal("gateway.example.lan", line.Host);
        Assert.Equal(502, line.Port);
        Assert.Equal(TimeSpan.FromSeconds(1), line.PollInterval);
        Assert.Null(line.SlowPollInterval); // every value every round
        Assert.Equal(TimeSpan.FromSeconds(1), line.ResponseTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), line.OfflineRetryInterval);
    }

    [Fact]
    public async Task A_device_has_defaults()
    {
        var options = await Bind(configuration => configuration.AddJsonStream(Json(Example)));

        var devices = options.Lines[0].Devices;
        Assert.Equal(2, devices.Count);

        Assert.Equal("meter1", devices[0].Key);
        Assert.Equal("Meter 1", devices[0].DisplayName);
        Assert.Equal("SDM120M", devices[0].Type);
        Assert.Equal(1, devices[0].UnitId);
        Assert.True(devices[0].Enabled);

        Assert.Equal("meter2", devices[1].DisplayName); // no name given: the key
        Assert.False(devices[1].Enabled);
    }

    [Fact]
    public async Task Every_line_setting_can_be_given()
    {
        var options = await Bind(configuration => configuration.AddJsonStream(Json(Example)));

        var line = options.Lines[1];
        Assert.False(line.Enabled);
        Assert.Equal(1502, line.Port);
        Assert.Equal(TimeSpan.FromSeconds(5), line.PollInterval);
        Assert.Equal(TimeSpan.FromMinutes(1), line.SlowPollInterval);
        Assert.Equal(TimeSpan.FromSeconds(2), line.ResponseTimeout);
        Assert.Equal(TimeSpan.FromMinutes(1), line.OfflineRetryInterval);
        Assert.Empty(line.Devices);
    }

    [Fact]
    public async Task The_example_is_a_valid_installation()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseTestServer(); // no test opens a port
        builder.Configuration.AddJsonStream(Json(Example));
        await using var app = PowerHubHost.Build(builder);

        await app.StartAsync();
        await app.StopAsync();
    }

    [Fact]
    public async Task Lines_can_be_given_as_environment_variables()
    {
        // What `PowerHubOptions__Lines__0__Devices__0__UnitId=7` becomes once .NET has read it.
        var options = await Bind(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PowerHubOptions:Lines:0:Name"] = "line1",
            ["PowerHubOptions:Lines:0:Host"] = "gateway.example.lan",
            ["PowerHubOptions:Lines:0:Devices:0:Key"] = "meter1",
            ["PowerHubOptions:Lines:0:Devices:0:Type"] = "SDM120M",
            ["PowerHubOptions:Lines:0:Devices:0:UnitId"] = "7",
        }));

        var device = Assert.Single(Assert.Single(options.Lines).Devices);
        Assert.Equal("meter1", device.Key);
        Assert.Equal(7, device.UnitId);
    }

    [Fact]
    public void An_invalid_installation_stops_the_hub_at_start_and_names_every_problem()
    {
        const string invalid = """
            {
              "PowerHubOptions": {
                "Lines": [
                  {
                    "Name": "line1",
                    "Host": "gateway.example.lan",
                    "Devices": [
                      { "Key": "meter1", "Type": "SDM120M", "UnitId": 1 },
                      { "Key": "meter2", "Type": "SDM630", "UnitId": 1 }
                    ]
                  }
                ]
              }
            }
            """;

        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseTestServer(); // no test opens a port
        builder.Configuration.AddJsonStream(Json(invalid));

        var exception = Assert.Throws<OptionsValidationException>(() => PowerHubHost.Build(builder));

        Assert.Equal(
            [
                "Lines[0] (line1).Devices[1] (meter2): Type 'SDM630' is not supported. Supported: SDM120M.",
                "Lines[0] (line1).Devices[1] (meter2): UnitId 1 is already used by meter1.",
            ],
            exception.Failures);
        Assert.True(ConfigurationFailure.TryDescribe(exception, out var failures));
        Assert.Equal(exception.Failures, failures);
    }

    [Fact]
    public void An_exception_that_is_not_about_configuration_is_not_described_as_one()
    {
        Assert.False(ConfigurationFailure.TryDescribe(new InvalidOperationException("other"), out var failures));
        Assert.Empty(failures);
    }
}
