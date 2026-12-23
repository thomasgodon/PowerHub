using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using PowerHub.Application.Options;

namespace PowerHub.Tests.Dashboard;

/// <summary>
/// The README's dashboard section held against the code: its options against
/// <see cref="DashboardOptions"/> and their defaults, its addresses against the endpoints the hub
/// maps. The README is copied to the test output as <c>committed/README.md</c>.
/// </summary>
public class ReadmeDashboardTests
{
    private const string Section = "## Dashboard";

    private static readonly string[] Readme = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "committed", "README.md"));

    /// <summary>The rows of the first table under a heading of the dashboard section, without the header rows.</summary>
    private static string[][] Table(string heading)
    {
        var section = Array.IndexOf(Readme, Section);
        Assert.True(section >= 0, $"The README has no section '{Section}'.");

        var end = Array.FindIndex(Readme, section + 1, line => line.StartsWith("## ", StringComparison.Ordinal));
        var start = Array.FindIndex(Readme, section, line => line == heading);
        Assert.True(start >= 0 && (end < 0 || start < end), $"The README's dashboard section has no heading '{heading}'.");

        var rows = Readme
            .Skip(start + 1)
            .TakeWhile(line => !line.StartsWith('#'))
            .SkipWhile(line => !line.StartsWith('|'))
            .TakeWhile(line => line.StartsWith('|'))
            .Select(line => line.Trim('|').Split('|').Select(cell => cell.Trim()).ToArray())
            .ToArray();

        Assert.True(rows.Length > 2, $"No table under '{heading}'.");
        return rows[2..];
    }

    [Fact]
    public void Every_option_is_in_the_options_table_with_its_default()
    {
        var documented = Table("### Options")
            .Select(row => (Name: row[0].Trim('`'), Default: row[1].Trim('`')))
            .OrderBy(row => row.Name)
            .ToArray();

        var defaults = new DashboardOptions();
        var options = typeof(DashboardOptions)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.SetMethod is { IsPublic: true })
            .Select(property => (property.Name, Default: Convert.ToString(property.GetValue(defaults), System.Globalization.CultureInfo.InvariantCulture)!.ToLowerInvariant()))
            .OrderBy(option => option.Name)
            .ToArray();

        Assert.Equal(options, documented);
    }

    [Fact]
    public void The_readme_names_the_default_port_wherever_it_shows_one()
    {
        var port = DashboardOptions.DefaultPort.ToString(System.Globalization.CultureInfo.InvariantCulture);

        Assert.Contains(Readme, line => line.Contains($"-p {port}:{port}", StringComparison.Ordinal));
        Assert.Contains(Readme, line => line.Contains($"http://<the hub's machine>:{port}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_documented_addresses_are_the_ones_the_hub_serves()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseTestServer(); // no test opens a port

        await using var app = PowerHubHost.Build(builder);

        var served = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint => endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods
                .Select(method => $"{method} {endpoint.RoutePattern.RawText}"))
            .Order()
            .ToArray();

        var documented = Table("### What is served").Select(row => row[0].Trim('`')).Order().ToArray();

        Assert.Equal(served, documented);
    }

    [Fact]
    public void The_readme_says_how_to_switch_the_dashboard_off_and_that_it_has_no_login()
    {
        var section = string.Join('\n', Readme.Skip(Array.IndexOf(Readme, Section)));

        Assert.Contains($"{DashboardOptions.SectionName}__{nameof(DashboardOptions.Enabled)}=false", section);
        Assert.Contains("no login", section);
        Assert.Contains("not an interface to build on", section);
    }
}
