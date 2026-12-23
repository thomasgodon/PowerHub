using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using PowerHub.Application.Health;
using PowerHub.Health;
using Xunit;

namespace PowerHub.Tests.Health;

/// <summary>The hub's health: the heartbeat, <c>GET /health</c> and the probe the image runs.</summary>
public class HealthTests
{
    private sealed class ManualTime : TimeProvider
    {
        private long _ticks = 1;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private readonly ManualTime _time = new();
    private readonly HubHeartbeat _heartbeat;

    public HealthTests() => _heartbeat = new HubHeartbeat(_time);

    [Fact]
    public void WithoutAnyLoop_IsHealthy() => Assert.True(_heartbeat.Check().Healthy);

    [Fact]
    public void ALoopThatKeepsBeating_StaysHealthy()
    {
        _heartbeat.Watch("loop", Second);

        for (var i = 0; i < 5; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            _heartbeat.Beat("loop");
        }

        Assert.Equal(new HealthReport(true, "healthy"), _heartbeat.Check());
    }

    [Fact]
    public void ALoopThatNeverStarts_IsHealthyAtFirst_AndStalledAfterTheLimit()
    {
        _heartbeat.Watch("loop", Second);

        _time.Advance(HubHeartbeat.MinimumLimit);
        Assert.True(_heartbeat.Check().Healthy);

        _time.Advance(Second);
        Assert.False(_heartbeat.Check().Healthy);
    }

    [Fact]
    public void OneStalledLoop_IsNamed_AndRecoversWithItsNextBeat()
    {
        _heartbeat.Watch("one", Second);
        _heartbeat.Watch("two", Second);
        _time.Advance(HubHeartbeat.MinimumLimit + Second);
        _heartbeat.Beat("two");

        Assert.Equal(new HealthReport(false, "unhealthy: stalled: one"), _heartbeat.Check());

        _heartbeat.Beat("one");
        Assert.True(_heartbeat.Check().Healthy);
    }

    [Fact]
    public void ALoopWithALongPause_GetsThreeTimesThatPause()
    {
        _heartbeat.Watch("slow", TimeSpan.FromMinutes(10));

        _time.Advance(TimeSpan.FromMinutes(30));
        Assert.True(_heartbeat.Check().Healthy);

        _time.Advance(Second);
        Assert.False(_heartbeat.Check().Healthy);
    }

    [Fact]
    public async Task TheEndpointAndTheProbe_FollowTheHeartbeat()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.Services.AddSingleton(_heartbeat);
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapHealth();
        await app.StartAsync();
        var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        using var client = new HttpClient { BaseAddress = address };
        _heartbeat.Watch("loop", Second);

        using (var healthy = await client.GetAsync("/health"))
        {
            Assert.Equal(HttpStatusCode.OK, healthy.StatusCode);
            Assert.Equal("healthy", await healthy.Content.ReadAsStringAsync());
        }

        Assert.Equal(0, await HealthProbe.RunAsync(dashboardEnabled: true, address.Port));

        _time.Advance(HubHeartbeat.MinimumLimit + Second);

        using (var stalled = await client.GetAsync("/health"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, stalled.StatusCode);
            Assert.Equal("unhealthy: stalled: loop", await stalled.Content.ReadAsStringAsync());
        }

        Assert.Equal(1, await HealthProbe.RunAsync(dashboardEnabled: true, address.Port));

        await app.StopAsync();

        // Nobody listens any more.
        Assert.Equal(1, await HealthProbe.RunAsync(dashboardEnabled: true, address.Port));
    }

    [Fact]
    public async Task WithTheDashboardSwitchedOff_TheProbeHasNothingToAsk()
        => Assert.Equal(0, await HealthProbe.RunAsync(dashboardEnabled: false, port: 1));

    [Fact]
    public void TheProbe_RunsOnlyWhenAskedFor()
    {
        Assert.True(HealthProbe.IsRequested(["--healthcheck"]));
        Assert.False(HealthProbe.IsRequested([]));
    }
}
