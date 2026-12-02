using System.Diagnostics;

namespace DeskDeck.Agent;

/// <summary>Runs a helper program (osascript, sysctl, ioreg…) and returns what it printed, or null when it failed or timed out.</summary>
public static class Sh
{
    public static string? Run(string tool, params string[] args) => RunWithTimeout(3000, tool, args);

    public static string? RunWithTimeout(int timeoutMs, string tool, params string[] args) => RunWithTimeout(timeoutMs, null, tool, args);

    /// <summary>The same, with extra environment variables for the helper.</summary>
    public static string? RunWithTimeout(int timeoutMs, IReadOnlyDictionary<string, string>? env, string tool, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync(); // drained so a chatty helper cannot block on a full pipe
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return null; }
            return p.ExitCode == 0 ? output.Result : null;
        }
        catch { return null; }
    }
}
