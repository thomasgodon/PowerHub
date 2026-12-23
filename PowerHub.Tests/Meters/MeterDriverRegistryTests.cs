using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PowerHub.Application.Meters;
using PowerHub.Domain;
using PowerHub.Infrastructure.Meters.Eastron;

namespace PowerHub.Tests.Meters;

public class MeterDriverRegistryTests
{
    [Theory]
    [InlineData("SDM120M")]
    [InlineData("sdm120m")]
    [InlineData(" Sdm120M ")]
    public void A_driver_is_found_without_regard_to_case(string type)
    {
        var registry = new MeterDriverRegistry([new Sdm120mDriver()]);

        Assert.True(registry.TryFind(type, out var driver));
        Assert.IsType<Sdm120mDriver>(driver);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SDM630")]
    public void An_unknown_type_is_not_found(string? type)
    {
        var registry = new MeterDriverRegistry([new Sdm120mDriver()]);

        Assert.False(registry.TryFind(type, out var driver));
        Assert.Null(driver);
    }

    [Fact]
    public void Two_drivers_for_one_type_are_refused()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => new MeterDriverRegistry([new Sdm120mDriver(), new Sdm120mDriver()]));

        Assert.Contains("SDM120M", exception.Message);
    }

    /// <summary>
    /// Over every driver the hub really registers: what a driver says it offers is exactly what
    /// its blocks deliver. A quantity that is offered but never decoded would be unknown for ever;
    /// one that is decoded but not offered would never reach an output.
    /// </summary>
    [Fact]
    public async Task Every_registered_driver_decodes_exactly_what_it_offers()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseTestServer(); // no test opens a port
        await using var app = PowerHubHost.Build(builder);

        var drivers = app.Services.GetServices<IMeterDriver>().ToArray();
        Assert.NotEmpty(drivers);

        foreach (var driver in drivers)
        {
            var decoded = new List<MeterQuantity>();
            foreach (var block in driver.Blocks)
            {
                var values = driver.Decode(block, new byte[block.ByteCount]);
                Assert.Equal(driver.QuantitiesIn(block), values.Select(pair => pair.Key));
                decoded.AddRange(values.Select(pair => pair.Key));
            }

            Assert.True(decoded.Count == decoded.Distinct().Count(), $"{driver.Type} decodes a quantity twice");
            Assert.Equal(driver.Quantities.Order(), decoded.Order());

            Assert.False(string.IsNullOrWhiteSpace(driver.Type));
            Assert.False(string.IsNullOrWhiteSpace(driver.Manufacturer));
            Assert.False(string.IsNullOrWhiteSpace(driver.Model));
            Assert.All(driver.Blocks.Concat(driver.IdentificationBlocks), block => Assert.InRange(block.Count, 1, 125));
        }
    }

    [Fact]
    public async Task The_registry_lists_the_registered_types()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseTestServer(); // no test opens a port
        await using var app = PowerHubHost.Build(builder);

        var registry = app.Services.GetRequiredService<IMeterDriverRegistry>();

        Assert.Equal(["SDM120M"], registry.TypeNames);
    }
}
