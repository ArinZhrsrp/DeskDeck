using System.Diagnostics;

namespace DeskDeck.Agent;

/// <summary>
/// Installs the DeskDeck Android app on a phone plugged in over USB, as PhoneBox's setup does: with adb, so none of the
/// phone's own blocks on APKs from outside the Play Store get in the way (unknown sources, Vivo's account password,
/// Samsung's Auto Blocker). The phone needs USB debugging on and this computer allowed once.
/// The APK is the one setup.sh / setup.ps1 put next to the agent (phone/DeskDeck.apk).
/// </summary>
public static class PhoneInstall
{
    public const string Package = "my.deskdeck.app";

    public sealed record Phone(string Serial, string State, string? Model);

    public sealed record Result(bool Ok, string Message);

    /// <summary>The APK setup put beside the agent, or DESKDECK_APK.</summary>
    public static string? Apk()
    {
        var path = Environment.GetEnvironmentVariable("DESKDECK_APK") is { Length: > 0 } env ? env : Path.Combine(AppContext.BaseDirectory, "phone", "DeskDeck.apk");
        return File.Exists(path) ? path : null;
    }

    /// <summary>adb from DESKDECK_ADB, the Android SDK, Homebrew or the PATH.</summary>
    public static string? Adb()
    {
        if (Environment.GetEnvironmentVariable("DESKDECK_ADB") is { Length: > 0 } env && File.Exists(env)) return env;
        var exe = OperatingSystem.IsWindows() ? "adb.exe" : "adb";
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var places = new List<string>();
        foreach (var sdk in new[] { Environment.GetEnvironmentVariable("ANDROID_HOME"), Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT") })
            if (!string.IsNullOrEmpty(sdk)) places.Add(Path.Combine(sdk, "platform-tools", exe));
        if (OperatingSystem.IsWindows())
            places.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools", exe));
        else
            places.AddRange([Path.Combine(home, "Library", "Android", "sdk", "platform-tools", exe), Path.Combine(home, "Android", "Sdk", "platform-tools", exe),
                "/opt/homebrew/bin/adb", "/usr/local/bin/adb", "/usr/bin/adb"]);
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            places.Add(Path.Combine(dir, exe));
        return places.FirstOrDefault(File.Exists);
    }

    /// <summary>The phones adb sees. Emulators are left out unless <paramref name="emulators"/> (tests, development).</summary>
    public static IReadOnlyList<Phone> Phones(string adb, bool emulators = false)
    {
        var (code, output) = Run(adb, 10_000, "devices", "-l");
        return code == 0 ? ParseDevices(output).Where(p => emulators || !p.Serial.StartsWith("emulator-", StringComparison.Ordinal)).ToList() : [];
    }

    /// <summary>`adb devices -l`: "SERIAL  device usb:1-1 product:x model:V2111 device:y transport_id:3".</summary>
    internal static IReadOnlyList<Phone> ParseDevices(string text)
    {
        var phones = new List<Phone>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.Ordinal) || line.StartsWith('*')) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var model = parts.Skip(2).FirstOrDefault(p => p.StartsWith("model:", StringComparison.Ordinal))?[6..].Replace('_', ' ');
            phones.Add(new Phone(parts[0], parts[1], model));
        }
        return phones;
    }

    /// <summary>Installs (or updates) the app on one phone and opens it there.</summary>
    public static Result Install(string adb, string apk, string serial)
    {
        // the phone may ask first (Vivo, Xiaomi: "Install via USB?"), so give the person time to answer it
        var (code, output) = Run(adb, 180_000, "-s", serial, "install", "-r", apk);
        if (code != 0 && output.Contains("splice failed", StringComparison.OrdinalIgnoreCase))
            (code, output) = Run(adb, 180_000, "-s", serial, "install", "-r", "--no-streaming", apk);
        if (code != 0 || !output.Contains("Success", StringComparison.Ordinal)) return new(false, Explain(output));
        Run(adb, 10_000, "-s", serial, "shell", "monkey", "-p", Package, "-c", "android.intent.category.LAUNCHER", "1");
        return new(true, "DeskDeck dah dipasang dan dibuka di telefon. Pair dengan PIN: tekan \"Pair dengan PIN\" di atas.");
    }

    /// <summary>What went wrong, in words a person can act on.</summary>
    internal static string Explain(string output)
    {
        if (output.Contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE", StringComparison.Ordinal))
            return "Telefon dah ada DeskDeck lain (dibina di komputer lain). Uninstall DeskDeck di telefon dulu, kemudian cuba lagi.";
        if (output.Contains("INSTALL_FAILED_USER_RESTRICTED", StringComparison.Ordinal) || output.Contains("INSTALL_FAILED_ABORTED", StringComparison.Ordinal))
            return "Telefon tolak pemasangan. Di Developer options hidupkan \"Install via USB\" (Vivo, Xiaomi, OPPO), dan tekan Allow/Install bila telefon tanya.";
        if (output.Contains("INSTALL_FAILED_VERIFICATION_FAILURE", StringComparison.Ordinal))
            return "Play Protect atau pemeriksaan telefon tolak app ni. Di Developer options matikan \"Verify apps over USB\", kemudian cuba lagi.";
        if (output.Contains("INSTALL_FAILED_INSUFFICIENT_STORAGE", StringComparison.Ordinal))
            return "Storan telefon penuh.";
        if (output.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))
            return "Telefon belum benarkan komputer ni. Buka kunci telefon dan tekan Allow pada \"Allow USB debugging?\".";
        if (output.Contains("timed out", StringComparison.OrdinalIgnoreCase))
            return "Telefon tak jawab. Buka kunci telefon dan tengok kalau ada soalan di skrin.";
        var last = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
        return "Tak berjaya: " + (last.Length > 200 ? last[..200] : last);
    }

    /// <summary>Runs adb and returns its exit code and everything it printed (stdout and stderr). -1 when it timed out.</summary>
    private static (int Code, string Output) Run(string adb, int timeoutMs, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(adb) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return (-1, "adb did not start");
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return (-1, "timed out"); }
            return (p.ExitCode, o.Result + "\n" + e.Result);
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }
}
