using System.Security.Cryptography;
using System.Text;
using QRCoder;

namespace DeskDeck.Agent;

/// <summary>
/// Pairing a phone over Wi-Fi. The settings page asks for a one-time code and shows a QR code with a pairing link: the
/// computer's name, addresses, port, the certificate fingerprint and the code. The phone pins the certificate from the
/// fingerprint and trades the code for the phone key over TLS (<c>POST /api/pair/claim</c>). The key is never in the QR
/// code; a code works once, for five minutes. Same exchange as PhoneBox, so its phone apps pair unchanged.
/// </summary>
public sealed class PairingCodes
{
    public const long LifetimeMs = 5 * 60_000;
    public const int MaxFailures = 10;

    private readonly Lock _lock = new();
    private byte[]? _code;
    private long _expiresAt;
    private int _failures;
    private long _claims;

    /// <summary>Phones paired since the agent started (the settings page watches it to close the QR code).</summary>
    public long Claims => Interlocked.Read(ref _claims);

    /// <summary>A new code; the previous one stops working.</summary>
    public (string Code, long ExpiresAt) Start(long nowMs)
    {
        var code = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        lock (_lock)
        {
            _code = Encoding.UTF8.GetBytes(code);
            _expiresAt = nowMs + LifetimeMs;
            _failures = 0;
            return (code, _expiresAt);
        }
    }

    public void Cancel() { lock (_lock) _code = null; }

    /// <summary>True once for the current, unexpired code; a used, expired or wrong code is refused.</summary>
    public bool Claim(string? code, long nowMs)
    {
        lock (_lock)
        {
            if (_code is null || string.IsNullOrEmpty(code)) return false;
            if (nowMs > _expiresAt) { _code = null; return false; }
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), _code))
            {
                if (++_failures >= MaxFailures) _code = null;
                return false;
            }
            _code = null; // one phone per code
            Interlocked.Increment(ref _claims);
            return true;
        }
    }

    /// <summary>
    /// The link in the QR code. The phone's camera opens it in the DeskDeck app (deskdeck://), or it is pasted into the app.
    /// The PhoneBox apps read the same fields: v, pc, fp, port, h (addresses) and c (the code).
    /// </summary>
    public static string Link(string pc, string fingerprint, int port, IEnumerable<string> hosts, string code) =>
        "deskdeck://pair?v=1"
        + "&pc=" + Uri.EscapeDataString(pc)
        + "&fp=" + fingerprint
        + "&port=" + port
        + "&h=" + string.Join(",", hosts.Select(Uri.EscapeDataString))
        + "&c=" + code;

    /// <summary>The start of the fingerprint ("AB12 CD34"), shown on the computer and on the phone so both can be compared.</summary>
    public static string Check(string fingerprint) =>
        fingerprint.Length < 8 ? fingerprint.ToUpperInvariant() : $"{fingerprint[..4]} {fingerprint[4..8]}".ToUpperInvariant();

    public static string Svg(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return new SvgQRCode(data).GetGraphic(8, "#000000", "#ffffff", drawQuietZones: true);
    }
}

public sealed record PairClaim(string? Code);
