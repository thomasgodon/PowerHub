using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace PowerHub.Tests.Fakes;

/// <summary>
/// An MQTT broker inside the test process, on the loopback interface. It stands in for a broker
/// the way <see cref="FakeModbusServer"/> stands in for a gateway: nothing outside the test
/// process is needed. Used only to test the one class that touches the MQTT library.
/// </summary>
internal sealed class LoopbackMqttBroker : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly List<PublishedMessage> _received = [];
    private readonly List<(string ClientId, string? Username, string? Password)> _logins = [];
    private readonly X509Certificate2? _certificate;
    private MqttServer? _server;

    private LoopbackMqttBroker(int port, X509Certificate2? certificate)
    {
        Port = port;
        _certificate = certificate;
    }

    public int Port { get; }

    /// <summary>
    /// Both loopback addresses, where the machine has both: "localhost" may mean either, and a
    /// client that tries the one nobody listens on first loses seconds on some systems.
    /// </summary>
    private static IPAddress IPv6Loopback => Socket.OSSupportsIPv6 ? IPAddress.IPv6Loopback : IPAddress.None;

    /// <summary>When set, only this user name and password are let in.</summary>
    public (string Username, string Password)? Credentials { get; set; }

    /// <summary>Every message a client published, the last will included, oldest first.</summary>
    public PublishedMessage[] Received
    {
        get
        {
            lock (_gate)
            {
                return [.. _received];
            }
        }
    }

    public (string ClientId, string? Username, string? Password)[] Logins
    {
        get
        {
            lock (_gate)
            {
                return [.. _logins];
            }
        }
    }

    public string[] Payloads(string topic) => [.. Received.Where(message => message.Topic == topic).Select(message => message.Payload)];

    /// <summary>Starts a broker on a free port; with a certificate it speaks TLS only.</summary>
    public static async Task<LoopbackMqttBroker> StartAsync(X509Certificate2? certificate = null)
    {
        var broker = new LoopbackMqttBroker(FreePort(), certificate);
        await broker.StartAsync();
        return broker;
    }

    public async Task StartAsync()
    {
        var builder = new MqttServerOptionsBuilder();
        if (_certificate is null)
        {
            builder = builder
                .WithDefaultEndpoint()
                .WithDefaultEndpointBoundIPAddress(IPAddress.Loopback)
                .WithDefaultEndpointBoundIPV6Address(IPv6Loopback)
                .WithDefaultEndpointPort(Port);
        }
        else
        {
            builder = builder
                .WithoutDefaultEndpoint()
                .WithEncryptedEndpoint()
                .WithEncryptedEndpointBoundIPAddress(IPAddress.Loopback)
                .WithEncryptedEndpointBoundIPV6Address(IPv6Loopback)
                .WithEncryptedEndpointPort(Port)
                .WithEncryptionCertificate(_certificate);
        }

        var server = new MqttServerFactory().CreateMqttServer(builder.Build());

        server.ValidatingConnectionAsync += args =>
        {
            lock (_gate)
            {
                _logins.Add((args.ClientId, args.UserName, args.Password));
            }

            if (Credentials is { } expected && (args.UserName != expected.Username || args.Password != expected.Password))
            {
                args.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
            }

            return Task.CompletedTask;
        };

        server.InterceptingPublishAsync += args =>
        {
            var message = args.ApplicationMessage;
            lock (_gate)
            {
                _received.Add(new PublishedMessage(
                    message.Topic,
                    Encoding.UTF8.GetString(message.Payload),
                    message.QualityOfServiceLevel == MqttQualityOfServiceLevel.AtLeastOnce
                        ? Infrastructure.Mqtt.MqttQos.AtLeastOnce
                        : Infrastructure.Mqtt.MqttQos.AtMostOnce,
                    message.Retain));
            }

            return Task.CompletedTask;
        };

        await server.StartAsync();
        _server = server;
    }

    /// <summary>The broker goes away: every client loses its connection.</summary>
    public async Task StopAsync()
    {
        if (_server is { } server)
        {
            _server = null;
            await server.StopAsync();
            server.Dispose();
        }
    }

    /// <summary>What the broker keeps for a topic and gives to whoever subscribes later; null when nothing.</summary>
    public async Task<string?> RetainedAsync(string topic)
    {
        var retained = await _server!.GetRetainedMessagesAsync();
        var message = retained.FirstOrDefault(candidate => candidate.Topic == topic);
        return message is null ? null : Encoding.UTF8.GetString(message.Payload);
    }

    /// <summary>The broker publishes a message itself, as if another client had sent it.</summary>
    public Task PublishAsync(string topic, string payload)
        => _server!.InjectApplicationMessage(topic, payload);

    public async ValueTask DisposeAsync() => await StopAsync();

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
