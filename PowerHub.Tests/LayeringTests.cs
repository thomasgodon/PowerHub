using System.Reflection;

namespace PowerHub.Tests;

/// <summary>
/// The dependency rule: Domain ← Application ← Infrastructure ← host. A reference against that
/// direction fails here, by name.
/// </summary>
public class LayeringTests
{
    private const string Domain = "PowerHub.Domain";
    private const string Application = "PowerHub.Application";
    private const string Infrastructure = "PowerHub.Infrastructure";
    private const string Host = "PowerHub";

    [Theory]
    [InlineData(Domain)]
    [InlineData(Application, Domain)]
    [InlineData(Infrastructure, Domain, Application)]
    [InlineData(Host, Domain, Application, Infrastructure)]
    public void A_layer_references_only_the_layers_below_it(string assemblyName, params string[] allowed)
    {
        var references = Assembly.Load(assemblyName)
            .GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .Where(name => name == Host || name.StartsWith(Host + ".", StringComparison.Ordinal))
            .ToArray();

        var forbidden = references.Except(allowed).ToArray();

        Assert.True(forbidden.Length == 0, $"{assemblyName} must not reference {string.Join(", ", forbidden)}");
    }

    [Theory]
    [InlineData(Domain)]
    [InlineData(Application)]
    public void The_inner_layers_reference_no_adapter_library(string assemblyName)
    {
        string[] adapterLibraries = ["FluentModbus", "MQTTnet", "Microsoft.AspNetCore"];

        var forbidden = Assembly.Load(assemblyName)
            .GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .Where(name => adapterLibraries.Any(library => name.StartsWith(library, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        Assert.True(forbidden.Length == 0, $"{assemblyName} must not reference {string.Join(", ", forbidden)}");
    }
}
