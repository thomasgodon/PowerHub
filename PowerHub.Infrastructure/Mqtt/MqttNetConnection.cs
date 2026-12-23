using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Protocol;

namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// <see cref="IMqttConnection"/> on top of MQTTnet 5. This is the only class that references the
/// library. It holds no policy: when to connect, what to publish and when to retry are decided
/// by <see cref="MqttPublisherService"/> and <see cref="MqttSession"/>.
/// </summary>
internal sealed class MqttNetConnection : IMqttConnection
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private readonly ILogger<MqttNetConnection> _logger;
    private readonly IMqttClient _client;

    // Set while a clean disconnect is in progress, so it is not reported as a lost connection.
    private volatile bool _closing;

    public MqttNetConnection(ILogger<MqttNetConnection> logger)
    {
        _logger = logger;
        _client = new MqttClientFactory().CreateMqttClient();
        _client.ApplicationMessageReceivedAsync += OnApplicationMessageReceivedAsync;
        _client.DisconnectedAsync += OnDisconnectedAsync;
    }

    public bool IsConnected => _client.IsConnected;

    public Func<MqttInboundMessage, Task>? MessageReceived { get; set; }

    public Action? ConnectionLost { get; set; }

    public async Task ConnectAsync(MqttConnectSettings settings, CancellationToken cancellationToken)
    {
        // A clean session: the hub keeps nothing on the broker but its retained messages, and
        // wants nothing delivered that was sent while it was away.
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(settings.Host, settings.Port)
            .WithClientId(settings.ClientId)
            .WithCleanSession()
            .WithTimeout(ConnectTimeout)
            .WithWillTopic(settings.WillTopic)
            .WithWillPayload(settings.WillPayload)
            .WithWillQualityOfServiceLevel(ToLevel(settings.WillQos))
            .WithWillRetain(settings.WillRetain);

        if (settings.Username is not null)
        {
            builder = builder.WithCredentials(settings.Username, settings.Password);
        }

        if (settings.UseTls)
        {
            // Loaded on every connect, so a renewed CA file is picked up without a restart.
            var trustedCa = settings.CaCertificatePath is null ? null : MqttCertificates.LoadCa(settings.CaCertificatePath);
            var allowUntrusted = settings.AllowUntrustedCertificates;

            builder = builder.WithTlsOptions(tls => tls
                .UseTls()
                .WithTargetHost(settings.Host)
                .WithCertificateValidationHandler(args => MqttCertificates.IsTrusted(
                    args.Certificate,
                    args.SslPolicyErrors,
                    trustedCa,
                    allowUntrusted,
                    Intermediates(args.Chain))));
        }

        _closing = false;
        var result = await _client.ConnectAsync(builder.Build(), cancellationToken).ConfigureAwait(false);

        // The library reports a broker that says no (a wrong password, say) as a result, not as
        // an exception. For the hub it is a failed connect like any other.
        if (result.ResultCode != MqttClientConnectResultCode.Success)
        {
            throw new InvalidOperationException($"The broker refused the connection: {Describe(result.ResultCode)}.");
        }
    }

    private static string Describe(MqttClientConnectResultCode code) => code switch
    {
        MqttClientConnectResultCode.BadUserNameOrPassword => "bad user name or password",
        MqttClientConnectResultCode.NotAuthorized => "not authorized",
        MqttClientConnectResultCode.ClientIdentifierNotValid => "the client id is not accepted",
        MqttClientConnectResultCode.ServerUnavailable or MqttClientConnectResultCode.ServerBusy => "the broker is not available",
        MqttClientConnectResultCode.Banned => "this client is banned",
        _ => code.ToString(),
    };

    public Task PublishAsync(string topic, string payload, MqttQos qos, bool retain, CancellationToken cancellationToken)
    {
        var message = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(payload)
            .WithQualityOfServiceLevel(ToLevel(qos))
            .WithRetainFlag(retain)
            .Build();

        return _client.PublishAsync(message, cancellationToken);
    }

    public Task SubscribeAsync(string topicFilter, MqttQos qos, CancellationToken cancellationToken)
    {
        var options = new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter(filter => filter.WithTopic(topicFilter).WithQualityOfServiceLevel(ToLevel(qos)))
            .Build();

        return _client.SubscribeAsync(options, cancellationToken);
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        _closing = true;
        await _client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().Build(), cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        _closing = true;
        _client.ApplicationMessageReceivedAsync -= OnApplicationMessageReceivedAsync;
        _client.DisconnectedAsync -= OnDisconnectedAsync;
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task OnApplicationMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs args)
    {
        // Must not let an exception escape into the MQTT client's receive loop.
        try
        {
            var handler = MessageReceived;
            if (handler is null)
            {
                return;
            }

            var message = args.ApplicationMessage;
            var payload = Encoding.UTF8.GetString(message.Payload);
            await handler(new MqttInboundMessage(message.Topic, payload)).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "MQTT: handling a received message failed: {Message}", e.Message);
        }
    }

    private Task OnDisconnectedAsync(MqttClientDisconnectedEventArgs args)
    {
        if (!_closing)
        {
            try
            {
                ConnectionLost?.Invoke();
            }
            catch (Exception e)
            {
                _logger.LogError(e, "MQTT: handling the lost connection failed: {Message}", e.Message);
            }
        }

        return Task.CompletedTask;
    }

    private static X509Certificate2Collection? Intermediates(X509Chain? chain)
    {
        if (chain is null)
        {
            return null;
        }

        var collection = new X509Certificate2Collection();
        foreach (var element in chain.ChainElements)
        {
            collection.Add(element.Certificate);
        }

        return collection;
    }

    private static MqttQualityOfServiceLevel ToLevel(MqttQos qos) => qos switch
    {
        MqttQos.AtLeastOnce => MqttQualityOfServiceLevel.AtLeastOnce,
        _ => MqttQualityOfServiceLevel.AtMostOnce,
    };
}
