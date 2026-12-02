using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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

    // the same reference value is checked by the iOS and Android apps' tests
    private const string Fp = "a4a0c4f5e52df1451aecc8888a932e319f20a2aae3e132d9b2838b0d2f764bb3";

    [Fact]
    public void Proof_IsHmacOfThePinOverTheFingerprint() =>
        Assert.Equal("f958c122bf8910ca23adcc9a13dfca333bd587d730bcf61d4cd7b7295ed0eb90", PairingCodes.Proof("482913", Fp));

    [Fact]
    public void StartPin_IsSixDigits() => Assert.Matches("^[0-9]{6}$", new PairingCodes().StartPin(0).Pin);

    [Fact]
    public void ClaimPin_WorksOnceWithTheRightProof()
    {
        var codes = new PairingCodes();
        var (pin, _) = codes.StartPin(0);
        Assert.True(codes.ClaimPin(PairingCodes.Proof(pin, Fp), Fp, 1));
        Assert.False(codes.ClaimPin(PairingCodes.Proof(pin, Fp), Fp, 2)); // one phone per PIN
    }

    [Fact]
    public void ClaimPin_RefusesAProofMadeForAnotherCertificate()
    {
        // a phone that pinned a look-alike computer's certificate proves the PIN for that certificate, not this one
        var codes = new PairingCodes();
        var (pin, _) = codes.StartPin(0);
        Assert.False(codes.ClaimPin(PairingCodes.Proof(pin, new string('b', 64)), Fp, 1));
    }

    [Fact]
    public void ClaimPin_EndsAfterFiveMissesOrTwoMinutes()
    {
        var codes = new PairingCodes();
        var (pin, _) = codes.StartPin(0);
        for (var i = 0; i < PairingCodes.PinMaxFailures; i++) Assert.False(codes.ClaimPin(new string('0', 64), Fp, 1));
        Assert.False(codes.ClaimPin(PairingCodes.Proof(pin, Fp), Fp, 2));

        var (pin2, expiresAt) = codes.StartPin(0);
        Assert.False(codes.ClaimPin(PairingCodes.Proof(pin2, Fp), Fp, expiresAt + 1));
    }

    [Fact]
    public void BonjourTxt_CarriesWhatAPairingLinkCarries()
    {
        var txt = Bonjour.Txt("My Mac", Fp, 8776, ["192.168.1.5", "100.64.0.2"]);
        Assert.Equal("1", txt["v"]);
        Assert.Equal("My Mac", txt["pc"]);
        Assert.Equal(Fp, txt["fp"]);
        Assert.Equal("8776", txt["port"]);
        Assert.Equal("192.168.1.5,100.64.0.2", txt["h"]);
    }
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

public class LoginItemTests
{
    [Fact]
    public void Plist_StartsTheGivenProgramAndReadsBack()
    {
        var text = LoginItem.PlistText("/Users/a & b/DeskDeck/app/DeskDeckAgent");
        Assert.Contains("<string>my.deskdeck.agent</string>", text);
        Assert.Contains("<key>RunAtLoad</key><true/>", text);
        Assert.Contains("/opt/homebrew/bin", text); // nowplaying-cli from Homebrew
        Assert.Equal("/Users/a & b/DeskDeck/app/DeskDeckAgent", LoginItem.PlistProgram(text));
    }

#if !WINDOWS
    [Fact]
    public void Set_WritesAndRemovesTheLaunchAgent()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var saved = LoginItem.MacPlist;
        var dir = Path.Combine(Path.GetTempPath(), "deskdeck-test-" + Guid.NewGuid());
        LoginItem.MacPlist = Path.Combine(dir, "my.deskdeck.agent.plist");
        try
        {
            Assert.False(LoginItem.Enabled);
            Assert.Null(LoginItem.Set(true));
            Assert.True(LoginItem.Enabled);
            Assert.Equal(Environment.ProcessPath, LoginItem.Target());
            Assert.Null(LoginItem.Set(false));
            Assert.False(LoginItem.Enabled);
        }
        finally { LoginItem.MacPlist = saved; if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
#endif
}

public class TailscaleCertTests
{
    [Fact]
    public void ParseStatus_ReadsNameAndWhetherHttpsIsOn()
    {
        const string on = """{"BackendState":"Running","Self":{"DNSName":"desk.tail1.ts.net."},"CertDomains":["desk.tail1.ts.net"]}""";
        const string off = """{"BackendState":"Running","Self":{"DNSName":"desk.tail1.ts.net."},"CertDomains":null}""";
        const string stopped = """{"BackendState":"Stopped","Self":{"DNSName":"desk.tail1.ts.net."}}""";
        Assert.Equal(("desk.tail1.ts.net", true), TailscaleCert.ParseStatus(on));
        Assert.Equal(("desk.tail1.ts.net", false), TailscaleCert.ParseStatus(off));
        Assert.Equal(((string?)null, false), TailscaleCert.ParseStatus(stopped));
        Assert.Equal(((string?)null, false), TailscaleCert.ParseStatus("not json"));
        Assert.Equal(((string?)null, false), TailscaleCert.ParseStatus(null));
    }

    [Fact]
    public void FromPem_LoadsTheLeafWithItsKeyAndTheIntermediate()
    {
        using var rootKey = ECDsa.Create(); using var midKey = ECDsa.Create(); using var leafKey = ECDsa.Create();
        static CertificateRequest Req(string cn, ECDsa key, bool ca)
        {
            var r = new CertificateRequest(cn, key, HashAlgorithmName.SHA256);
            r.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, false, 0, true));
            if (ca) r.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            return r;
        }
        var from = DateTimeOffset.UtcNow.AddDays(-1);
        using var root = Req("CN=Test Root", rootKey, true).CreateSelfSigned(from, from.AddDays(400));
        using var mid = Req("CN=Test Intermediate", midKey, true).Create(root, from, from.AddDays(300), [5, 6, 7, 8]);
        using var midWithKey = mid.CopyWithPrivateKey(midKey);
        var notAfter = DateTimeOffset.UtcNow.AddDays(90);
        using var leaf = Req("CN=desk.tail1.ts.net", leafKey, false).Create(midWithKey, from, notAfter, [1, 2, 3, 4]);
        // what `tailscale cert --cert-file - --key-file -` prints: the chain without its root, leaf first, then the key
        var pem = leaf.ExportCertificatePem() + "\n" + mid.ExportCertificatePem() + "\n" + leafKey.ExportPkcs8PrivateKeyPem() + "\n";

        var made = TailscaleCert.FromPem(pem);
        Assert.NotNull(made);
        Assert.Equal(leaf.Thumbprint, made.Value.Context.TargetCertificate.Thumbprint);
        Assert.True(made.Value.Context.TargetCertificate.HasPrivateKey);
        Assert.Contains(made.Value.Context.IntermediateCertificates, c => c.Thumbprint == mid.Thumbprint);
        Assert.InRange((made.Value.Expires - notAfter).Duration().TotalSeconds, 0, 1);
        Assert.Null(TailscaleCert.FromPem("garbage"));
    }

    [Fact]
    public void For_GivesNothingBeforeACertificateIsReady()
    {
        var ts = new TailscaleCert();
        Assert.Null(ts.For("desk.tail1.ts.net"));
        Assert.Null(ts.For(null));
    }
}

public class PhoneInstallTests
{
    [Fact]
    public void ParseDevices_ReadsSerialStateAndModel()
    {
        const string text = "* daemon started successfully\nList of devices attached\n" +
            "10AC1D2E3F\tdevice usb:1-1 product:PD2111 model:V2111_A device:2111 transport_id:3\n" +
            "R58N12345\tunauthorized usb:1-2 transport_id:4\n" +
            "emulator-5554\tdevice product:sdk_gphone64_arm64 model:sdk_gphone64_arm64 device:emu64a transport_id:1\n\n";
        var phones = PhoneInstall.ParseDevices(text);
        Assert.Equal(3, phones.Count);
        Assert.Equal(new PhoneInstall.Phone("10AC1D2E3F", "device", "V2111 A"), phones[0]);
        Assert.Equal(new PhoneInstall.Phone("R58N12345", "unauthorized", null), phones[1]);
        Assert.Equal("emulator-5554", phones[2].Serial);
        Assert.Empty(PhoneInstall.ParseDevices("List of devices attached\n\n"));
    }

    [Theory]
    [InlineData("Failure [INSTALL_FAILED_UPDATE_INCOMPATIBLE: signatures do not match]", "Uninstall")]
    [InlineData("Failure [INSTALL_FAILED_USER_RESTRICTED: Install canceled by user]", "Install via USB")]
    [InlineData("Failure [INSTALL_FAILED_VERIFICATION_FAILURE]", "Verify apps over USB")]
    [InlineData("adb: device unauthorized.", "Allow")]
    [InlineData("something new\nFailure [WHATEVER]", "Failure [WHATEVER]")]
    public void Explain_SaysWhatToDo(string output, string expected) => Assert.Contains(expected, PhoneInstall.Explain(output));
}
