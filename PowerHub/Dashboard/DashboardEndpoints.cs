using System.Reflection;
using Microsoft.AspNetCore.Http.Features;
using PowerHub.Application.Dashboard;

namespace PowerHub.Dashboard;

/// <summary>
/// Everything the dashboard answers over HTTP (<c>GET /health</c> is in Health/): the page, the snapshot once, the snapshots as a stream.
/// Three <c>GET</c>s, none of which accepts a body or changes anything.
/// </summary>
internal static class DashboardEndpoints
{
    /// <summary>How long a browser waits before it reconnects to the stream, in milliseconds.</summary>
    private const int ReconnectDelay = 2000;

    /// <summary>
    /// What the page may do, enforced by the browser: its own inline style and script, requests
    /// to the hub it came from, and nothing else. A request to another host is refused, a page
    /// that frames this one too.
    /// </summary>
    private const string ContentSecurityPolicy =
        "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; " +
        "img-src 'self' data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    public static void MapDashboard(this WebApplication app)
    {
        var page = LoadPage();

        app.MapGet("/", (HttpContext context) =>
        {
            var headers = context.Response.Headers;
            headers.CacheControl = "no-cache";
            headers.ContentSecurityPolicy = ContentSecurityPolicy;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            return Results.Bytes(page, "text/html; charset=utf-8");
        });

        app.MapGet("/api/snapshot", (HttpContext context, IDashboardFeed feed) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.Text(feed.Latest, "application/json", System.Text.Encoding.UTF8);
        });

        app.MapGet("/events", StreamAsync);
    }

    /// <summary>
    /// Server-Sent Events: the current snapshot at once, then every new one, each as one
    /// <c>data:</c> frame, until the browser leaves or the hub stops.
    /// </summary>
    private static async Task StreamAsync(HttpContext context, IDashboardFeed feed, IHostApplicationLifetime lifetime)
    {
        // The hub stopping ends the stream as well: an open page must not hold the shutdown up.
        using var end = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);

        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no"; // a proxy in between must pass each frame on at once
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        // This listener's own small queue: when this browser is slow, its oldest snapshots are
        // dropped there and nobody else waits.
        using var subscription = feed.Subscribe();

        try
        {
            await response.WriteAsync($"retry: {ReconnectDelay}\n\n", end.Token).ConfigureAwait(false);

            await foreach (var snapshot in subscription.Snapshots.ReadAllAsync(end.Token).ConfigureAwait(false))
            {
                // A snapshot is one line of JSON: line breaks inside its texts are escaped.
                await response.WriteAsync($"data: {snapshot}\n\n", end.Token).ConfigureAwait(false);
                await response.Body.FlushAsync(end.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The browser left, or the hub stops.
        }
        catch (IOException)
        {
            // The connection broke while writing: the same thing.
        }
    }

    /// <summary>
    /// The page is part of the assembly, not a file next to it: it is there whatever the working
    /// directory is, and it cannot be out of step with the hub that serves it.
    /// </summary>
    private static byte[] LoadPage()
    {
        const string name = "PowerHub.wwwroot.index.html";

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The dashboard's page ({name}) is not embedded in the assembly.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
