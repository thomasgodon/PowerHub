using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PowerHub.Infrastructure.Mqtt;
using PowerHub.Tests.Fakes;

namespace PowerHub.Tests.Mqtt;

/// <summary>
/// The one class that touches the MQTT library, with the real library, against a broker inside
/// the test process (<see cref="LoopbackMqttBroker"/>). What the hub promises about its
/// connection is checked here from the broker's side: the last will, retained messages, the
/// user name and password, and whom it trusts over TLS.
/// </summary>
public sealed class MqttNetConnectionTests : IAsyncLifetime
{
    private const string Status = "powerhub/status";

    private readonly List<IAsyncDisposable> _cleanup = [];
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "powerhub-tests-" + Guid.NewGuid().ToString("N"));

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        foreach (var item in Enumerable.Reverse(_cleanup))
        {
            await item.DisposeAsync();
        }

        Directory.Delete(_folder, recursive: true);
    }

    private async Task<LoopbackMqttBroker> Broker(X509Certificate2? certificate = null)
    {
        var broker = await LoopbackMqttBroker.StartAsync(certificate);
        _cleanup.Add(broker);
        return broker;
    }

    private MqttNetConnection Connection()
    {
        var connection = new MqttNetConnection(new RecordingLogger<MqttNetConnection>());
        _cleanup.Add(connection);
        return connection;
    }

    private static MqttConnectSettings Settings(LoopbackMqttBroker broker, Action<MqttOptions>? configure = null)
    {
        var options = new MqttOptions { Host = "localhost", Port = broker.Port };
        configure?.Invoke(options);
        return MqttConnectSettings.From(options, new MqttTopics(options));
    }

    private static Task Soon(Func<bool> condition) => Eventually.Holds(condition);

    // --- publishing ---

    [Fact]
    public async Task A_message_reaches_the_broker_with_its_retain_flag_and_qos()
    {
        var broker = await Broker();
        var connection = Connection();

        await connection.ConnectAsync(Settings(broker), CancellationToken.None);
        Assert.True(connection.IsConnected);

        await connection.PublishAsync(Status, "online", MqttQos.AtLeastOnce, retain: true, CancellationToken.None);
        await connection.PublishAsync("powerhub/meter1/state", """{"voltage":230.2}""", MqttQos.AtMostOnce, retain: true, CancellationToken.None);
        await connection.PublishAsync("homeassistant/device/powerhub_meter1/config", "{}", MqttQos.AtLeastOnce, retain: false, CancellationToken.None);
        await Soon(() => broker.Received.Length == 3);

        Assert.Equal(
            [
                new PublishedMessage(Status, "online", MqttQos.AtLeastOnce, Retain: true),
                new PublishedMessage("powerhub/meter1/state", """{"voltage":230.2}""", MqttQos.AtMostOnce, Retain: true),
                new PublishedMessage("homeassistant/device/powerhub_meter1/config", "{}", MqttQos.AtLeastOnce, Retain: false),
            ],
            broker.Received);

        Assert.Equal("online", await broker.RetainedAsync(Status));
        Assert.Null(await broker.RetainedAsync("homeassistant/device/powerhub_meter1/config"));
    }

    [Fact]
    public async Task The_client_id_user_name_and_password_reach_the_broker()
    {
        var broker = await Broker();
        broker.Credentials = ("hub", "s3cret");
        var connection = Connection();

        await connection.ConnectAsync(
            Settings(broker, options =>
            {
                options.ClientId = "hub-1";
                options.Username = "hub";
                options.Password = "s3cret";
            }),
            CancellationToken.None);

        Assert.True(connection.IsConnected);
        Assert.Equal(("hub-1", "hub", "s3cret"), Assert.Single(broker.Logins));
    }

    [Fact]
    public async Task A_wrong_password_is_a_failed_connect()
    {
        var broker = await Broker();
        broker.Credentials = ("hub", "s3cret");
        var connection = Connection();

        // The library reports this as a result, not as an exception: the hub must not take it for a connection.
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => connection.ConnectAsync(
            Settings(broker, options =>
            {
                options.Username = "hub";
                options.Password = "wrong";
            }),
            CancellationToken.None));

        Assert.Equal("The broker refused the connection: bad user name or password.", refused.Message);
        Assert.DoesNotContain("wrong", refused.ToString());
        Assert.False(connection.IsConnected);
    }

    [Fact]
    public async Task A_broker_that_is_not_there_is_a_failed_connect()
    {
        var broker = await Broker();
        await broker.StopAsync();
        var connection = Connection();

        await Assert.ThrowsAnyAsync<Exception>(() => connection.ConnectAsync(Settings(broker), CancellationToken.None));

        Assert.False(connection.IsConnected);
    }

    // --- the last will ---

    [Fact]
    public async Task A_hub_that_dies_is_reported_offline_by_the_broker()
    {
        var broker = await Broker();
        var connection = new MqttNetConnection(new RecordingLogger<MqttNetConnection>());
        await connection.ConnectAsync(Settings(broker), CancellationToken.None);
        await connection.PublishAsync(Status, "online", MqttQos.AtLeastOnce, retain: true, CancellationToken.None);

        // The process is gone: the socket closes without a goodbye.
        await connection.DisposeAsync();

        await Soon(() => broker.Payloads(Status).Length == 2);
        Assert.Equal(new PublishedMessage(Status, "offline", MqttQos.AtLeastOnce, Retain: true), broker.Received[^1]);
        Assert.Equal("offline", await broker.RetainedAsync(Status));
    }

    [Fact]
    public async Task A_hub_that_leaves_properly_leaves_no_last_will()
    {
        var broker = await Broker();
        var connection = Connection();
        await connection.ConnectAsync(Settings(broker), CancellationToken.None);
        await connection.PublishAsync(Status, "online", MqttQos.AtLeastOnce, retain: true, CancellationToken.None);

        await connection.DisconnectAsync(CancellationToken.None);
        await Task.Delay(200);

        Assert.False(connection.IsConnected);
        Assert.Equal(["online"], broker.Payloads(Status)); // saying offline is the session's job, not the broker's
    }

    // --- receiving, and losing the connection ---

    [Fact]
    public async Task A_message_on_a_subscribed_topic_is_handed_over()
    {
        var broker = await Broker();
        var connection = Connection();
        var received = new ConcurrentQueue<MqttInboundMessage>();
        connection.MessageReceived = message =>
        {
            received.Enqueue(message);
            return Task.CompletedTask;
        };

        await connection.ConnectAsync(Settings(broker), CancellationToken.None);
        await connection.SubscribeAsync("homeassistant/status", MqttQos.AtLeastOnce, CancellationToken.None);
        await broker.PublishAsync("homeassistant/status", "online");
        await broker.PublishAsync("homeassistant/other", "not subscribed to");

        await Soon(() => !received.IsEmpty);
        Assert.Equal(new MqttInboundMessage("homeassistant/status", "online"), Assert.Single(received));
    }

    [Fact]
    public async Task A_handler_that_fails_does_not_break_the_connection()
    {
        var broker = await Broker();
        var connection = Connection();
        var calls = 0;
        connection.MessageReceived = _ =>
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("broken handler");
        };

        await connection.ConnectAsync(Settings(broker), CancellationToken.None);
        await connection.SubscribeAsync("homeassistant/status", MqttQos.AtLeastOnce, CancellationToken.None);
        await broker.PublishAsync("homeassistant/status", "online");
        await broker.PublishAsync("homeassistant/status", "online");

        await Soon(() => Volatile.Read(ref calls) == 2);
        Assert.True(connection.IsConnected);
    }

    [Fact]
    public async Task A_broker_that_goes_away_is_noticed_and_can_be_connected_to_again()
    {
        var broker = await Broker();
        var connection = Connection();
        var lost = 0;
        connection.ConnectionLost = () => Interlocked.Increment(ref lost);
        await connection.ConnectAsync(Settings(broker), CancellationToken.None);

        await broker.StopAsync();
        await Soon(() => Volatile.Read(ref lost) == 1 && !connection.IsConnected);

        await broker.StartAsync();
        await connection.ConnectAsync(Settings(broker), CancellationToken.None);
        await connection.PublishAsync(Status, "online", MqttQos.AtLeastOnce, retain: true, CancellationToken.None);

        await Soon(() => broker.Payloads(Status).Contains("online"));
        Assert.True(connection.IsConnected);
    }

    [Fact]
    public async Task Leaving_properly_is_not_a_lost_connection()
    {
        var broker = await Broker();
        var connection = Connection();
        var lost = 0;
        connection.ConnectionLost = () => Interlocked.Increment(ref lost);
        await connection.ConnectAsync(Settings(broker), CancellationToken.None);

        await connection.DisconnectAsync(CancellationToken.None);
        await Task.Delay(200);

        Assert.Equal(0, Volatile.Read(ref lost));
    }

    // --- TLS ---

    [Fact]
    public async Task With_a_private_ca_the_brokers_certificate_is_trusted()
    {
        using var authority = TestCertificates.Authority("CN=Test CA", out var key);
        using var certificate = TestCertificates.Server(authority, "localhost");
        var broker = await Broker(certificate);
        var connection = Connection();

        await connection.ConnectAsync(
            Settings(broker, options =>
            {
                options.UseTls = true;
                options.CaCertificatePath = CaFile(authority);
            }),
            CancellationToken.None);
        await connection.PublishAsync(Status, "online", MqttQos.AtLeastOnce, retain: true, CancellationToken.None);

        await Soon(() => broker.Payloads(Status).Length == 1);
        key.Dispose();
    }

    [Fact]
    public async Task Without_the_ca_a_self_signed_broker_is_refused()
    {
        using var authority = TestCertificates.Authority("CN=Test CA", out var key);
        using var certificate = TestCertificates.Server(authority, "localhost");
        var broker = await Broker(certificate);
        var connection = Connection();

        await Assert.ThrowsAnyAsync<Exception>(() => connection.ConnectAsync(
            Settings(broker, options => options.UseTls = true), CancellationToken.None));

        Assert.False(connection.IsConnected);
        Assert.Empty(broker.Logins); // refused before anything was sent, the password included
        key.Dispose();
    }

    [Fact]
    public async Task Another_ca_does_not_make_the_broker_trusted()
    {
        using var authority = TestCertificates.Authority("CN=Test CA", out var key);
        using var other = TestCertificates.Authority("CN=Another CA", out var otherKey);
        using var certificate = TestCertificates.Server(authority, "localhost");
        var broker = await Broker(certificate);
        var connection = Connection();

        await Assert.ThrowsAnyAsync<Exception>(() => connection.ConnectAsync(
            Settings(broker, options =>
            {
                options.UseTls = true;
                options.CaCertificatePath = CaFile(other);
            }),
            CancellationToken.None));

        Assert.Empty(broker.Logins);
        key.Dispose();
        otherKey.Dispose();
    }

    [Fact]
    public async Task A_certificate_for_another_host_name_is_refused_also_with_the_right_ca()
    {
        using var authority = TestCertificates.Authority("CN=Test CA", out var key);
        using var certificate = TestCertificates.Server(authority, "mqtt.example.com");
        var broker = await Broker(certificate);
        var connection = Connection();

        await Assert.ThrowsAnyAsync<Exception>(() => connection.ConnectAsync(
            Settings(broker, options =>
            {
                options.UseTls = true;
                options.CaCertificatePath = CaFile(authority);
            }),
            CancellationToken.None));

        Assert.Empty(broker.Logins);
        key.Dispose();
    }

    [Fact]
    public async Task Allowing_untrusted_certificates_connects_to_anything()
    {
        using var authority = TestCertificates.Authority("CN=Test CA", out var key);
        using var certificate = TestCertificates.Server(authority, "mqtt.example.com");
        var broker = await Broker(certificate);
        var connection = Connection();

        await connection.ConnectAsync(
            Settings(broker, options =>
            {
                options.UseTls = true;
                options.AllowUntrustedCertificates = true;
            }),
            CancellationToken.None);

        Assert.True(connection.IsConnected);
        key.Dispose();
    }

    [Fact]
    public async Task A_broker_without_tls_is_not_talked_to_when_tls_is_asked_for()
    {
        var broker = await Broker();
        var connection = Connection();

        await Assert.ThrowsAnyAsync<Exception>(() => connection.ConnectAsync(
            Settings(broker, options =>
            {
                options.UseTls = true;
                options.AllowUntrustedCertificates = true;
                options.Username = "hub";
                options.Password = "s3cret";
            }),
            CancellationToken.None));

        Assert.Empty(broker.Logins);
    }

    private string CaFile(X509Certificate2 authority)
    {
        var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.pem");
        File.WriteAllText(path, authority.ExportCertificatePem());
        return path;
    }
}

/// <summary>Certificates made in memory, for tests.</summary>
internal static class TestCertificates
{
    public static X509Certificate2 Authority(string name, out ECDsa key)
    {
        key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));

        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
    }

    /// <summary>A certificate without a private key, signed by the authority.</summary>
    public static X509Certificate2 SignedBy(X509Certificate2 authority, string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Request(key, name, hostName: null).Create(authority, NotBefore, NotAfter, Serial());
    }

    /// <summary>A server certificate for a host name, with its private key, usable by a TLS server on every platform.</summary>
    public static X509Certificate2 Server(X509Certificate2 authority, string hostName)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signed = Request(key, $"CN={hostName}", hostName).Create(authority, NotBefore, NotAfter, Serial());
        using var withKey = signed.CopyWithPrivateKey(key);

        // Windows cannot serve TLS from a key that only exists in memory: go through a PKCS#12.
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), password: null);
    }

    private static DateTimeOffset NotBefore => DateTimeOffset.UtcNow.AddDays(-1);

    private static DateTimeOffset NotAfter => DateTimeOffset.UtcNow.AddDays(29);

    private static byte[] Serial() => RandomNumberGenerator.GetBytes(8);

    private static CertificateRequest Request(ECDsa key, string name, string? hostName)
    {
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));

        if (hostName is not null)
        {
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(hostName);
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        }

        return request;
    }
}
