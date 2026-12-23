using PowerHub.Application.Health;

namespace PowerHub.Health;

public static class HealthEndpoint
{
    public const string Path = "/health";

    /// <summary>
    /// <c>GET /health</c>: 200 while the hub's loops move, 503 when one has stalled. Asked by the
    /// image's health check through <see cref="HealthProbe"/>.
    /// </summary>
    public static void MapHealth(this WebApplication app)
        => app.MapGet(Path, (HttpContext context, HubHeartbeat heartbeat) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var report = heartbeat.Check();
            return Results.Text(
                report.Text,
                statusCode: report.Healthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        });
}
