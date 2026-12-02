using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDeck.Agent;

/// <summary>
/// A real certificate for this computer's Tailscale name (name.tailnet.ts.net), from `tailscale cert` (Let's Encrypt).
/// A phone on the same tailnet opens https://name.tailnet.ts.net:&lt;LanPort&gt;/ and its browser trusts it: no warning,
/// and nobody on the Wi-Fi can pose as this computer. Only connections that ask for that name get it; the phone apps
/// connect by address, so they keep getting the pinned self-signed certificate and their pairings keep working.
/// Checked every 2 minutes until it works (HTTPS switched on later in the Tailscale admin console is picked up by
/// itself), then every 12 hours; `tailscale cert` renews it 30 days before it ends.
/// </summary>
public sealed class TailscaleCert : BackgroundService
{
    public enum State { None, HttpsOff, Ready, Failed }

    public sealed record Snapshot(State State, string? Name, SslStreamCertificateContext? Context, DateTimeOffset? Expires);

    private volatile Snapshot _now = new(State.None, null, null, null);
    private readonly SemaphoreSlim _busy = new(1, 1);

    public ILogger Log { get; set; } = NullLogger.Instance;
    public Snapshot Now => _now;

    /// <summary>The certificate context for a TLS handshake that asked for <paramref name="serverName"/>, or null.</summary>
    public SslStreamCertificateContext? For(string? serverName)
    {
        var now = _now;
        return now.Context is not null && string.Equals(serverName, now.Name, StringComparison.OrdinalIgnoreCase) ? now.Context : null;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            await RefreshAsync();
            try { await Task.Delay(_now.State == State.Ready ? TimeSpan.FromHours(12) : TimeSpan.FromMinutes(2), stop); }
            catch (TaskCanceledException) { return; }
        }
    }

    public async Task<Snapshot> RefreshAsync()
    {
        await _busy.WaitAsync();
        try
        {
            var before = _now;
            var next = await Task.Run(() => Fetch(before));
            if (next.State != before.State || next.Expires != before.Expires)
            {
                if (next.State == State.Ready) Log.LogInformation("Tailscale certificate for {Name}, valid until {Expires:yyyy-MM-dd}", next.Name, next.Expires);
                else if (next.State == State.HttpsOff) Log.LogInformation("Tailscale is on, but HTTPS certificates are off for this tailnet");
                else if (next.State == State.Failed) Log.LogWarning("tailscale cert failed for {Name}", next.Name);
            }
            _now = next;
            return next;
        }
        finally { _busy.Release(); }
    }

    private static Snapshot Fetch(Snapshot before)
    {
        if (Cli() is not { } cli) return new(State.None, null, null, null);
        var (name, https) = ParseStatus(Sh.RunWithTimeout(5000, CliEnv, cli, "status", "--json"));
        if (name is null) return new(State.None, null, null, null);
        if (!https) return new(State.HttpsOff, name, null, null);
        var pem = Sh.RunWithTimeout(90_000, CliEnv, cli, "cert", "--min-validity", "720h", "--cert-file", "-", "--key-file", "-", name);
        if (pem is not null && FromPem(pem) is { } made) return new(State.Ready, name, made.Context, made.Expires);
        // keep serving the one we have while it is still good
        return before.Name == name && before.Context is not null && before.Expires > DateTimeOffset.UtcNow ? before : new(State.Failed, name, null, null);
    }

    /// <summary>
    /// The Mac app's binary is also its command line, but it only acts as one when it thinks a shell started it (SHLVL
    /// set); started by launchd it opens as the app instead and never returns. TAILSCALE_BE_CLI tells it to be the CLI.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> CliEnv = new Dictionary<string, string> { ["TAILSCALE_BE_CLI"] = "1" };

    /// <summary>The tailscale command line, where the installers put it.</summary>
    private static string? Cli()
    {
        string[] places = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe")]
            : ["/Applications/Tailscale.app/Contents/MacOS/Tailscale", "/usr/local/bin/tailscale", "/opt/homebrew/bin/tailscale", "/usr/bin/tailscale"];
        return places.FirstOrDefault(File.Exists);
    }

    /// <summary>This computer's Tailscale name from `tailscale status --json`, and whether the tailnet issues certificates for it.</summary>
    internal static (string? Name, bool Https) ParseStatus(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (null, false);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("BackendState", out var st) && st.GetString() != "Running") return (null, false);
            if (!root.TryGetProperty("Self", out var self) || !self.TryGetProperty("DNSName", out var dns)) return (null, false);
            var name = dns.GetString()?.TrimEnd('.');
            if (string.IsNullOrEmpty(name)) return (null, false);
            var https = root.TryGetProperty("CertDomains", out var cd) && cd.ValueKind == JsonValueKind.Array &&
                cd.EnumerateArray().Any(d => string.Equals(d.GetString()?.TrimEnd('.'), name, StringComparison.OrdinalIgnoreCase));
            return (name, https);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return (null, false); }
    }

    /// <summary>The TLS context from `tailscale cert` output: the certificate chain (leaf first) and its private key, as PEM.</summary>
    internal static (SslStreamCertificateContext Context, DateTimeOffset Expires)? FromPem(string pem)
    {
        try
        {
            using var leaf = X509Certificate2.CreateFromPem(pem, pem);
            // through PKCS#12 so the key works for TLS on every OS (Windows refuses a PEM-only key)
            var usable = X509CertificateLoader.LoadPkcs12(leaf.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
            var all = new X509Certificate2Collection();
            all.ImportFromPem(pem);
            var chain = new X509Certificate2Collection();
            foreach (var c in all) if (c.Thumbprint != usable.Thumbprint) chain.Add(c);
            return (SslStreamCertificateContext.Create(usable, chain, offline: true), new DateTimeOffset(usable.NotAfter.ToUniversalTime()));
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or ArgumentException) { return null; }
    }
}
