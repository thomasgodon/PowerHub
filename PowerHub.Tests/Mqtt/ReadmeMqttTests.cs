using System.Reflection;
using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Mqtt;

/// <summary>
/// The README is where a user reads the hub's MQTT interface, so it is held against the code:
/// its key table against the catalogue, its options table against the options. The README is
/// copied to the test output as <c>committed/README.md</c>.
/// </summary>
public class ReadmeMqttTests
{
    private const string Section = "## Home Assistant over MQTT";

    private static readonly string[] Readme = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "committed", "README.md"));

    /// <summary>The rows of the first table under a heading, each as its trimmed cells, without the header rows.</summary>
    private static string[][] Table(string heading)
    {
        var section = Array.IndexOf(Readme, Section);
        Assert.True(section >= 0, $"The README has no section '{Section}'.");

        var start = Array.FindIndex(Readme, section, line => line == heading);
        Assert.True(start >= 0, $"The README's MQTT section has no heading '{heading}'.");

        var rows = Readme
            .Skip(start + 1)
            .TakeWhile(line => !line.StartsWith('#'))
            .SkipWhile(line => !line.StartsWith('|'))
            .TakeWhile(line => line.StartsWith('|'))
            .Select(line => line.Trim('|').Split('|').Select(cell => cell.Trim()).ToArray())
            .ToArray();

        Assert.True(rows.Length > 2, $"No table under '{heading}'.");
        return rows[2..]; // without the header and the line under it
    }

    [Fact]
    public void The_key_table_is_the_catalogue_key_for_key_in_its_order()
    {
        var documented = Table("### The values of a meter")
            .Select(row => (Key: row[0].Trim('`'), Unit: row[2], Enabled: row[3]))
            .ToArray();

        var catalogue = MqttQuantityCatalogue.Entries
            .Select(entry => (entry.Key, Unit: entry.Unit ?? string.Empty, Enabled: entry.EnabledByDefault ? "yes" : "no"))
            .ToArray();

        // Named one by one first, so that a failure says which key it is about.
        foreach (var entry in catalogue)
        {
            Assert.True(
                documented.Any(row => row.Key == entry.Key),
                $"The key '{entry.Key}' is in the catalogue and not in the README's table. A new quantity needs a row there in the same change.");
        }

        foreach (var row in documented)
        {
            Assert.True(
                catalogue.Any(entry => entry.Key == row.Key),
                $"The key '{row.Key}' is in the README's table and not in the catalogue.");
        }

        Assert.Equal(catalogue, documented);
    }

    [Fact]
    public void Every_key_has_a_meaning()
    {
        Assert.All(Table("### The values of a meter"), row => Assert.False(string.IsNullOrWhiteSpace(row[1]), $"{row[0]} has no meaning."));
    }

    [Fact]
    public void Every_option_is_in_the_options_table_and_the_other_way_round()
    {
        var documented = Table("### Options")
            .SelectMany(row => row[0].Split(',').Select(name => name.Trim().Trim('`')))
            .Order()
            .ToArray();

        var options = typeof(MqttOptions)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.SetMethod is { IsPublic: true })
            .Select(property => property.Name)
            .Order()
            .ToArray();

        Assert.Equal(options, documented);
    }

    [Fact]
    public void The_documented_topics_are_the_hubs_topics()
    {
        var topics = new MqttTopics(new MqttOptions());
        var key = PowerHub.Domain.MeterKey.Parse("meter1");

        var documented = Table("### Topics").Select(row => row[0].Trim('`')).ToArray();

        Assert.Equal(
            [topics.Status, topics.Availability(key), topics.State(key), topics.Discovery(key)],
            documented);
        Assert.Contains(Readme, line => line.Contains($"`{topics.HomeAssistantStatus}`", StringComparison.Ordinal));
    }
}
