using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Mqtt;

public class MqttSecurityCheckTests
{
    [Theory]
    [InlineData("localhost")]
    [InlineData("LOCALHOST")]
    [InlineData("localhost.")]
    [InlineData(" localhost ")]
    [InlineData("127.0.0.1")]
    [InlineData("127.1.2.3")]
    [InlineData("::1")]
    [InlineData("[::1]")]
    [InlineData("host.docker.internal")]
    public void A_broker_on_the_hubs_own_machine_gets_no_warning(string host)
    {
        Assert.True(MqttSecurityCheck.IsOwnMachine(host));
        Assert.Null(MqttSecurityCheck.GetWarning(new MqttOptions { Host = host, Username = "hub", Password = "secret" }));
    }

    [Theory]
    [InlineData("mqtt.example.com")]
    [InlineData("192.0.2.10")]
    [InlineData("mosquitto")] // a Compose service name: the hub cannot know that it is the same machine
    [InlineData("localhost.example.com")]
    [InlineData("2001:db8::1")]
    public void A_password_sent_unencrypted_to_another_machine_gets_a_warning(string host)
    {
        Assert.False(MqttSecurityCheck.IsOwnMachine(host));

        var warning = MqttSecurityCheck.GetWarning(new MqttOptions { Host = host, Username = "hub", Password = "secret" });

        Assert.NotNull(warning);
        Assert.Contains(host, warning);
        Assert.Contains("MqttOptions__UseTls=true", warning);
        Assert.DoesNotContain("secret", warning);
    }

    [Fact]
    public void With_tls_there_is_nothing_to_warn_about()
    {
        Assert.Null(MqttSecurityCheck.GetWarning(
            new MqttOptions { Host = "mqtt.example.com", Username = "hub", Password = "secret", UseTls = true }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Without_a_password_there_is_nothing_to_warn_about(string? password)
    {
        Assert.Null(MqttSecurityCheck.GetWarning(new MqttOptions { Host = "mqtt.example.com", Username = "hub", Password = password }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void No_host_is_not_the_own_machine(string? host)
    {
        Assert.False(MqttSecurityCheck.IsOwnMachine(host));
    }
}
