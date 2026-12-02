using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace DeskDeck.Agent;

/// <summary>
/// The Wi-Fi side, as the PhoneBox phone apps expect it: one HTTPS port with a self-signed certificate the phone pins by
/// the SHA-256 of its DER bytes (from the pairing link), and a key sent as "Authorization: Bearer …" on every request.
/// </summary>
public static class Lan
{
    /// <summary>The certificate, made on first start and kept: a new one would break every pairing.</summary>
    public static X509Certificate2 Certificate(string? dir = null)
    {
        dir ??= AppPaths.ConfigDir;
        var path = Path.Combine(dir, "lan-cert.pfx");
        if (File.Exists(path))
        {
            try { return X509CertificateLoader.LoadPkcs12FromFile(path, null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable); }
            catch { /* unreadable: make a new one below */ }
        }
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest($"CN=DeskDeck agent ({Environment.MachineName})", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false)); // server auth
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
        AppPaths.WritePrivate(path, cert.Export(X509ContentType.Pfx));
        // loaded again from the file so Windows TLS gets a persisted key
        return X509CertificateLoader.LoadPkcs12FromFile(path, null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
    }

    public static string Fingerprint(X509Certificate2 cert) => Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant();

    /// <summary>The addresses offered to the phone: private LAN IPv4 first, then Tailscale (the only ones the apps accept).</summary>
    public static IReadOnlyList<string> Addresses()
    {
        var lan = new List<string>();
        var tailscale = new List<string>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var desc = ni.Description + " " + ni.Name;
            var isTailscale = desc.Contains("Tailscale", StringComparison.OrdinalIgnoreCase);
            var props = ni.GetIPProperties();
            var hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
            if (!isTailscale && !hasGateway && IsVirtual(desc)) continue;
            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = ua.Address.GetAddressBytes();
                if (b[0] == 100 && b[1] is >= 64 and <= 127) tailscale.Add(ua.Address.ToString());
                else if (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)) lan.Add(ua.Address.ToString());
            }
        }
        return lan.Concat(tailscale).Distinct().Take(8).ToList();
    }

    private static bool IsVirtual(string desc) =>
        new[] { "Virtual", "vEthernet", "Hyper-V", "WSL", "VMware", "Bluetooth" }.Any(v => desc.Contains(v, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether an Authorization header carries the phone key (compared in constant time).</summary>
    public static bool Authorized(string? header, string token)
    {
        if (header is null || !header.StartsWith("Bearer ", StringComparison.Ordinal) || token.Length == 0) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header[7..]), Encoding.UTF8.GetBytes(token));
    }
}
