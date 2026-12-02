#if WINDOWS
using System.Security.Cryptography;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace DeskDeck.Agent;

/// <summary>
/// Now playing on Windows from the system media session (the volume flyout's media controls: Spotify, browsers, the Media
/// Player…), read when a phone asks, at most every 1.5 s. Buttons go to the same session.
/// </summary>
internal sealed class WindowsMedia : IMediaSource
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private NowPlaying _now = NowPlaying.Nothing;
    private long _readAt;
    private (string Key, byte[] Data, string Type)? _art;
    private string _artFor = "";

    public NowPlaying Current
    {
        get
        {
            if (Environment.TickCount64 - Volatile.Read(ref _readAt) >= 1500 && _gate.Wait(0))
                _ = Task.Run(async () => { try { await Refresh(); } finally { Volatile.Write(ref _readAt, Environment.TickCount64); _gate.Release(); } });
            return _now;
        }
    }

    public (byte[] Data, string Type)? Art(string key) => _art is { } a && a.Key == key ? (a.Data, a.Type) : null;

    public async Task<bool> Command(string action)
    {
        var session = (await Manager())?.GetCurrentSession();
        if (session is null) return false;
        var ok = action switch
        {
            "playpause" => await session.TryTogglePlayPauseAsync(),
            "next" => await session.TrySkipNextAsync(),
            "previous" => await session.TrySkipPreviousAsync(),
            _ => false,
        };
        Volatile.Write(ref _readAt, 0);
        return ok;
    }

    private async Task<GlobalSystemMediaTransportControlsSessionManager?> Manager()
    {
        try { return _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); }
        catch { return null; }
    }

    private async Task Refresh()
    {
        try
        {
            var session = (await Manager())?.GetCurrentSession();
            if (session is null) { _now = NowPlaying.Nothing; return; }
            var props = await session.TryGetMediaPropertiesAsync();
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            var playing = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var position = timeline.Position;
            if (playing) position += DateTimeOffset.Now - timeline.LastUpdatedTime; // the session updates its position rarely
            var title = props?.Title ?? "";
            string? artKey = _art?.Key;
            var artFor = title + "\u0001" + props?.Artist;
            if (artFor != _artFor && props?.Thumbnail is { } thumb)
            {
                _artFor = artFor;
                artKey = await ReadArt(thumb);
            }
            var app = session.SourceAppUserModelId;
            _now = title.Length == 0 ? NowPlaying.Nothing : new(AppName(app), title, props?.Artist ?? "", props?.AlbumTitle ?? "", playing,
                (long)Math.Max(0, position.TotalMilliseconds), (long)timeline.EndTime.TotalMilliseconds, artKey, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        catch { /* keep the last reading */ }
    }

    private async Task<string?> ReadArt(IRandomAccessStreamReference thumb)
    {
        try
        {
            using var stream = await thumb.OpenReadAsync();
            if (stream.Size is 0 or > 5 * 1024 * 1024) return null;
            var buffer = new byte[stream.Size];
            using var reader = new DataReader(stream);
            await reader.LoadAsync((uint)stream.Size);
            reader.ReadBytes(buffer);
            var key = Convert.ToHexString(SHA256.HashData(buffer))[..16].ToLowerInvariant();
            _art = (key, buffer, string.IsNullOrEmpty(stream.ContentType) ? "image/jpeg" : stream.ContentType);
            return key;
        }
        catch { return null; }
    }

    private static string? AppName(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (id.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        if (id.Contains("chrome", StringComparison.OrdinalIgnoreCase)) return "Chrome";
        if (id.Contains("msedge", StringComparison.OrdinalIgnoreCase)) return "Edge";
        if (id.Contains("firefox", StringComparison.OrdinalIgnoreCase)) return "Firefox";
        var name = id.Split('!')[0];
        name = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return name[(name.LastIndexOfAny(['\\', '.', '_']) + 1)..];
    }
}
#endif
