using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace DeskDeck.Agent;

/// <summary>
/// Now playing on macOS from the system's Now Playing (what the menu bar's media controls show, browsers included) through
/// nowplaying-cli (brew install nowplaying-cli). Without it, Spotify and Music are read through AppleScript while they run.
/// A reading starts a helper, so it is taken only while a phone is asking (at most every 1.5 s), never in the background.
/// </summary>
internal sealed class MacMedia : IMediaSource
{
    private const long MaxAgeMs = 1500;
    private readonly Lock _gate = new();
    private readonly string? _cli = FindCli();
    private NowPlaying _now = NowPlaying.Nothing;
    private long _readAt;
    private long _fetchedTicks; // when _now's position was true
    private bool _refreshing;
    private (string Key, byte[] Data, string Type)? _art;

    public NowPlaying Current
    {
        get
        {
            NowPlaying now; long fetched; bool start = false;
            lock (_gate)
            {
                now = _now; fetched = _fetchedTicks;
                if (!_refreshing && Environment.TickCount64 - _readAt >= MaxAgeMs) { _refreshing = true; start = true; }
            }
            if (start) _ = Task.Run(Refresh);
            if (!now.Playing || now.DurationMs <= 0) return now;
            // the position moves on between readings
            var elapsed = (long)((Stopwatch.GetTimestamp() - fetched) * 1000.0 / Stopwatch.Frequency);
            return now with { PositionMs = Math.Min(now.DurationMs, now.PositionMs + elapsed) };
        }
    }

    public (byte[] Data, string Type)? Art(string key)
    {
        lock (_gate) return _art is { } a && a.Key == key ? (a.Data, a.Type) : null;
    }

    public async Task<bool> Command(string action)
    {
        if (!Media.Actions.Contains(action)) return false;
        bool ok;
        if (_cli is not null)
        {
            var arg = action switch { "playpause" => "togglePlayPause", "next" => "next", _ => "previous" };
            ok = await Task.Run(() => Sh.Run(_cli, arg) is not null);
        }
        else
        {
            var app = Running("Spotify") ? "Spotify" : Running("Music") ? "Music" : null;
            var verb = action switch { "playpause" => "playpause", "next" => "next track", _ => "previous track" };
            ok = app is not null && await Task.Run(() => Sh.Run("osascript", "-e", $"tell application \"{app}\" to {verb}") is not null);
        }
        lock (_gate) _readAt = 0; // read again at once, so the phone shows the new state
        return ok;
    }

    private void Refresh()
    {
        try
        {
            var now = _cli is not null ? ReadCli() : ReadAppleScript();
            lock (_gate) { _now = now; _fetchedTicks = Stopwatch.GetTimestamp(); }
        }
        catch { /* keep the last reading */ }
        finally { lock (_gate) { _readAt = Environment.TickCount64; _refreshing = false; } }
    }

    private NowPlaying ReadCli()
    {
        var json = Sh.Run(_cli!, "get-raw");
        if (string.IsNullOrWhiteSpace(json) || json.Trim() == "null") return NowPlaying.Nothing;
        return Parse(json, (data, type) => KeepArt(data, type));
    }

    /// <summary>nowplaying-cli's get-raw JSON (keys kMRMediaRemoteNowPlayingInfo…). The art goes to <paramref name="keepArt"/>.</summary>
    internal static NowPlaying Parse(string json, Func<byte[], string, string?>? keepArt = null)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return NowPlaying.Nothing;
        const string P = "kMRMediaRemoteNowPlayingInfo";
        string S(string k) => root.TryGetProperty(P + k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        double D(string k) => root.TryGetProperty(P + k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        var title = S("Title");
        if (title.Length == 0) return NowPlaying.Nothing;
        string? artKey = null;
        if (keepArt is not null && S("ArtworkData") is { Length: > 0 } b64)
        {
            try { artKey = keepArt(Convert.FromBase64String(b64), S("ArtworkMIMEType") is { Length: > 0 } mime ? mime : "image/jpeg"); }
            catch (FormatException) { }
        }
        var bundle = root.TryGetProperty("kMRMediaRemoteNowPlayingApplicationBundleIdentifier", out var bi) && bi.ValueKind == JsonValueKind.String
            ? bi.GetString() : S("ClientBundleIdentifier");
        return new(AppName(bundle), title, S("Artist"), S("Album"), D("PlaybackRate") > 0,
            (long)(D("ElapsedTime") * 1000), (long)(D("Duration") * 1000), artKey, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    internal static string? AppName(string? bundle) => bundle switch
    {
        null or "" => null,
        "com.google.Chrome" => "Chrome",
        "com.apple.Safari" => "Safari",
        "com.microsoft.edgemac" => "Edge",
        "com.brave.Browser" => "Brave",
        "org.mozilla.firefox" => "Firefox",
        "com.spotify.client" => "Spotify",
        "com.apple.Music" => "Music",
        "com.apple.podcasts" => "Podcasts",
        "com.google.Chrome.app.cinhimbnkkaeohfgghhklpknlkffjgod" => "YouTube Music",
        _ => bundle[(bundle.LastIndexOf('.') + 1)..],
    };

    private string? KeepArt(byte[] data, string type)
    {
        if (data.Length is 0 or > 5 * 1024 * 1024) return null;
        var key = Convert.ToHexString(SHA256.HashData(data))[..16].ToLowerInvariant();
        lock (_gate) if (_art?.Key != key) _art = (key, data, type);
        return key;
    }

    /// <summary>Spotify or Music through AppleScript, only while one of them runs (asking a closed app would open it).</summary>
    private static NowPlaying ReadAppleScript()
    {
        var app = Running("Spotify") ? "Spotify" : Running("Music") ? "Music" : null;
        if (app is null) return NowPlaying.Nothing;
        var durationMs = app == "Spotify" ? "(duration of current track)" : "((duration of current track) * 1000)";
        var script = $"""
            tell application "{app}"
              if player state is stopped then return ""
              set t to current track
              return (name of t) & tab & (artist of t) & tab & (album of t) & tab & (player state as string) & tab & ((player position * 1000) as integer) & tab & ({durationMs} as integer)
            end tell
            """;
        var line = Sh.Run("osascript", "-e", script)?.TrimEnd('\n');
        var f = line?.Split('\t');
        if (f is not { Length: 6 } || f[0].Length == 0) return NowPlaying.Nothing;
        long.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pos);
        long.TryParse(f[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var dur);
        return new(app, f[0], f[1], f[2], f[3] == "playing", pos, dur, null, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    private static bool Running(string name) => Process.GetProcessesByName(name).Length > 0;

    private static string? FindCli() =>
        new[] { "/opt/homebrew/bin/nowplaying-cli", "/usr/local/bin/nowplaying-cli" }.FirstOrDefault(File.Exists);
}
