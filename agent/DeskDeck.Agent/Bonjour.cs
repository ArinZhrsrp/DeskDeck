using System.Diagnostics;

namespace DeskDeck.Agent;

/// <summary>
/// Announces the agent on the local network as a Bonjour service, <c>_deskdeck._tcp</c>, so a phone can list the computer
/// and pair with a PIN. The TXT record carries what a QR link carries apart from the code: v=1, pc (name), fp (certificate
/// fingerprint), port and h (addresses). Announced again when the addresses change (another Wi-Fi).
/// macOS: the system's dns-sd tool, kept running. Windows: the system's DNS-SD API (Windows 10 1809 and later).
/// </summary>
public sealed class Bonjour(string fingerprint, int port, ILogger log) : BackgroundService
{
    public const string ServiceType = "_deskdeck._tcp";

    internal static IReadOnlyDictionary<string, string> Txt(string pc, string fingerprint, int port, IEnumerable<string> hosts) =>
        new Dictionary<string, string> { ["v"] = "1", ["pc"] = pc.Length > 64 ? pc[..64] : pc, ["fp"] = fingerprint, ["port"] = port.ToString(), ["h"] = string.Join(",", hosts) };

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var pc = Environment.MachineName;
        string announced = "";
        IAnnouncement? current = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var hosts = Lan.Addresses();
                var key = string.Join(",", hosts);
                if (key != announced || current is { Alive: false })
                {
                    current?.Dispose();
                    current = null;
                    announced = key;
                    if (hosts.Count > 0)
                    {
                        current = Announce(pc, Txt(pc, fingerprint, port, hosts));
                        if (current is null) log.LogInformation("bonjour: could not announce DeskDeck on this network");
                    }
                }
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
        }
        catch (OperationCanceledException) { }
        finally { current?.Dispose(); }
    }

    private IAnnouncement? Announce(string pc, IReadOnlyDictionary<string, string> txt)
    {
#if WINDOWS
        return WindowsBonjour.Register(pc, port, txt);
#else
        return OperatingSystem.IsMacOS() ? DnsSd.Start(pc, port, txt) : null;
#endif
    }
}

internal interface IAnnouncement : IDisposable
{
    bool Alive { get; }
}

/// <summary>macOS: <c>dns-sd -R name _deskdeck._tcp local port k=v…</c> announces for as long as it runs.</summary>
internal sealed class DnsSd : IAnnouncement
{
    private readonly Process _process;
    private DnsSd(Process process) => _process = process;
    public bool Alive => !_process.HasExited;

    public static DnsSd? Start(string name, int port, IReadOnlyDictionary<string, string> txt)
    {
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/dns-sd") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-R", name, Bonjour.ServiceType, "local", port.ToString() }) psi.ArgumentList.Add(a);
            foreach (var (k, v) in txt) psi.ArgumentList.Add($"{k}={v}");
            var p = Process.Start(psi);
            if (p is null) return null;
            p.OutputDataReceived += (_, _) => { }; p.BeginOutputReadLine(); // drained, or it blocks on a full pipe
            p.ErrorDataReceived += (_, _) => { }; p.BeginErrorReadLine();
            return new DnsSd(p);
        }
        catch { return null; }
    }

    public void Dispose()
    {
        try { if (!_process.HasExited) _process.Kill(); } catch { }
        _process.Dispose();
    }
}
