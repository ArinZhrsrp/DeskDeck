using DeskDeck.Agent;
using Xunit;

public class PairingTests
{
    [Fact]
    public void Claim_WorksOnceForTheCurrentCode()
    {
        var codes = new PairingCodes();
        var (code, _) = codes.Start(1_000);
        Assert.True(codes.Claim(code, 2_000));
        Assert.False(codes.Claim(code, 3_000)); // one phone per code
        Assert.Equal(1, codes.Claims);
    }

    [Fact]
    public void Claim_RefusesAnExpiredCode()
    {
        var codes = new PairingCodes();
        var (code, expiresAt) = codes.Start(1_000);
        Assert.False(codes.Claim(code, expiresAt + 1));
    }

    [Fact]
    public void Claim_DropsTheCodeAfterTooManyWrongTries()
    {
        var codes = new PairingCodes();
        var (code, _) = codes.Start(0);
        for (var i = 0; i < PairingCodes.MaxFailures; i++) Assert.False(codes.Claim("wrong-code-xxxxxxxx", 1));
        Assert.False(codes.Claim(code, 2));
    }

    [Fact]
    public void Start_MakesACodeThePhoneAppsAccept()
    {
        var (code, _) = new PairingCodes().Start(0);
        Assert.Matches("^[A-Za-z0-9_-]{16,64}$", code); // the PhoneBox apps refuse anything else
    }

    [Fact]
    public void Link_CarriesTheFieldsThePhoneAppsRead()
    {
        var link = PairingCodes.Link("My Mac", new string('a', 64), 8776, ["192.168.1.5", "100.64.0.2"], "CODE_code-1234567");
        Assert.Equal("deskdeck://pair?v=1&pc=My%20Mac&fp=" + new string('a', 64) + "&port=8776&h=192.168.1.5,100.64.0.2&c=CODE_code-1234567", link);
    }

    [Fact]
    public void Check_IsTheFingerprintsStartInTwoGroups() => Assert.Equal("A4A0 C4F5", PairingCodes.Check("a4a0c4f5e52df1451aec"));
}

public class LanTests
{
    [Theory]
    [InlineData("Bearer secret", true)]
    [InlineData("Bearer secrets", false)]
    [InlineData("bearer secret", false)]
    [InlineData("secret", false)]
    [InlineData(null, false)]
    public void Authorized_NeedsTheExactKey(string? header, bool expected) => Assert.Equal(expected, Lan.Authorized(header, "secret"));

    [Fact]
    public void Authorized_RefusesWhenNoKeyIsSet() => Assert.False(Lan.Authorized("Bearer ", ""));

    [Fact]
    public void Certificate_IsKeptBetweenStarts()
    {
        var dir = Path.Combine(Path.GetTempPath(), "deskdeck-test-" + Guid.NewGuid());
        try
        {
            var first = Lan.Fingerprint(Lan.Certificate(dir));
            var second = Lan.Fingerprint(Lan.Certificate(dir));
            Assert.Equal(first, second); // a new certificate would break every pairing
            Assert.Matches("^[0-9a-f]{64}$", first);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class ConfigTests
{
    [Fact]
    public void Load_MakesAKeyOnceAndKeepsIt()
    {
        var dir = Path.Combine(Path.GetTempPath(), "deskdeck-test-" + Guid.NewGuid());
        try
        {
            var a = Config.Load(dir);
            var b = Config.Load(dir);
            Assert.False(string.IsNullOrEmpty(a.Token));
            Assert.Equal(a.Token, b.Token);
            Assert.Equal(8776, b.LanPort);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class StatsTests
{
    [Fact]
    public void MacUsedMemory_CountsAppWiredAndCompressedPages()
    {
        const string vm = """
            Mach Virtual Memory Statistics: (page size of 16384 bytes)
            Pages free:                               10000.
            Pages active:                            200000.
            Pages wired down:                        100000.
            Pages purgeable:                          20000.
            Anonymous pages:                         300000.
            Pages occupied by compressor:             50000.
            """;
        Assert.Equal((300000L - 20000 + 100000 + 50000) * 16384, SystemStats.MacUsedMemory(vm));
    }

    [Fact]
    public void ParseGpu_TakesTheBusiestGpu()
    {
        const string ioreg = """
            "PerformanceStatistics" = {"Device Utilization %"=12,"Renderer Utilization %"=10}
            "PerformanceStatistics" = {"Device Utilization %"=37}
            """;
        Assert.Equal(37, SystemStats.ParseGpu(ioreg));
        Assert.Null(SystemStats.ParseGpu(""));
    }
}

#if !WINDOWS
public class MacMediaTests
{
    [Fact]
    public void Parse_ReadsNowplayingCli()
    {
        const string json = """
            {"kMRMediaRemoteNowPlayingInfoTitle":"Menyesal","kMRMediaRemoteNowPlayingInfoArtist":"6ixth Sense",
             "kMRMediaRemoteNowPlayingInfoAlbum":"+ - x /","kMRMediaRemoteNowPlayingInfoDuration":266.36,
             "kMRMediaRemoteNowPlayingInfoElapsedTime":12.5,"kMRMediaRemoteNowPlayingInfoPlaybackRate":1,
             "kMRMediaRemoteNowPlayingInfoClientBundleIdentifier":"com.google.Chrome"}
            """;
        var now = MacMedia.Parse(json);
        Assert.Equal("Chrome", now.App);
        Assert.Equal("Menyesal", now.Title);
        Assert.Equal("6ixth Sense", now.Artist);
        Assert.True(now.Playing);
        Assert.Equal(12_500, now.PositionMs);
        Assert.Equal(266_360, now.DurationMs);
    }

    [Fact]
    public void Parse_NothingWithoutATitle() => Assert.Equal(NowPlaying.Nothing, MacMedia.Parse("""{"kMRMediaRemoteNowPlayingInfoPlaybackRate":0}"""));

    [Fact]
    public void Parse_KeepsTheCoverArt()
    {
        byte[]? kept = null;
        var now = MacMedia.Parse("""{"kMRMediaRemoteNowPlayingInfoTitle":"T","kMRMediaRemoteNowPlayingInfoArtworkData":"AQID"}""",
            (data, type) => { kept = data; return "key1"; });
        Assert.Equal([1, 2, 3], kept);
        Assert.Equal("key1", now.ArtKey);
    }
}
#endif
