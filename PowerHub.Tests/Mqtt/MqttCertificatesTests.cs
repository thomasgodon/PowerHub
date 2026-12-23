using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PowerHub.Infrastructure.Mqtt;

namespace PowerHub.Tests.Mqtt;

/// <summary>
/// Whom the hub trusts as its broker. The certificates are made in memory: a private CA, a
/// broker certificate it signed, and a second CA that signed nothing.
/// </summary>
public sealed class MqttCertificatesTests : IDisposable
{
    private readonly X509Certificate2 _ca;
    private readonly X509Certificate2 _otherCa;
    private readonly X509Certificate2 _broker;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "powerhub-tests-" + Guid.NewGuid().ToString("N"));

    private readonly ECDsa _caKey;
    private readonly ECDsa _otherKey;

    public MqttCertificatesTests()
    {
        _ca = TestCertificates.Authority("CN=Test CA", out _caKey);
        _otherCa = TestCertificates.Authority("CN=Another CA", out _otherKey);
        _broker = TestCertificates.SignedBy(_ca, "CN=mqtt.example.com");
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        _ca.Dispose();
        _otherCa.Dispose();
        _broker.Dispose();
        _caKey.Dispose();
        _otherKey.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static X509Certificate2Collection Only(X509Certificate2 certificate) => [certificate];

    // --- the system's trust store ---

    [Fact]
    public void A_certificate_the_system_trusts_is_accepted()
    {
        Assert.True(MqttCertificates.IsTrusted(_broker, SslPolicyErrors.None, trustedCa: null, allowUntrusted: false));
    }

    [Fact]
    public void A_certificate_the_system_does_not_trust_is_refused()
    {
        Assert.False(MqttCertificates.IsTrusted(
            _broker, SslPolicyErrors.RemoteCertificateChainErrors, trustedCa: null, allowUntrusted: false));
    }

    // --- a private CA ---

    [Fact]
    public void A_certificate_signed_by_the_private_ca_is_accepted()
    {
        Assert.True(MqttCertificates.IsTrusted(
            _broker, SslPolicyErrors.RemoteCertificateChainErrors, Only(_ca), allowUntrusted: false));
    }

    [Fact]
    public void A_certificate_signed_by_somebody_else_is_refused()
    {
        Assert.False(MqttCertificates.IsTrusted(
            _broker, SslPolicyErrors.RemoteCertificateChainErrors, Only(_otherCa), allowUntrusted: false));
    }

    [Fact]
    public void A_wrong_host_name_is_refused_also_with_the_right_ca()
    {
        Assert.False(MqttCertificates.IsTrusted(
            _broker,
            SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch,
            Only(_ca),
            allowUntrusted: false));

        Assert.False(MqttCertificates.IsTrusted(
            _broker, SslPolicyErrors.RemoteCertificateNameMismatch, Only(_ca), allowUntrusted: false));
    }

    [Fact]
    public void No_certificate_is_refused()
    {
        Assert.False(MqttCertificates.IsTrusted(
            null, SslPolicyErrors.RemoteCertificateNotAvailable, Only(_ca), allowUntrusted: false));
    }

    // --- the last resort ---

    [Theory]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors)]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch)]
    public void Allowing_untrusted_certificates_accepts_anything(SslPolicyErrors errors)
    {
        Assert.True(MqttCertificates.IsTrusted(_broker, errors, trustedCa: null, allowUntrusted: true));
    }

    // --- the CA file ---

    [Fact]
    public void A_ca_file_in_pem_is_read()
    {
        var path = Path.Combine(_folder, "ca.pem");
        File.WriteAllText(path, _ca.ExportCertificatePem());

        var loaded = MqttCertificates.LoadCa(path);

        Assert.Equal(_ca.Thumbprint, Assert.Single(loaded).Thumbprint);
    }

    [Fact]
    public void A_ca_file_with_several_certificates_is_read()
    {
        var path = Path.Combine(_folder, "bundle.pem");
        File.WriteAllText(path, _ca.ExportCertificatePem() + "\n" + _otherCa.ExportCertificatePem());

        var loaded = MqttCertificates.LoadCa(path);

        Assert.Equal([_ca.Thumbprint, _otherCa.Thumbprint], loaded.Select(certificate => certificate.Thumbprint));
    }

    [Fact]
    public void A_ca_file_in_der_is_read()
    {
        var path = Path.Combine(_folder, "ca.der");
        File.WriteAllBytes(path, _ca.Export(X509ContentType.Cert));

        var loaded = MqttCertificates.LoadCa(path);

        Assert.Equal(_ca.Thumbprint, Assert.Single(loaded).Thumbprint);
    }

    [Fact]
    public void A_ca_file_that_does_not_exist_is_an_error()
    {
        Assert.ThrowsAny<IOException>(() => MqttCertificates.LoadCa(Path.Combine(_folder, "missing.pem")));
    }

    [Fact]
    public void A_file_without_a_certificate_is_an_error()
    {
        var path = Path.Combine(_folder, "empty.pem");
        File.WriteAllText(path, "-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----\n");

        Assert.ThrowsAny<Exception>(() => MqttCertificates.LoadCa(path));
    }
}
