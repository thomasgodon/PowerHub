using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace PowerHub.Tests.Dashboard;

/// <summary>
/// What can be said about the page without a browser: that it is one self-contained file which
/// asks no other host for anything, and that it puts the hub's texts on the page as text. How
/// it looks and behaves is checked by hand (epic 4, story 3).
/// </summary>
public partial class DashboardPageTests
{
    /// <summary>The page as the hub serves it.</summary>
    private static async Task<string> Page()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseTestServer();

        await using var app = PowerHubHost.Build(builder);
        await app.StartAsync();
        using var client = app.GetTestClient();
        var page = await client.GetStringAsync("/");
        await app.StopAsync();
        return page;
    }

    [GeneratedRegex("""(?:https?:)?//[A-Za-z0-9.\-]+\.[A-Za-z]{2,}[^\s"'<>)]*""")]
    private static partial Regex AddressOfAHost();

    [Fact]
    public async Task The_page_refers_to_no_other_host()
    {
        var page = await Page();

        // The one address in it is the name of the SVG format inside the icon, which no browser
        // ever asks for.
        var addresses = AddressOfAHost().Matches(page).Select(match => match.Value).Distinct().ToArray();

        Assert.Equal(["http://www.w3.org/2000/svg"], addresses);
    }

    [Theory]
    [InlineData("<script src")]
    [InlineData("<link rel=\"stylesheet\"")]
    [InlineData("@import")]
    [InlineData("@font-face")]
    [InlineData("url(")]
    [InlineData("<img")]
    [InlineData("<iframe")]
    [InlineData("fetch(")]
    [InlineData("XMLHttpRequest")]
    [InlineData("WebSocket")]
    public async Task The_page_loads_nothing_but_itself(string loader)
    {
        Assert.DoesNotContain(loader, await Page(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_only_thing_the_page_asks_the_hub_for_is_the_event_stream()
    {
        var page = await Page();

        // Relative, so that the page also works behind a proxy that serves it under a path.
        Assert.Contains("new EventSource(\"events\")", page);
        Assert.Single(Regex.Matches(page, "new EventSource"));
    }

    [Theory]
    [InlineData("innerHTML")]
    [InlineData("outerHTML")]
    [InlineData("insertAdjacentHTML")]
    [InlineData("document.write")]
    [InlineData("eval(")]
    [InlineData("new Function")]
    public async Task What_the_hub_sends_is_put_on_the_page_as_text_never_as_markup(string markup)
    {
        // A device name comes from a configuration file a user wrote: "<b>x</b>" is shown as it is.
        Assert.DoesNotContain(markup, await Page(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_page_is_one_document_with_its_style_and_script_inside()
    {
        var page = await Page();

        Assert.StartsWith("<!DOCTYPE html>", page);
        Assert.Single(Regex.Matches(page, "<style>"));
        Assert.Single(Regex.Matches(page, "<script>"));
        Assert.Contains("<meta name=\"viewport\" content=\"width=device-width", page);
        Assert.EndsWith("</html>", page.TrimEnd());
    }

    [Fact]
    public async Task An_output_that_is_switched_off_gets_no_pill_and_one_without_a_connection_is_greyed()
    {
        var page = await Page();

        // Switched off: not on the page at all, so there is no word for it either.
        Assert.Contains(".filter(output => output.enabled)", page);
        Assert.DoesNotContain("\"disabled\"", page, StringComparison.Ordinal);

        // Switched on without a connection: greyed, and the style for it exists.
        Assert.Contains("connected ? \"pill\" : \"pill idle\"", page);
        Assert.Contains(".pill.idle {", page);
    }

    [Theory]
    [InlineData("not configured")]
    [InlineData("connecting…")]
    [InlineData("connected")]
    [InlineData("available")]
    [InlineData("unavailable")]
    [InlineData("not reached yet")]
    [InlineData("no connection")]
    public async Task Every_status_has_a_word_and_is_not_a_colour_alone(string word)
    {
        Assert.Contains($"\"{word}\"", await Page(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_value_is_a_dash()
    {
        var page = await Page();

        Assert.Contains("replaceChildren(\"—\")", page);
    }

    [Fact]
    public async Task Without_lines_the_page_explains_what_to_configure()
    {
        var page = await Page();

        Assert.Contains("No lines are configured", page);
        Assert.Contains("PowerHubOptions", page);
        Assert.Contains("Lines and devices", page); // the README's heading, which must exist:

        var readme = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "committed", "README.md"));
        Assert.Contains("### Lines and devices", readme);
    }
}
