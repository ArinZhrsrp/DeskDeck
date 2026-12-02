using System.Net;
using System.Net.Security;
using System.Text.Json;
using DeskDeck.Agent;
using Microsoft.AspNetCore.Server.Kestrel.Https;

// DeskDeck agent. Two listeners:
//  - http://127.0.0.1:<LocalPort>: the settings page (pairing QR code) and the same API, for this computer only.
//  - https://<any>:<LanPort>: the phones over Wi-Fi, with the pinned certificate and the phone key on every request
//    (the exchange the PhoneBox phone apps expect, so they work with DeskDeck once renamed).

if (args.SkipWhile(a => a != "--config").Skip(1).FirstOrDefault() is { Length: > 0 } dir) AppPaths.ConfigDir = dir;
var cfg = Config.Load();
var cert = Lan.Certificate();
var fingerprint = Lan.Fingerprint(cert);
var codes = new PairingCodes();
var selfSigned = SslStreamCertificateContext.Create(cert, additionalCertificates: null);
var tailscale = new TailscaleCert();

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Logging.SetMinimumLevel(LogLevel.Warning).AddFilter("DeskDeck", LogLevel.Information);
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 64 * 1024;
    k.Listen(IPAddress.Loopback, cfg.LocalPort);
    // a browser that asks for this computer's Tailscale name gets the real Tailscale certificate; everything else (the
    // phone apps connect by address) gets the pinned self-signed one
    k.Listen(IPAddress.Any, cfg.LanPort, o => o.UseHttps(new TlsHandshakeCallbackOptions
    {
        OnConnection = c => ValueTask.FromResult(new SslServerAuthenticationOptions
        {
            ServerCertificateContext = tailscale.For(c.ClientHelloInfo.ServerName) ?? selfSigned,
        }),
    }));
});
builder.Services.AddHostedService(_ => tailscale);
builder.Services.AddSingleton<SystemStats>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SystemStats>());
// the computer on the network for PIN pairing (Bonjour)
builder.Services.AddHostedService(sp => new Bonjour(fingerprint, cfg.LanPort, sp.GetRequiredService<ILoggerFactory>().CreateLogger("DeskDeck")));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

var app = builder.Build();
var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DeskDeck");
tailscale.Log = log;
var stats = app.Services.GetRequiredService<SystemStats>();
var media = Media.Create();
var windows = WindowMover.Create();
const string NoWindows = "Windows by monitor works on macOS and Windows";
long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
bool IsLocal(HttpContext c) => c.Connection.LocalPort == cfg.LocalPort;

// ---------------------------------------------------------------- the gate in front of every request
// the panel calls /agent/api/…: the apps forward that to /api, and in a phone's browser it arrives as it is
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/agent/api", out var rest)) ctx.Request.Path = "/api" + rest;
    await next();
});
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path;
    if (IsLocal(ctx))
    {
        // a web page in a browser on this computer must not drive the agent: only the settings page's own origin
        if (ctx.Request.Headers.Origin is { Count: > 0 } origin && origin.ToString() != $"http://127.0.0.1:{cfg.LocalPort}" && origin.ToString() != $"http://localhost:{cfg.LocalPort}")
        { ctx.Response.StatusCode = 403; return; }
        await next();
        return;
    }
    // Wi-Fi: the phone apps never send Origin; the panel in a phone's browser sends its own (https://<this computer>:<LanPort>).
    // Any other web page is refused.
    if (ctx.Request.Headers.Origin is { Count: > 0 } lanOrigin && lanOrigin.ToString() != $"https://{ctx.Request.Host}") { ctx.Response.StatusCode = 403; return; }
    // the panel itself, its icons, and what a browser needs to pair: no key (the API behind it needs one)
    if (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method))
    {
        if (path == "/") { ctx.Response.Redirect("/app/"); return; }
        if (path.StartsWithSegments("/app") || path == "/api/pair/hello")
        {
            ctx.Response.Headers.XFrameOptions = "DENY";
            ctx.Response.Headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' blob: data:; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            await next();
            return;
        }
    }
    if (path == "/api/pair/claim" && HttpMethods.IsPost(ctx.Request.Method))
    {
        ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = 1024;
        await next();
        return;
    }
    if (path.StartsWithSegments("/api/pair") || path.StartsWithSegments("/api/login-item") || path == "/" || path.StartsWithSegments("/settings")) { ctx.Response.StatusCode = 404; return; }
    if (!Lan.Authorized(ctx.Request.Headers.Authorization, cfg.Token)) { ctx.Response.StatusCode = 403; return; }
    await next();
});

// ---------------------------------------------------------------- panel preview (development, this computer only)
// With DESKDECK_PANEL_DIR set to android/app/src/main/assets/www, the panel opens at http://127.0.0.1:<LocalPort>/panel/
// in a browser, and its /agent/api/… requests reach the API as the phone app forwards them.
if (Environment.GetEnvironmentVariable("DESKDECK_PANEL_DIR") is { Length: > 0 } panelDir && Directory.Exists(panelDir))
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.GetFullPath(panelDir)),
        RequestPath = "/panel",
        OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-store",
    });
    app.MapGet("/panel", () => Results.Redirect("/panel/index.html"));
}
// ---------------------------------------------------------------- the panel for a phone's browser: https://<computer>:<LanPort>/app/
var appDir = Environment.GetEnvironmentVariable("DESKDECK_PANEL_DIR") is { Length: > 0 } devPanel && Directory.Exists(devPanel)
    ? Path.GetFullPath(devPanel) : Path.Combine(AppContext.BaseDirectory, "panel");
if (Directory.Exists(appDir))
{
    var appFiles = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(appDir);
    var types = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
    types.Mappings[".webmanifest"] = "application/manifest+json";
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = appFiles, RequestPath = "/app" });
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = appFiles, RequestPath = "/app", ContentTypeProvider = types,
        OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache",
    });
}

// routes are matched here, after the path rewrite above
app.UseRouting();
app.MapGet("/app", () => Results.Redirect("/app/"));

// ---------------------------------------------------------------- settings page and pairing (this computer only)
app.MapGet("/", () => Results.File(Path.Combine(AppContext.BaseDirectory, "wwwroot", "settings.html"), "text/html; charset=utf-8"));
app.MapPost("/api/pair/start", () =>
{
    var (code, expiresAt) = codes.Start(Now());
    var hosts = Lan.Addresses();
    var link = PairingCodes.Link(Environment.MachineName, fingerprint, cfg.LanPort, hosts, code);
    return Results.Json(new { pc = Environment.MachineName, hosts, port = cfg.LanPort, expiresAt, claims = codes.Claims,
        check = PairingCodes.Check(fingerprint), link, qr = PairingCodes.Svg(link) });
});
app.MapPost("/api/pair/cancel", () => { codes.Cancel(); codes.CancelPin(); return Results.Ok(); });
app.MapPost("/api/pair/pin", () =>
{
    var (pin, expiresAt) = codes.StartPin(Now());
    return Results.Json(new { pin, expiresAt, claims = codes.Claims, check = PairingCodes.Check(fingerprint), pc = Environment.MachineName });
});
// what a phone's browser shows before it pairs: which computer, and the certificate the proof is made over
app.MapGet("/api/pair/hello", () => Results.Json(new { pc = Environment.MachineName, fingerprint, check = PairingCodes.Check(fingerprint) }));
// the address a phone opens in its browser, and its QR code (settings page)
// the Tailscale name comes first when its certificate is ready: the browser trusts it, with no warning
object WebInfo()
{
    var ts = tailscale.Now;
    var secure = ts.State == TailscaleCert.State.Ready ? $"https://{ts.Name}:{cfg.LanPort}/" : null;
    var urls = Lan.Addresses().Select(h => $"https://{h}:{cfg.LanPort}/").ToArray();
    var first = secure ?? urls.FirstOrDefault();
    return new
    {
        secure, urls, qr = first is null ? null : PairingCodes.Svg(first),
        // for a phone without Tailscale: the Wi-Fi address (the browser warns about the certificate once)
        wifiQr = urls.Length > 0 ? PairingCodes.Svg(urls[0]) : null,
        tailscale = new { state = ts.State.ToString().ToLowerInvariant(), name = ts.Name, expires = ts.Expires?.ToUnixTimeMilliseconds() },
    };
}
app.MapGet("/api/pair/web", () => Results.Json(WebInfo()));
// "Semak semula" on the settings page, after switching HTTPS on in the Tailscale admin console
app.MapPost("/api/pair/tailscale", async () => { await tailscale.RefreshAsync(); return Results.Json(WebInfo()); });
app.MapGet("/api/pair/status", () => Results.Json(new { claims = codes.Claims, check = PairingCodes.Check(fingerprint), hosts = Lan.Addresses(), port = cfg.LanPort }));
app.MapPost("/api/pair/forget", () =>
{
    cfg.Token = Config.NewToken();
    cfg.Save();
    log.LogInformation("pairing: every phone forgotten (new phone key)");
    return Results.Ok(new { ok = true });
});

// The Android app on a phone plugged in over USB (settings page; under /api/pair, so this computer only)
var showEmulators = Environment.GetEnvironmentVariable("DESKDECK_EMULATORS") == "1";
app.MapGet("/api/pair/usb", async () =>
{
    var adb = PhoneInstall.Adb();
    var phones = adb is null ? [] : await Task.Run(() => PhoneInstall.Phones(adb, showEmulators));
    return Results.Json(new { adb = adb is not null, apk = PhoneInstall.Apk() is not null, phones });
});
app.MapPost("/api/pair/usb/install", async (string serial) =>
{
    if (PhoneInstall.Adb() is not { } adb) return Results.Json(new PhoneInstall.Result(false, "adb tak dijumpai di komputer ni."));
    if (PhoneInstall.Apk() is not { } apk) return Results.Json(new PhoneInstall.Result(false, "Fail APK tiada. Jalankan setup sekali lagi untuk bina app Android."));
    var result = await Task.Run(() => PhoneInstall.Install(adb, apk, serial));
    log.LogInformation("USB install on {Serial}: {Message}", serial, result.Ok ? "installed" : result.Message);
    return Results.Json(result);
});

// "Start at Login" (settings page; the same entry setup.sh / setup.ps1 write)
object LoginState() => new { supported = LoginItem.Supported, enabled = LoginItem.Enabled, target = LoginItem.Target(),
    running = LoginItem.RunningPath, installed = LoginItem.RunningInstalled };
app.MapGet("/api/login-item", () => Results.Json(LoginState()));
app.MapPost("/api/login-item", (bool on) =>
{
    var error = LoginItem.Set(on);
    if (error is null) log.LogInformation("start at login: {State}", on ? "on" : "off");
    return Results.Json(new { ok = error is null, error, state = LoginState() });
});

// the phone trades the one-time code for the phone key (PhoneBox app contract: fingerprint and token are required)
app.MapPost("/api/pair/claim", async (HttpRequest req) =>
{
    PairClaim? claim = null;
    try { claim = await req.ReadFromJsonAsync<PairClaim>(); }
    catch (Exception e) when (e is JsonException or BadHttpRequestException or IOException or InvalidOperationException) { }
    // a QR code's one-time code, or a PIN's proof (HMAC of the PIN over the fingerprint the phone pinned)
    var ok = claim?.Code is { Length: > 0 and <= 64 } code ? codes.Claim(code, Now())
        : claim?.Proof is { Length: 64 } proof && codes.ClaimPin(proof, fingerprint, Now());
    if (!ok)
    {
        log.LogInformation("pairing: a code or PIN was refused");
        return Results.StatusCode(403);
    }
    log.LogInformation("pairing: a phone paired ({Model})", req.Headers["X-PhoneBox-Model"].ToString());
    return Results.Json(new { enabled = true, pc = Environment.MachineName, fingerprint, token = cfg.Token, port = cfg.LanPort, hosts = Lan.Addresses() });
});

// ---------------------------------------------------------------- the panel's data
object State() => new { name = Environment.MachineName, pc = stats.Current, media = media.Current, at = Now() };
app.MapGet("/api/state", () => Results.Json(State()));

// Android keeps this open while the panel is in front; it drops a stream that is silent for 8 s, so a state goes every second
app.MapGet("/api/stream", async (HttpContext ctx, CancellationToken ct) =>
{
    ctx.Response.Headers.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-store";
    var id = 0;
    try
    {
        while (!ct.IsCancellationRequested)
        {
            await ctx.Response.WriteAsync($"id: {++id}\nevent: state\ndata: {JsonSerializer.Serialize(State(), JsonSerializerOptions.Web)}\n\n", ct);
            await ctx.Response.Body.FlushAsync(ct);
            await Task.Delay(1000, ct);
        }
    }
    catch (OperationCanceledException) { }
    catch (IOException) { }
});

// cover art: a plain GET (the phone apps let image requests through only on /api/art)
app.MapGet("/api/art", (string? k) => k is not null && media.Art(k) is { } art
    ? Results.File(art.Data, art.Type, lastModified: null, entityTag: null, enableRangeProcessing: false) : Results.NotFound());

// Android sends no request body on a panel POST: every argument is in the query string
app.MapPost("/api/media/{action}", async (string action) =>
    Media.Actions.Contains(action) && await media.Command(action) ? Results.Json(new { ok = true }) : Results.Json(new { ok = false, error = "Nothing is playing" }));

// ---------------------------------------------------------------- windows by monitor, browser tabs
app.MapGet("/api/windows", () => Results.Json(windows?.List() ?? new DeskWindows(false, NoWindows, [], [])));
app.MapPost("/api/windows/move", async (string id, string display) =>
{
    var error = windows is null ? NoWindows : await Task.Run(() => windows.Move(id, display));
    if (error is not null) log.LogInformation("windows: moving {Id} to {Display}: {Error}", id, display, error);
    return Results.Json(new { ok = error is null, error });
});
app.MapGet("/api/browser-tabs", async () => Results.Json(windows is null ? new BrowserTabs(false, NoWindows, []) : await Task.Run(windows.AllTabs)));
app.MapPost("/api/browser-tabs/activate", async (string browser, string window, string tab) =>
{
    var error = windows is null ? NoWindows : await Task.Run(() => windows.ActivateTab(browser, window, tab));
    return Results.Json(new { ok = error is null, error });
});

Console.WriteLine($"DeskDeck agent: settings at http://127.0.0.1:{cfg.LocalPort}  ·  phones on port {cfg.LanPort}  ·  check code {PairingCodes.Check(fingerprint)}");
app.Run();
