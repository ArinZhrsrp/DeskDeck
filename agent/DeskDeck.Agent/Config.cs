using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskDeck.Agent;

/// <summary>Where DeskDeck keeps its files: ~/Library/Application Support/DeskDeck on macOS, %APPDATA%\DeskDeck on Windows.</summary>
public static class AppPaths
{
    public static string ConfigDir { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskDeck");

    /// <summary>Makes a file readable by its owner only (the certificate and the phone key are secrets).</summary>
    public static void RestrictToOwner(string path)
    {
        if (OperatingSystem.IsWindows()) return; // %APPDATA% is already per user
        try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { /* best effort */ }
    }

    public static void WritePrivate(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        RestrictToOwner(tmp);
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>
/// DeskDeck's settings (config.json). The phone key (<see cref="Token"/>) is made on first start and handed to a phone
/// only through a pairing; changing it ("forget all phones") makes every paired phone pair again.
/// </summary>
public sealed class Config
{
    /// <summary>The settings page, on this computer only.</summary>
    public int LocalPort { get; set; } = 8775;
    /// <summary>The HTTPS port phones use over Wi-Fi.</summary>
    public int LanPort { get; set; } = 8776;
    public string Token { get; set; } = "";

    [JsonIgnore] public string Path { get; private set; } = "";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static Config Load(string? dir = null)
    {
        dir ??= AppPaths.ConfigDir;
        var path = System.IO.Path.Combine(dir, "config.json");
        Config cfg;
        try { cfg = File.Exists(path) ? JsonSerializer.Deserialize<Config>(File.ReadAllText(path), Json) ?? new() : new(); }
        catch (JsonException) { cfg = new(); }
        cfg.Path = path;
        if (cfg.LocalPort is <= 0 or > 65535) cfg.LocalPort = 8775;
        if (cfg.LanPort is <= 0 or > 65535) cfg.LanPort = 8776;
        if (string.IsNullOrEmpty(cfg.Token)) { cfg.Token = NewToken(); cfg.Save(); }
        return cfg;
    }

    public void Save() => AppPaths.WritePrivate(Path, JsonSerializer.SerializeToUtf8Bytes(this, Json));

    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
