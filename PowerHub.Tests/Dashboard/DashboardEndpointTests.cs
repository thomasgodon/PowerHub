using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PowerHub.Application.Board;
using PowerHub.Application.Dashboard;
using PowerHub.Domain;
using PowerHub.Tests.Fakes;

namespace PowerHub.Tests.Dashboard;

/// <summary>
/// The hub's HTTP side through its real wiring. Most tests use the in-memory test server; the
/// ones about the port itself start Kestrel on a free port of the loopback interface.
/// </summary>
public class DashboardEndpointTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>A hub with one line and two meters that nothing answers for: a port nobody listens on.</summary>
    private static WebApplicationBuilder Builder(bool testServer = true, params (string Key, string? Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        if (testServer)
        {
            builder.WebHost.UseTestServer();
        }

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PowerHubOptions:Lines:0:Name"] = "line1",
            ["PowerHubOptions:Lines:0:Host"] = "127.0.0.1",
            ["PowerHubOptions:Lines:0:Port"] = FreePort().ToString(),
            ["PowerHubOptions:Lines:0:Devices:0:Key"] = "meter1",
            ["PowerHubOptions:Lines:0:Devices:0:Name"] = "Meter 1",
            ["PowerHubOptions:Lines:0:Devices:0:Type"] = "SDM120M",
            ["PowerHubOptions:Lines:0:Devices:0:UnitId"] = "1",
            ["PowerHubOptions:Lines:0:Devices:1:Key"] = "meter2",
            ["PowerHubOptions:Lines:0:Devices:1:Type"] = "SDM120M",
            ["PowerHubOptions:Lines:0:Devices:1:UnitId"] = "2",
        });
        builder.Configuration.AddInMemoryCollection(settings.Select(setting => KeyValuePair.Create(setting.Key, setting.Value)));
        return builder;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<bool> SomethingListensOn(int port)
    {
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port).WaitAsync(TimeSpan.FromSeconds(2));
            return true;
        }
        catch (Exception e) when (e is SocketException or TimeoutException)
        {
            return false;
        }
    }

    /// <summary>The next <c>data:</c> frame of an event stream, parsed.</summary>
    private static async Task<JsonElement> NextSnapshot(StreamReader events)
    {
        while (true)
        {
            var line = await events.ReadLineAsync().WaitAsync(Patience);
            Assert.NotNull(line);

            if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                Assert.Equal(string.Empty, await events.ReadLineAsync().WaitAsync(Patience)); // a frame ends with an empty line
                using var document = JsonDocument.Parse(line["data: ".Length..]);
                return document.RootElement.Clone();
            }
        }
    }

    private static double? Voltage(JsonElement snapshot)
        => snapshot.GetProperty("lines")[0].GetProperty("devices")[0].GetProperty("values")
            .EnumerateArray()
            .Single(value => value.GetProperty("key").GetString() == "voltage")
            .GetProperty("value") is { ValueKind: JsonValueKind.Number } number ? number.GetDouble() : null;

    /// <summary>A reading on the board, as a poll loop stores one.</summary>
    private static void Answer(WebApplication app, double volts)
    {
        var board = app.Services.GetRequiredService<MeterBoard>();
        var now = DateTimeOffset.UtcNow;
        board.Update(MeterKey.Parse("meter1"), state => state with
        {
            Available = true,
            LastAnswered = now,
            Reading = new MeterReading(
                state.Meter.Key,
                now,
                state.Meter.Quantities.Select(quantity => KeyValuePair.Create(quantity, quantity == MeterQuantity.Voltage ? volts : (double?)null))),
        });
    }

    // --- the three endpoints ---

    [Fact]
    public async Task The_page_is_served_at_the_root()
    {
        await using var app = PowerHubHost.Build(Builder());
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        var html = await response.Content.ReadAsStringAsync();
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("<title>PowerHub</title>", html);

        await app.StopAsync();
    }

    [Fact]
    public async Task The_page_may_only_talk_to_the_hub_it_came_from()
    {
        await using var app = PowerHubHost.Build(Builder());
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/");

        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'none'", policy);
        Assert.Contains("connect-src 'self'", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.DoesNotContain("http", policy);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));

        await app.StopAsync();
    }

    [Fact]
    public async Task The_snapshot_is_served_as_json_with_every_configured_device()
    {
        await using var app = PowerHubHost.Build(Builder());
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/api/snapshot");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal(PowerHub.Application.HubVersion.Current, root.GetProperty("hubVersion").GetString());
        Assert.Equal("MQTT", root.GetProperty("outputs")[0].GetProperty("name").GetString());
        Assert.False(root.GetProperty("outputs")[0].GetProperty("active").GetBoolean());

        var line = Assert.Single(root.GetProperty("lines").EnumerateArray());
        Assert.Equal("line1", line.GetProperty("name").GetString());
        Assert.Equal(["meter1", "meter2"], line.GetProperty("devices").EnumerateArray().Select(device => device.GetProperty("key").GetString()));
        Assert.Equal(21, line.GetProperty("devices")[0].GetProperty("values").GetArrayLength());

        await app.StopAsync();
    }

    [Fact]
    public async Task The_snapshot_follows_the_board()
    {
        await using var app = PowerHubHost.Build(Builder());
        await app.StartAsync();
        using var client = app.GetTestClient();

        Answer(app, 230.2);

        using var document = JsonDocument.Parse(await client.GetStringAsync("/api/snapshot"));
        Assert.Equal(230.2, Voltage(document.RootElement));

        await app.StopAsync();
    }

    [Fact]
    public async Task The_event_stream_sends_the_current_snapshot_at_once_and_a_new_one_after_a_change()
    {
        await using var app = PowerHubHost.Build(Builder());
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/events", HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());

        using var events = new StreamReader(await response.Content.ReadAsStreamAsync());
        Assert.Equal("retry: 2000", await events.ReadLineAsync().WaitAsync(Patience));

        var first = await NextSnapshot(events);
        Assert.Null(Voltage(first));
        Assert.Equal("meter1", first.GetProperty("lines")[0].GetProperty("devices")[0].GetProperty("key").GetString());

        Answer(app, 231.7);

        // The line's failing connection attempts change the board as well, so the frame with the
        // reading need not be the very next one.
        var deadline = DateTime.UtcNow + Patience;
        JsonElement snapshot;
        do
        {
            Assert.True(DateTime.UtcNow < deadline, "No snapshot with the reading arrived.");
            snapshot = await NextSnapshot(events);
        }
        while (Voltage(snapshot) is null);

        Assert.Equal(231.7, Voltage(snapshot));

        await app.StopAsync();
    }

    [Fact]
    public async Task A_browser_that_leaves_releases_its_listener()
    {
        await using var app = PowerHubHost.Build(Builder());
        await app.StartAsync();
        using var client = app.GetTestClient();
        var feed = app.Services.GetRequiredService<IDashboardFeed>();

        using (var response = await client.GetAsync("/events", HttpCompletionOption.ResponseHeadersRead))
        using (var events = new StreamReader(await response.Content.ReadAsStreamAsync()))
        {
            await NextSnapshot(events);
            Assert.Equal(1, feed.Listeners);
        }

        await Eventually.Holds(() => feed.Listeners == 0);

        await app.StopAsync();
    }

    [Fact]
    public async Task Two_browsers_are_two_listeners_and_each_gets_the_stream()
    {
        await using var app = PowerHubHost.Build(Builder());
        await app.StartAsync();
        using var client = app.GetTestClient();
        var feed = app.Services.GetRequiredService<IDashboardFeed>();

        using var first = await client.GetAsync("/events", HttpCompletionOption.ResponseHeadersRead);
        using var second = await client.GetAsync("/events", HttpCompletionOption.ResponseHeadersRead);
        using var firstEvents = new StreamReader(await first.Content.ReadAsStreamAsync());
        using var secondEvents = new StreamReader(await second.Content.ReadAsStreamAsync());

        await NextSnapshot(firstEvents);
        await NextSnapshot(secondEvents);

        Assert.Equal(2, feed.Listeners);

        await app.StopAsync();
    }

    [Fact]
    public async Task Stopping_the_hub_ends_an_open_stream_at_once()
    {
        await using var app = PowerHubHost.Build(Builder());
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/events", HttpCompletionOption.ResponseHeadersRead);
        using var events = new StreamReader(await response.Content.ReadAsStreamAsync());
        await NextSnapshot(events);

        await app.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, app.Services.GetRequiredService<IDashboardFeed>().Listeners);
    }

    [Theory]
    [InlineData("/api")]
    [InlineData("/api/snapshot/extra")]
    [InlineData("/index.html")]
    [InlineData("/appsettings.json")]
    public async Task There_is_nothing_else_to_get(string path)
    {
        await using var app = PowerHubHost.Build(Builder());
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        await app.StopAsync();
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/api/snapshot")]
    [InlineData("/events")]
    public async Task Nothing_accepts_a_body(string path)
    {
        await using var app = PowerHubHost.Build(Builder());
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var posted = await client.PostAsync(path, new StringContent("{}"));
        using var put = await client.PutAsync(path, new StringContent("{}"));
        using var deleted = await client.DeleteAsync(path);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, posted.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, put.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, deleted.StatusCode);

        await app.StopAsync();
    }

    // --- the port ---

    [Fact]
    public async Task The_hub_listens_on_the_configured_port_and_says_so()
    {
        var port = FreePort();
        var log = new RecordingLogger();
        var builder = Builder(testServer: false, ("DashboardOptions:Port", port.ToString()));
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new RecordingLoggerProvider(log));

        await using var app = PowerHubHost.Build(builder, listenOn: IPAddress.Loopback);
        await app.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };

            using var document = JsonDocument.Parse(await client.GetStringAsync("api/snapshot"));
            Assert.Equal("line1", document.RootElement.GetProperty("lines")[0].GetProperty("name").GetString());

            Assert.Contains($"Dashboard listening on http://*:{port}", log.Information);
        }
        finally
        {
            await app.StopAsync();
        }

        Assert.False(await SomethingListensOn(port));
    }

    [Fact]
    public async Task Over_a_real_connection_a_stream_ends_when_the_hub_stops()
    {
        var port = FreePort();
        await using var app = PowerHubHost.Build(Builder(testServer: false, ("DashboardOptions:Port", port.ToString())), listenOn: IPAddress.Loopback);
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
        using var response = await client.GetAsync("events", HttpCompletionOption.ResponseHeadersRead);
        using var events = new StreamReader(await response.Content.ReadAsStreamAsync());
        await NextSnapshot(events);

        // An open page must not hold the shutdown up for the server's whole grace period.
        await app.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));

        // And the browser's side sees the stream end, cleanly or as a broken connection.
        try
        {
            await events.ReadToEndAsync().WaitAsync(Patience);
        }
        catch (Exception e) when (e is IOException or HttpRequestException)
        {
        }
    }

    [Fact]
    public async Task Switched_off_the_hub_serves_nothing_and_says_that_it_listens_on_no_port()
    {
        var port = FreePort();
        var log = new RecordingLogger();
        var builder = Builder(testServer: false, ("DashboardOptions:Enabled", "false"), ("DashboardOptions:Port", port.ToString()));
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new RecordingLoggerProvider(log));

        await using var app = PowerHubHost.Build(builder, listenOn: IPAddress.Loopback);
        await app.StartAsync();
        try
        {
            Assert.False(await SomethingListensOn(port));
            Assert.Contains("The dashboard is switched off (DashboardOptions__Enabled=false): the hub listens on no port", log.Information);
            Assert.DoesNotContain(log.Information, message => message.Contains("listening on", StringComparison.OrdinalIgnoreCase));

            // No endpoint is registered at all.
            Assert.Empty(((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints));
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
