using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// TLS trust decisions for the broker connection, kept apart from the MQTT library so that they
/// can be tested with certificates made in memory.
/// <para>
/// The broker's certificate is always checked: against the system's trust store, or against the
/// CA in <c>CaCertificatePath</c>. The host name is checked in both cases. The check is skipped
/// only with <c>AllowUntrustedCertificates</c>.
/// </para>
/// </summary>
internal static class MqttCertificates
{
    /// <summary>
    /// Loads the private CA (one certificate or a bundle; PEM or DER). Throws when the file does
    /// not exist, cannot be read or holds no certificate.
    /// </summary>
    public static X509Certificate2Collection LoadCa(string path)
    {
        var collection = new X509Certificate2Collection();

        var text = File.ReadAllText(path);
        if (text.Contains("-----BEGIN", StringComparison.Ordinal))
        {
            collection.ImportFromPem(text);
        }
        else
        {
            collection.Add(X509CertificateLoader.LoadCertificateFromFile(path));
        }

        if (collection.Count == 0)
        {
            throw new InvalidOperationException($"'{path}' holds no certificate.");
        }

        return collection;
    }

    /// <summary>Decides whether the broker's certificate is accepted.</summary>
    /// <param name="certificate">The certificate the broker presented.</param>
    /// <param name="sslPolicyErrors">What the platform found wrong against the system trust store and the host name.</param>
    /// <param name="trustedCa">The private CA from <c>CaCertificatePath</c>, when configured.</param>
    /// <param name="allowUntrusted">The last-resort option: accept anything.</param>
    /// <param name="intermediates">Certificates the broker sent along with its own (the rest of its chain).</param>
    public static bool IsTrusted(
        X509Certificate? certificate,
        SslPolicyErrors sslPolicyErrors,
        X509Certificate2Collection? trustedCa,
        bool allowUntrusted,
        X509Certificate2Collection? intermediates = null)
    {
        if (allowUntrusted)
        {
            return true;
        }

        if (sslPolicyErrors == SslPolicyErrors.None)
        {
            return true;
        }

        // A wrong host name or a missing certificate is never repaired by a private CA.
        if (certificate is null ||
            sslPolicyErrors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) ||
            sslPolicyErrors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            return false;
        }

        if (trustedCa is null || trustedCa.Count == 0)
        {
            return false;
        }

        // Only chain errors are left: check the chain again, against the private CA alone.
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(trustedCa);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (intermediates is not null)
        {
            chain.ChainPolicy.ExtraStore.AddRange(intermediates);
        }

        using var leaf = new X509Certificate2(certificate);
        return chain.Build(leaf);
    }
}
