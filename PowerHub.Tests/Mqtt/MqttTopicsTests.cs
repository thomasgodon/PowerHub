using PowerHub.Domain;
using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Mqtt;

/// <summary>
/// The topics and ids are the hub's public interface: they are written out here so that a
/// change to one of them is a change to this file.
/// </summary>
public class MqttTopicsTests
{
    private static readonly MeterKey Meter = MeterKey.Parse("meter1");

    [Fact]
    public void The_default_topics()
    {
        var topics = new MqttTopics(new MqttOptions());

        Assert.Equal("powerhub/status", topics.Status);
        Assert.Equal("powerhub/meter1/availability", topics.Availability(Meter));
        Assert.Equal("powerhub/meter1/state", topics.State(Meter));
        Assert.Equal("powerhub_meter1", topics.DeviceId(Meter));
        Assert.Equal("homeassistant/device/powerhub_meter1/config", topics.Discovery(Meter));
        Assert.Equal("homeassistant/status", topics.HomeAssistantStatus);
    }

    [Fact]
    public void Another_prefix_changes_every_topic_and_the_device_id()
    {
        var topics = new MqttTopics(new MqttOptions { TopicPrefix = "garage", DiscoveryPrefix = "ha" });

        Assert.Equal("garage/status", topics.Status);
        Assert.Equal("garage/meter1/availability", topics.Availability(Meter));
        Assert.Equal("garage/meter1/state", topics.State(Meter));
        Assert.Equal("garage_meter1", topics.DeviceId(Meter));
        Assert.Equal("ha/device/garage_meter1/config", topics.Discovery(Meter));
        Assert.Equal("ha/status", topics.HomeAssistantStatus);
    }

    [Fact]
    public void A_prefix_of_several_levels_is_one_word_in_the_device_id()
    {
        var topics = new MqttTopics(new MqttOptions { TopicPrefix = "site a/meters" });

        Assert.Equal("site a/meters/meter1/state", topics.State(Meter));
        Assert.Equal("site_a_meters_meter1", topics.DeviceId(Meter));
        Assert.Equal("homeassistant/device/site_a_meters_meter1/config", topics.Discovery(Meter));
    }

    [Fact]
    public void The_payloads_of_status_and_availability()
    {
        Assert.Equal("online", MqttTopics.Online);
        Assert.Equal("offline", MqttTopics.Offline);
    }
}
