using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// Owns the broker connection: connects (with the last will), runs one <see cref="MqttSession"/>
/// per connection, reconnects with back-off (1 s to 30 s) and says <c>offline</c> on shutdown.
/// <para>
/// It runs entirely apart from the poll loops. They only leave notes with
/// <see cref="MqttOutput"/>; this service picks the newest ones up when it is woken.
/// </para>
/// <para>
/// Disabled: does nothing at all. Enabled (the default) without a host: one warning in the log,
/// then nothing. With a CA file that cannot be read: one error, then nothing. The rest of the
/// hub runs in every case.
/// </para>
/// </summary>
internal sealed class MqttPublisherService : BackgroundService
{
    /// <summary>
    /// The loop wakes at least this often, so that what depends on time (the minimum publish
    /// interval, the heartbeat, a device that stopped delivering) is never late by more. A
    /// wake-up without anything new is cheap.
    /// </summary>
    internal static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    private readonly MqttOptions _options;
    private readonly IMqttConnection _connection;
    private readonly MqttOutput _output;
    private readonly Func<MqttSession> _sessionFactory;
    private readonly TimeProvider _time;
    private readonly ILogger<MqttPublisherService> _logger;

    // Received messages arrive on the MQTT client's thread; they are handled on the service's
    // own loop, one at a time, in between ticks. Bounded and drop-oldest: never a growing queue.
    private readonly Channel<MqttInboundMessage> _inbox = Channel.CreateBounded<MqttInboundMessage>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public MqttPublisherService(
        IOptions<MqttOptions> options,
        IMqttConnection connection,
        MqttOutput output,
        Func<MqttSession> sessionFactory,
        TimeProvider time,
        ILogger<MqttPublisherService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options.Value;
        _connection = connection;
        _output = output;
        _sessionFactory = sessionFactory;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Never hold up the start of the hub: everything below runs off the caller's thread.
        await Task.Yield();

        if (!_options.Enabled)
        {
            _logger.LogInformation("MQTT is switched off (MqttOptions__Enabled=false)");
            return;
        }

        if (!IsConfigurationUsable())
        {
            return;
        }

        if (MqttSecurityCheck.GetWarning(_options) is { } securityWarning)
        {
            _logger.LogWarning("{Warning}", securityWarning);
        }

        if (_options is { UseTls: true, AllowUntrustedCertificates: true })
        {
            _logger.LogWarning(
                "MqttOptions__AllowUntrustedCertificates is on: the connection is encrypted, " +
                "but the broker's certificate is not checked, so it does not prove who the broker is");
        }

        var settings = MqttConnectSettings.From(_options, new MqttTopics(_options));

        // Logged as text, so that no logging provider can ever take the settings apart (and find the password).
        var broker = settings.ToString();

        _connection.MessageReceived = OnMessageReceived;
        _connection.ConnectionLost = _output.Wake.Set;

        MqttSession? session = null;
        try
        {
            var failedAttempts = 0;
            var saidDown = false;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _connection.ConnectAsync(settings, stoppingToken).ConfigureAwait(false);
                    failedAttempts = 0;
                    saidDown = false;
                    _logger.LogInformation("Connected to the MQTT broker {Broker}", broker);

                    session = _sessionFactory();
                    await RunSessionAsync(session, stoppingToken).ConfigureAwait(false);

                    _logger.LogWarning("Lost the connection to the MQTT broker {Broker}. Trying again", broker);
                    saidDown = true;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    // Said once per outage, not once per attempt: a broker that is away for a night
                    // must not fill the log.
                    if (saidDown)
                    {
                        _logger.LogDebug(e, "MQTT broker {Broker}: {Message}", broker, e.Message);
                    }
                    else
                    {
                        _logger.LogWarning("MQTT broker {Broker}: {Message} The hub keeps trying", broker, Sentence(e.Message));
                        _logger.LogDebug(e, "MQTT failure details");
                        saidDown = true;
                    }

                    // A failure that left the connection up (not a transport fault) must not block
                    // the next connect: start again from a clean slate.
                    await DropConnectionAsync().ConfigureAwait(false);
                }

                failedAttempts++;
                try
                {
                    await Task.Delay(MqttBackoff.Delay(failedAttempts), _time, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            await ShutdownAsync(session).ConfigureAwait(false);
        }
    }

    private bool IsConfigurationUsable()
    {
        // MQTT is on by default, so this is what a hub without any MQTT setting sees: not an error.
        if (string.IsNullOrWhiteSpace(_options.Host))
        {
            _logger.LogWarning(
                "MQTT is on, but MqttOptions__Host is empty: the hub runs without MQTT. " +
                "Set MqttOptions__Host to your broker, or MqttOptions__Enabled=false if you do not use MQTT");
            return false;
        }

        if (_options.UseTls && !string.IsNullOrWhiteSpace(_options.CaCertificatePath))
        {
            try
            {
                foreach (var certificate in MqttCertificates.LoadCa(_options.CaCertificatePath))
                {
                    certificate.Dispose();
                }
            }
            catch (Exception e)
            {
                _logger.LogError(
                    "The CA certificate in MqttOptions__CaCertificatePath ('{Path}') cannot be read: {Message} The hub runs without MQTT",
                    _options.CaCertificatePath,
                    Sentence(e.Message));
                return false;
            }
        }

        return true;
    }

    private async Task RunSessionAsync(MqttSession session, CancellationToken cancellationToken)
    {
        // Messages that were meant for the previous connection are not for this one.
        while (_inbox.Reader.TryRead(out _))
        {
        }

        await session.StartAsync(cancellationToken).ConfigureAwait(false);

        while (_connection.IsConnected)
        {
            while (_inbox.Reader.TryRead(out var message))
            {
                await session.HandleMessageAsync(message, cancellationToken).ConfigureAwait(false);
            }

            await session.TickAsync(cancellationToken).ConfigureAwait(false);
            await _output.Wake.WaitAsync(TickInterval, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A library's message as a sentence, whether or not it came with a full stop.</summary>
    private static string Sentence(string message)
    {
        var text = message.Trim();
        return text.Length == 0 || text[^1] is '.' or '!' or '?' ? text : text + ".";
    }

    private Task OnMessageReceived(MqttInboundMessage message)
    {
        _inbox.Writer.TryWrite(message);
        _output.Wake.Set();
        return Task.CompletedTask;
    }

    private async Task DropConnectionAsync()
    {
        if (!_connection.IsConnected)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(ShutdownTimeout);
            await _connection.DisconnectAsync(timeout.Token).WaitAsync(ShutdownTimeout).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Could not close the MQTT connection after a failure");
        }
    }

    /// <summary>Says <c>offline</c> and disconnects cleanly. Bounded by a timeout, and never throws.</summary>
    private async Task ShutdownAsync(MqttSession? session)
    {
        _connection.MessageReceived = null;
        _connection.ConnectionLost = null;

        if (!_connection.IsConnected)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(ShutdownTimeout);

            if (session is not null)
            {
                await session.StopAsync(timeout.Token).WaitAsync(ShutdownTimeout).ConfigureAwait(false);
            }

            await _connection.DisconnectAsync(timeout.Token).WaitAsync(ShutdownTimeout).ConfigureAwait(false);
            _logger.LogInformation("Disconnected from the MQTT broker");
        }
        catch (Exception e)
        {
            _logger.LogWarning("Could not cleanly close the MQTT connection: {Message}", e.Message);
        }
    }
}
