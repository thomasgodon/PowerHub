using Microsoft.Extensions.Configuration;
using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Mqtt;

public class MqttOptionsTests
{
    private static MqttOptions Bind(params (string Key, string? Value)[] values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(value => KeyValuePair.Create($"MqttOptions:{value.Key}", value.Value)))
            .Build();

        var options = new MqttOptions();
        configuration.GetSection(MqttOptions.SectionName).Bind(options);
        return options;
    }

    [Fact]
    public void The_defaults_are_those_of_the_documentation()
    {
        var options = new MqttOptions();

        Assert.True(options.Enabled);
        Assert.Null(options.Host);
        Assert.Null(options.Port);
        Assert.Null(options.Username);
        Assert.Null(options.Password);
        Assert.False(options.UseTls);
        Assert.Null(options.CaCertificatePath);
        Assert.False(options.AllowUntrustedCertificates);
        Assert.Null(options.ClientId);
        Assert.Equal("powerhub", options.TopicPrefix);
        Assert.True(options.DiscoveryEnabled);
        Assert.Equal("homeassistant", options.DiscoveryPrefix);
        Assert.Equal(TimeSpan.FromSeconds(1), options.MinPublishInterval);
        Assert.Equal(TimeSpan.FromMinutes(1), options.HeartbeatInterval);
    }

    [Fact]
    public void Mqtt_is_on_by_default_and_inactive_without_a_host()
    {
        Assert.False(new MqttOptions().IsActive);
        Assert.False(new MqttOptions { Host = "  " }.IsActive);
        Assert.True(new MqttOptions { Host = "mqtt.example.com" }.IsActive);
        Assert.False(new MqttOptions { Host = "mqtt.example.com", Enabled = false }.IsActive);
    }

    [Fact]
    public void The_port_follows_tls_unless_it_is_given()
    {
        Assert.Equal(1883, new MqttOptions().EffectivePort);
        Assert.Equal(8883, new MqttOptions { UseTls = true }.EffectivePort);
        Assert.Equal(1884, new MqttOptions { Port = 1884 }.EffectivePort);
        Assert.Equal(1884, new MqttOptions { Port = 1884, UseTls = true }.EffectivePort);
        Assert.Equal(1883, new MqttOptions { Port = 0 }.EffectivePort);
    }

    [Fact]
    public void The_client_id_is_the_topic_prefix_unless_it_is_given()
    {
        Assert.Equal("powerhub", new MqttOptions().EffectiveClientId);
        Assert.Equal("garage", new MqttOptions { TopicPrefix = "garage" }.EffectiveClientId);
        Assert.Equal("hub-2", new MqttOptions { TopicPrefix = "garage", ClientId = " hub-2 " }.EffectiveClientId);
    }

    [Theory]
    [InlineData("powerhub", "powerhub")]
    [InlineData(" site/meters ", "site/meters")]
    [InlineData("/site/meters/", "site/meters")]
    [InlineData("", "powerhub")]
    [InlineData("  ", "powerhub")]
    [InlineData("/", "powerhub")]
    [InlineData(null, "powerhub")]
    public void A_topic_prefix_is_used_without_surrounding_slashes_and_never_empty(string? configured, string effective)
    {
        Assert.Equal(effective, new MqttOptions { TopicPrefix = configured }.EffectiveTopicPrefix);
    }

    [Theory]
    [InlineData("homeassistant", "homeassistant")]
    [InlineData("/ha/", "ha")]
    [InlineData("", "homeassistant")]
    [InlineData(null, "homeassistant")]
    public void A_discovery_prefix_is_used_without_surrounding_slashes_and_never_empty(string? configured, string effective)
    {
        Assert.Equal(effective, new MqttOptions { DiscoveryPrefix = configured }.EffectiveDiscoveryPrefix);
    }

    [Fact]
    public void Every_option_binds_from_configuration()
    {
        var options = Bind(
            ("Enabled", "false"),
            ("Host", "mqtt.example.com"),
            ("Port", "8884"),
            ("Username", "hub"),
            ("Password", "secret"),
            ("UseTls", "true"),
            ("CaCertificatePath", "/certs/ca.pem"),
            ("AllowUntrustedCertificates", "true"),
            ("ClientId", "hub-1"),
            ("TopicPrefix", "site"),
            ("DiscoveryEnabled", "false"),
            ("DiscoveryPrefix", "ha"),
            ("MinPublishInterval", "00:00:05"),
            ("HeartbeatInterval", "00:05:00"));

        Assert.False(options.Enabled);
        Assert.Equal("mqtt.example.com", options.Host);
        Assert.Equal(8884, options.Port);
        Assert.Equal("hub", options.Username);
        Assert.Equal("secret", options.Password);
        Assert.True(options.UseTls);
        Assert.Equal("/certs/ca.pem", options.CaCertificatePath);
        Assert.True(options.AllowUntrustedCertificates);
        Assert.Equal("hub-1", options.ClientId);
        Assert.Equal("site", options.TopicPrefix);
        Assert.False(options.DiscoveryEnabled);
        Assert.Equal("ha", options.DiscoveryPrefix);
        Assert.Equal(TimeSpan.FromSeconds(5), options.MinPublishInterval);
        Assert.Equal(TimeSpan.FromMinutes(5), options.HeartbeatInterval);
    }

    [Fact]
    public void Empty_strings_mean_not_set()
    {
        // What an environment variable that is declared but left empty looks like, and what the
        // committed appsettings.json holds.
        var options = Bind(
            ("Host", ""),
            ("Port", ""),
            ("Username", ""),
            ("Password", ""),
            ("CaCertificatePath", ""),
            ("ClientId", ""),
            ("TopicPrefix", ""),
            ("DiscoveryPrefix", ""));

        Assert.False(options.IsActive);
        Assert.Equal(1883, options.EffectivePort);
        Assert.Equal("powerhub", options.EffectiveTopicPrefix);
        Assert.Equal("powerhub", options.EffectiveClientId);
        Assert.Equal("homeassistant", options.EffectiveDiscoveryPrefix);

        var settings = MqttConnectSettings.From(
            new MqttOptions { Host = "mqtt.example.com", Username = "", Password = "", CaCertificatePath = "" },
            new MqttTopics(options));

        Assert.Null(settings.Username);
        Assert.Null(settings.Password);
        Assert.Null(settings.CaCertificatePath);
    }

    [Fact]
    public void The_connect_settings_carry_the_last_will()
    {
        var options = new MqttOptions { Host = " mqtt.example.com ", Username = "hub", Password = "secret", UseTls = true };

        var settings = MqttConnectSettings.From(options, new MqttTopics(options));

        Assert.Equal("mqtt.example.com", settings.Host);
        Assert.Equal(8883, settings.Port);
        Assert.Equal("powerhub", settings.ClientId);
        Assert.Equal("powerhub/status", settings.WillTopic);
        Assert.Equal("offline", settings.WillPayload);
        Assert.Equal(MqttQos.AtLeastOnce, settings.WillQos);
        Assert.True(settings.WillRetain);
    }

    [Fact]
    public void The_connect_settings_never_print_the_password()
    {
        var options = new MqttOptions { Host = "mqtt.example.com", Username = "hub", Password = "s3cret-pw", UseTls = true };

        var text = MqttConnectSettings.From(options, new MqttTopics(options)).ToString();

        Assert.Equal("mqtts://mqtt.example.com:8883 (client id powerhub, user hub)", text);
        Assert.DoesNotContain("s3cret-pw", text);
    }
}
