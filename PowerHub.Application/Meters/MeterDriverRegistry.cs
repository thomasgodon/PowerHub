using System.Diagnostics.CodeAnalysis;

namespace PowerHub.Application.Meters;

/// <summary>The meter types the hub knows, found by the value of the <c>Type</c> option.</summary>
public interface IMeterDriverRegistry
{
    /// <summary>The supported type names, as the drivers spell them, in alphabetical order.</summary>
    IReadOnlyList<string> TypeNames { get; }

    /// <summary>Finds a driver by type name, without regard to case or surrounding white space.</summary>
    bool TryFind(string? type, [NotNullWhen(true)] out IMeterDriver? driver);
}

internal sealed class MeterDriverRegistry : IMeterDriverRegistry
{
    private readonly Dictionary<string, IMeterDriver> _drivers = new(StringComparer.OrdinalIgnoreCase);

    public MeterDriverRegistry(IEnumerable<IMeterDriver> drivers)
    {
        foreach (var driver in drivers)
        {
            if (!_drivers.TryAdd(driver.Type, driver))
            {
                throw new InvalidOperationException(
                    $"Two meter drivers are registered for type '{driver.Type}': " +
                    $"{_drivers[driver.Type].GetType().Name} and {driver.GetType().Name}.");
            }
        }

        TypeNames = [.. _drivers.Values.Select(driver => driver.Type).Order(StringComparer.OrdinalIgnoreCase)];
    }

    public IReadOnlyList<string> TypeNames { get; }

    public bool TryFind(string? type, [NotNullWhen(true)] out IMeterDriver? driver)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            driver = null;
            return false;
        }

        return _drivers.TryGetValue(type.Trim(), out driver);
    }
}
