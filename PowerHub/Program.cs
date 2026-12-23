using Microsoft.Extensions.Options;
using PowerHub;
using PowerHub.Application.Options;
using PowerHub.Health;

try
{
    var builder = WebApplication.CreateBuilder(args);

    // The image's health check: ask the hub that already runs, and start nothing.
    if (HealthProbe.IsRequested(args))
    {
        var dashboard = builder.Configuration.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>() ?? new DashboardOptions();
        return await HealthProbe.RunAsync(dashboard.Enabled, dashboard.Port);
    }

    var app = PowerHubHost.Build(builder);

    await app.RunAsync();
    return 0;
}
catch (Exception exception) when (ConfigurationFailure.TryDescribe(exception, out var failures))
{
    // A mistake in the configuration: say what is wrong, entry by entry, instead of a stack trace.
    Console.Error.WriteLine("PowerHub cannot start: the configuration is not valid.");
    foreach (var failure in failures)
    {
        Console.Error.WriteLine($"  - {failure}");
    }

    return 1;
}

internal static class ConfigurationFailure
{
    /// <summary>
    /// The validation failures behind an exception thrown at start. One options type that fails
    /// arrives as an <see cref="OptionsValidationException"/>; several arrive wrapped together.
    /// </summary>
    public static bool TryDescribe(Exception exception, out IReadOnlyList<string> failures)
    {
        OptionsValidationException[] found = exception switch
        {
            OptionsValidationException validation => [validation],
            AggregateException aggregate => aggregate.Flatten().InnerExceptions.OfType<OptionsValidationException>().ToArray(),
            _ => [],
        };

        failures = [.. found.SelectMany(validation => validation.Failures)];
        return failures.Count > 0;
    }
}
