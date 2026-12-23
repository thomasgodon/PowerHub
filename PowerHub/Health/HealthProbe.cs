namespace PowerHub.Health;

/// <summary>
/// The other side of <see cref="HealthEndpoint"/>: <c>dotnet PowerHub.dll --healthcheck</c> asks the
/// running hub in the same container how it is and says so with its exit code. The runtime image
/// has no curl or wget, so the hub brings its own.
/// </summary>
public static class HealthProbe
{
    public const string Argument = "--healthcheck";

    public static bool IsRequested(string[] args) => args.Contains(Argument, StringComparer.Ordinal);

    /// <summary>
    /// 0 for healthy, 1 for anything else. With the dashboard switched off the hub listens on no
    /// port and cannot be asked: that is reported as 0.
    /// </summary>
    public static async Task<int> RunAsync(bool dashboardEnabled, int port)
    {
        if (!dashboardEnabled)
        {
            Console.WriteLine("not checked: the dashboard is switched off, so the hub listens on no port");
            return 0;
        }

        try
        {
            // Never through a proxy from the environment: the hub is in this container.
            using var handler = new SocketsHttpHandler { UseProxy = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            using var response = await client.GetAsync($"http://127.0.0.1:{port}{HealthEndpoint.Path}");

            Console.WriteLine(await response.Content.ReadAsStringAsync());
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            Console.WriteLine($"unhealthy: no answer: {e.Message}");
            return 1;
        }
    }
}
