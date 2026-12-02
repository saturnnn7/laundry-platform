using System.Security.Cryptography.X509Certificates;

namespace Laundry.Telemetry.Infrastructure.Mqtt;

// Trusts the private CA only. The system trust store is never used.
internal static class BrokerCertificateValidator
{
    public static bool IsTrusted(X509Certificate2? server, X509Certificate2Collection? intermediates, X509Certificate2 ca, string host)
    {
        if (server is null || string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);

        // The private CA publishes no revocation list, so there is nothing to check.
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
        if (intermediates is not null)
        {
            chain.ChainPolicy.ExtraStore.AddRange(intermediates);
        }

        if (!chain.Build(server))
        {
            return false;
        }

        // The chain must end at our CA and nowhere else.
        var root = chain.ChainElements[^1].Certificate;
        if (!string.Equals(root.Thumbprint, ca.Thumbprint, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return server.MatchesHostname(host, allowWildcards: false, allowCommonName: false);
    }
}
