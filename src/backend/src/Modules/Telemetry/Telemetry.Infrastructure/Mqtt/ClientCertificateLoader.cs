using System.Security.Cryptography.X509Certificates;

namespace Laundry.Telemetry.Infrastructure.Mqtt;

internal static class ClientCertificateLoader
{
    // The CA file holds one certificate and no key.
    public static X509Certificate2 LoadCa(string path) => X509Certificate2.CreateFromPem(File.ReadAllText(path));

    // A certificate loaded from PEM has an ephemeral key. Windows (Schannel) cannot use that for a
    // client certificate, so the pair is exported to PFX in memory and loaded again.
    public static X509Certificate2 Load(string certificatePath, string keyPath)
    {
        using var pem = X509Certificate2.CreateFromPemFile(certificatePath, keyPath);
        var pfx = pem.Export(X509ContentType.Pfx);
        return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.DefaultKeySet);
    }
}
