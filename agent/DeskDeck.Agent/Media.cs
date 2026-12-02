namespace DeskDeck.Agent;

/// <summary>What is playing. Position and duration in milliseconds; <see cref="ArtKey"/> names the cover art at /api/art.</summary>
public sealed record NowPlaying(string? App, string Title, string Artist, string Album, bool Playing, long PositionMs,
    long DurationMs, string? ArtKey, long At)
{
    public static readonly NowPlaying Nothing = new(null, "", "", "", false, 0, 0, null, 0);
}

/// <summary>Now playing and its play / pause / next / previous buttons.</summary>
public interface IMediaSource
{
    NowPlaying Current { get; }
    /// <summary>The cover art bytes and type for <see cref="NowPlaying.ArtKey"/>, or null.</summary>
    (byte[] Data, string Type)? Art(string key);
    /// <summary>playpause, next or previous. False when nothing took the command.</summary>
    Task<bool> Command(string action);
}

public static class Media
{
    public static readonly string[] Actions = ["playpause", "next", "previous"];

    public static IMediaSource Create()
    {
#if WINDOWS
        return new WindowsMedia();
#else
        return OperatingSystem.IsMacOS() ? new MacMedia() : new NoMedia();
#endif
    }
}

internal sealed class NoMedia : IMediaSource
{
    public NowPlaying Current => NowPlaying.Nothing;
    public (byte[] Data, string Type)? Art(string key) => null;
    public Task<bool> Command(string action) => Task.FromResult(false);
}
