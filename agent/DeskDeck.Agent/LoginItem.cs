using System.Security;
using System.Text.RegularExpressions;

namespace DeskDeck.Agent;

/// <summary>
/// "Start at Login", as PhoneBox does it: on macOS a launchd agent (~/Library/LaunchAgents/my.deskdeck.agent.plist),
/// on Windows the user's Run key. setup.sh / setup.ps1 write the very same entry, and the settings page's switch turns
/// it on or off, so there is only ever one: two would start two agents fighting over the ports.
/// The entry starts the agent that is running now (its own path). It takes effect at the next login; the running agent
/// is left alone.
/// </summary>
internal static partial class LoginItem
{
    internal const string Label = "my.deskdeck.agent";
    internal const string RunValue = "DeskDeck";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    internal static string MacPlist { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", Label + ".plist");

    /// <summary>Where setup.sh / setup.ps1 install the agent.</summary>
    internal static string InstallDir => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskDeck", "app")
        : Path.Combine(AppPaths.ConfigDir, "app");

    internal static string? RunningPath => Environment.ProcessPath;

    /// <summary>True when the agent running now is the installed copy, not a development build.</summary>
    internal static bool RunningInstalled => RunningPath is { } p &&
        Path.GetFullPath(p).StartsWith(Path.GetFullPath(InstallDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    internal static bool Supported => OperatingSystem.IsMacOS() || OperatingSystem.IsWindows();

    /// <summary>The program the login entry starts, or null when there is none.</summary>
    internal static string? Target()
    {
        if (OperatingSystem.IsMacOS())
            return File.Exists(MacPlist) ? PlistProgram(File.ReadAllText(MacPlist)) ?? "" : null;
        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return (key?.GetValue(RunValue) as string)?.Trim('"');
        }
        return null;
    }

    internal static bool Enabled => Target() is not null;

    /// <summary>Turns the entry on (for the agent running now) or off. Returns an error to show, or null.</summary>
    internal static string? Set(bool on)
    {
        if (!Supported) return "Start at login works on macOS and Windows";
        if (on && RunningPath is null) return "The agent's own path is unknown";
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                if (!on) { File.Delete(MacPlist); return null; }
                Directory.CreateDirectory(Path.GetDirectoryName(MacPlist)!);
                File.WriteAllText(MacPlist, PlistText(RunningPath!));
            }
            else if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
                if (on) key.SetValue(RunValue, $"\"{RunningPath}\"");
                else key.DeleteValue(RunValue, throwOnMissingValue: false);
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return e.Message;
        }
    }

    /// <summary>The launchd agent, the same one setup.sh writes (PATH so nowplaying-cli from Homebrew is found).</summary>
    internal static string PlistText(string program) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0"><dict>
          <key>Label</key><string>{Label}</string>
          <key>ProgramArguments</key><array><string>{SecurityElement.Escape(program)}</string></array>
          <key>EnvironmentVariables</key><dict>
            <key>PATH</key><string>/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin</string>
          </dict>
          <key>RunAtLoad</key><true/>
          <key>KeepAlive</key><dict><key>SuccessfulExit</key><false/></dict>
        </dict></plist>
        """;

    internal static string? PlistProgram(string plist) =>
        ProgramRegex().Match(plist) is { Success: true } m ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value) : null;

    [GeneratedRegex(@"<key>ProgramArguments</key>\s*<array>\s*<string>([^<]*)</string>")]
    private static partial Regex ProgramRegex();
}
