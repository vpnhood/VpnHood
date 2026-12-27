using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.HttpClients;
using VpnHood.AppLogic.Api.WebHost;
using VpnHood.AppLogic.Api.WebHost.Listeners;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Settings;
using VpnHood.AppLogic.App.Utils;
using VpnHood.AppLogic.App.WebHosting;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Net.Toolkit.Assets;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Test.Providers;
// ReSharper disable ShortLivedHttpClient

namespace VpnHood.AppLogic.Test.Tests;

// The two web hosts of one app, as a head gets them: the local one the app's own web view loads, and
// the remote one a phone pairs with. What each binds, what it asks of a caller, and who ends it.
[TestClass]
[DoNotParallelize] // remote access follows the process-wide AppUiContext
public class WebServerTest : TestAppBase
{
    private const string PageTitle = "web-root-test";

    // a JPEG's start and end markers: the promotion image the test plants and reads back
    private static readonly byte[] PromotionImageBytes = [0xFF, 0xD8, 0xFF, 0xD9];

    // The promotion image as the app keeps it after a download - the remote settings that name it, and
    // the file (AppSettingsService) - written before the app starts. Its settings address answers
    // nothing, so no download replaces them.
    private static void PlantPromotionImage(AppOptions appOptions)
    {
        var storagePath = appOptions.StorageFolderPath;
        var imageUrl = new Uri("https://example.com/promotion.jpg");
        Directory.CreateDirectory(Path.Combine(storagePath, "promotions"));
        var imageFileName = AppSettingsService.BuildPromoteImageFileName(imageUrl);
        File.WriteAllBytes(Path.Combine(storagePath, "promotions", imageFileName), PromotionImageBytes);
        File.WriteAllText(Path.Combine(storagePath, "remote_settings.json"),
            JsonSerializer.Serialize(new RemoteSettings { PromotionImageUrl = imageUrl }));
        appOptions.RemoteSettingsUrl = new Uri("http://127.0.0.1:9/remote_settings.json");
    }

    private AppOptions CreateWebHostOptions(bool isDebugMode)
    {
        var appOptions = TestAppHelper.CreateAppOptions(isDebugMode);
        appOptions.WebHostFactory = new VpnHoodAppWebHostFactory();
        appOptions.WebRootZipAsset = TestAppHelper.CreateWebRootZip(PageTitle);
        return appOptions;
    }

    // The hosts on the LAN the test gives, which it moves, fails or holds; their watchdog ticks at the test's word
    // alone, as the timer's tick took a read a test held for its own.
    private AppOptions CreateWebHostOptions(bool isDebugMode, TestLanAddressSource lan)
    {
        var appOptions = CreateWebHostOptions(isDebugMode);
        appOptions.WebHostFactory = new TestWebHostFactory(lan, Timeout.InfiniteTimeSpan);
        return appOptions;
    }

    private static IAppWebHost RequireHost(IAppWebHost? host, string name)
    {
        return host ?? throw new InvalidOperationException($"The app has no {name} web host: was no factory set?");
    }

    // A call to the local API as the window makes it: with the token the local address carries.
    private static HttpRequestMessage LocalCall(HttpMethod method, Uri localUrl, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(localUrl, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
            LocalApiToken.Read(localUrl) ?? throw new InvalidOperationException("The local address carries no token."));
        return request;
    }

    [TestMethod]
    public async Task Remote_access_lives_between_start_and_stop()
    {
        // a release build: remote access exists only while a screen holds it
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var local = RequireHost(app.LocalWebHost, "local");
        var remote = RequireHost(app.RemoteWebHost, "remote");
        var localUrl = await local.EnsureStarted(TestCt);
        // no redirects and no cookie jar: the pairing handshake is asserted step by step
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        Assert.IsTrue(local.IsActive);
        Assert.IsFalse(remote.IsActive);
        Assert.AreEqual(0, remote.Urls.Count, "nothing to dial before a start");

        // start: one listener per LAN address, every address carrying the pairing token; the same
        // answer reaches a UI through the API's remote-access state
        var pairUrl = await remote.EnsureStarted(TestCt);
        var urls = remote.Urls;
        Assert.IsTrue(remote.IsActive);
        Assert.IsFalse(remote.IsAlwaysOn);
        Assert.AreEqual(pairUrl, urls[0]);
        Assert.AreNotEqual(0, urls.Count, "the machine running the test has no LAN address");
        foreach (var url in urls) {
            Assert.IsFalse(IPAddress.IsLoopback(IPAddress.Parse(url.Host)), url.ToString());
            StringAssert.StartsWith(url.Query, "?pair=");
        }

        var remoteAccess = await app.Api.App.GetRemoteAccess(TestCt);
        Assert.IsTrue(remoteAccess.IsActive);
        Assert.IsFalse(remoteAccess.IsAlwaysOn);
        CollectionAssert.AreEqual(urls.ToArray(), remoteAccess.Urls.ToArray());

        var token = pairUrl.Query["?pair=".Length..];
        var root = new Uri($"http://{pairUrl.Host}:{pairUrl.Port}/");

        // without the pairing there is only the hint page, for the page and for the API alike
        using var unpaired = await http.GetAsync(root, TestCt);
        Assert.AreEqual(HttpStatusCode.Unauthorized, unpaired.StatusCode);
        StringAssert.Contains(await unpaired.Content.ReadAsStringAsync(TestCt), "Scan the code");
        using var unpairedApi = await http.GetAsync(new Uri(root, "api/app/state"), TestCt);
        Assert.AreEqual(HttpStatusCode.Unauthorized, unpairedApi.StatusCode);
        using var wrongToken = await http.GetAsync(new Uri(root, "?pair=nope"), TestCt);
        Assert.AreEqual(HttpStatusCode.Unauthorized, wrongToken.StatusCode);
        Assert.AreEqual(0, remote.ConnectedDevices.Count, "a knock is not presence");

        // a native client sends the same token as a bearer header and sees no redirect
        using var bearer = new HttpRequestMessage(HttpMethod.Get, new Uri(root, "api/app/state"));
        bearer.Headers.Add("Authorization", $"Bearer {token}");
        using var bearerResponse = await http.SendAsync(bearer, TestCt);
        Assert.AreEqual(HttpStatusCode.OK, bearerResponse.StatusCode);
        using var wrongBearer = new HttpRequestMessage(HttpMethod.Get, new Uri(root, "api/app/state"));
        wrongBearer.Headers.Add("Authorization", "Bearer nope");
        using var wrongBearerResponse = await http.SendAsync(wrongBearer, TestCt);
        Assert.AreEqual(HttpStatusCode.Unauthorized, wrongBearerResponse.StatusCode);

        // the QR's address: the token becomes an HttpOnly cookie and leaves the address bar. Lax,
        // not Strict: the phone arrives from a scanner app, and Strict can be withheld on the
        // redirect that follows that cross-app navigation
        using var paired = await http.GetAsync(pairUrl, TestCt);
        Assert.AreEqual(HttpStatusCode.Found, paired.StatusCode);
        Assert.AreEqual("/", paired.Headers.Location?.ToString());
        var setCookie = paired.Headers.GetValues("Set-Cookie").Single();
        StringAssert.StartsWith(setCookie, $"vh-pair={token};");
        StringAssert.Contains(setCookie, "HttpOnly");
        StringAssert.Contains(setCookie, "SameSite=Lax");
        http.DefaultRequestHeaders.Add("Cookie", $"vh-pair={token}");

        // paired: the page and the API answer
        StringAssert.Contains(await http.GetStringAsync(root, TestCt), PageTitle);
        using var stateResponse = await http.GetAsync(new Uri(root, "api/app/state"), TestCt);
        Assert.AreEqual(HttpStatusCode.OK, stateResponse.StatusCode);
        Assert.IsFalse(stateResponse.Headers.Contains("Access-Control-Allow-Origin"), "no Origin, no CORS");

        // a request under a stranger's name in Host is refused even when paired (DNS rebinding)
        using var rebound = new HttpRequestMessage(HttpMethod.Get, new Uri(root, "api/app/state"));
        rebound.Headers.Host = "stranger.example";
        using var reboundResponse = await http.SendAsync(rebound, TestCt);
        Assert.AreEqual(HttpStatusCode.Forbidden, reboundResponse.StatusCode);

        // an origin off the localhost list is refused outright on a release build: CORS would hide
        // the reply from it, but the request itself must not be acted on
        using var strangerRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(root, "api/app/state"));
        strangerRequest.Headers.Add("Origin", "http://stranger.example");
        using var strangerResponse = await http.SendAsync(strangerRequest, TestCt);
        Assert.AreEqual(HttpStatusCode.Forbidden, strangerResponse.StatusCode);
        Assert.IsFalse(strangerResponse.Headers.Contains("Access-Control-Allow-Origin"), "unknown origin, no CORS");

        // the phone's own page: its origin is this listener's own address
        using var phoneSelf = new HttpRequestMessage(HttpMethod.Get, new Uri(root, "api/app/state"));
        phoneSelf.Headers.Add("Origin", $"http://{root.Authority}");
        using var phoneSelfResponse = await http.SendAsync(phoneSelf, TestCt);
        Assert.AreEqual(HttpStatusCode.OK, phoneSelfResponse.StatusCode);

        // an allowed origin is echoed back as itself, never as a list or "*"
        using var corsRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(root, "api/app/state"));
        corsRequest.Headers.Add("Origin", "http://localhost:8080");
        using var corsResponse = await http.SendAsync(corsRequest, TestCt);
        Assert.AreEqual("http://localhost:8080", corsResponse.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.AreEqual("Origin", corsResponse.Headers.Vary.Single());

        // the phone knows it is remote, the web view knows it is not
        StringAssert.Contains(await http.GetStringAsync(new Uri(root, "api/app/info"), TestCt), "\"isRemote\":true");
        using var localInfo = await http.SendAsync(LocalCall(HttpMethod.Get, localUrl, "api/app/info"), TestCt);
        StringAssert.Contains(await localInfo.Content.ReadAsStringAsync(TestCt), "\"isRemote\":false");

        // the web view's own listener is gated too, the token notwithstanding. CORS hides a reply from
        // another site but does not stop the request arriving, and these routes take their parameters
        // in the query string, so an unknown Origin is refused rather than obeyed.
        using var localCsrf = LocalCall(HttpMethod.Post, localUrl, "api/app/disconnect");
        localCsrf.Headers.Add("Origin", "http://evil.example");
        using var localCsrfResponse = await http.SendAsync(localCsrf, TestCt);
        Assert.AreEqual(HttpStatusCode.Forbidden, localCsrfResponse.StatusCode);

        // and a stranger's name in Host cannot walk a rebound browser in
        using var localRebound = LocalCall(HttpMethod.Get, localUrl, "api/app/state");
        localRebound.Headers.Host = "evil.example";
        using var localReboundResponse = await http.SendAsync(localRebound, TestCt);
        Assert.AreEqual(HttpStatusCode.Forbidden, localReboundResponse.StatusCode);

        // what still passes: the app's own page, and the loopback listener dialled by name, which
        // is what a UI's dev server does
        using var localSelf = LocalCall(HttpMethod.Get, localUrl, "api/app/state");
        localSelf.Headers.Add("Origin", $"http://{localUrl.Authority}");
        using var localSelfResponse = await http.SendAsync(localSelf, TestCt);
        Assert.AreEqual(HttpStatusCode.OK, localSelfResponse.StatusCode);

        using var byName = LocalCall(HttpMethod.Get, localUrl, "api/app/state");
        byName.Headers.Host = $"localhost:{localUrl.Port}";
        using var byNameResponse = await http.SendAsync(byName, TestCt);
        Assert.AreEqual(HttpStatusCode.OK, byNameResponse.StatusCode);

        // pairing is the device's own business: a phone that reached the app through it can neither
        // read, end nor start it
        using var remoteRead = await http.GetAsync(new Uri(root, "api/app/remote-access"), TestCt);
        Assert.AreEqual(HttpStatusCode.Forbidden, remoteRead.StatusCode);
        using var remoteStart = await http.PostAsync(new Uri(root, "api/app/remote-access/start"), null, TestCt);
        Assert.AreEqual(HttpStatusCode.Forbidden, remoteStart.StatusCode);
        using var remoteStop = await http.PostAsync(new Uri(root, "api/app/remote-access/stop"), null, TestCt);
        Assert.AreEqual(HttpStatusCode.Forbidden, remoteStop.StatusCode);
        Assert.IsTrue(remote.IsActive);

        // presence: the paired requests above came in from the LAN address, so that device shows as connected
        CollectionAssert.Contains(remote.ConnectedDevices.ToArray(), IPAddress.Parse(root.Host));
        CollectionAssert.Contains((await app.Api.App.GetRemoteAccess(TestCt)).ConnectedDevices,
            IPAddress.Parse(root.Host));

        // a repeat start keeps the listeners, the port and the token where they are
        Assert.AreEqual(pairUrl, await remote.EnsureStarted(TestCt));
        Assert.AreEqual(pairUrl, (await app.Api.App.StartRemoteAccess(TestCt)).Urls[0]);

        // stop: the remote listeners are gone, the web view's own is not, and a poll starts nothing
        await remote.Stop(TestCt);
        Assert.IsFalse(remote.IsActive);
        Assert.AreEqual(0, remote.Urls.Count);
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => http.GetStringAsync(root, TestCt));
        StringAssert.Contains(await http.GetStringAsync(localUrl, TestCt), PageTitle);
        Assert.IsFalse((await app.Api.App.GetRemoteAccess(TestCt)).IsActive);
        Assert.IsFalse(remote.IsActive);

        // recovery heals only a listener that is held: the resume probe brings nothing back after a stop
        AppUiContext.NotifyResumed();
        await Task.Delay(500, TestCt);
        Assert.IsFalse(remote.IsActive);
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => http.GetStringAsync(root, TestCt));

        // a new start in the same run is the same pairing, address and token alike: the phone's
        // cookie from before the stop still opens it, so an accidental close costs no rescan
        Assert.AreEqual(pairUrl, await remote.EnsureStarted(TestCt));
        Assert.IsTrue(remote.IsActive);
        using var keptCookie = await http.GetAsync(new Uri(root, "api/app/state"), TestCt);
        Assert.AreEqual(HttpStatusCode.OK, keptCookie.StatusCode);

        // the UI context going away is a stop too
        AppUiContext.Context = null;
        Assert.IsFalse(remote.IsActive);
        Assert.IsTrue(local.IsActive, "the local host outlives every UI context: the next one loads from it");
    }

    [TestMethod]
    public async Task Remote_access_keeps_the_screen_on_until_it_stops()
    {
        // someone at their phone leaves the remote down, and a screen that sleeps cuts them off
        var deviceUiProvider = new TestDeviceUiProvider();
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        appOptions.DeviceUiProvider = deviceUiProvider;
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        Assert.IsFalse(deviceUiProvider.IsScreenKeptOn);

        await app.Api.App.StartRemoteAccess(TestCt);
        Assert.IsTrue(deviceUiProvider.IsScreenKeptOn);

        await app.Api.App.StopRemoteAccess(TestCt);
        Assert.IsFalse(deviceUiProvider.IsScreenKeptOn);
    }

    [TestMethod]
    public async Task Remote_access_asks_for_the_local_network_and_tells_the_page()
    {
        // Android 17 lets no phone reach an app that targets it until the person allows Nearby devices
        var deviceUiProvider = new TestDeviceUiProvider { IsLocalNetworkBlocked = true, LocalNetworkAnswer = false };
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        appOptions.DeviceUiProvider = deviceUiProvider;
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        // refused: the listener starts all the same, and the page says what is missing; the screen asks as it opens,
        // so it never leaves the app for the system's settings, which only the page's Allow opens
        var state = await app.Api.App.StartRemoteAccess(TestCt);
        Assert.AreEqual(1, deviceUiProvider.LocalNetworkRequestCount);
        Assert.IsFalse(deviceUiProvider.LastLocalNetworkOpenSettings);
        Assert.IsTrue(state.IsActive);
        Assert.IsFalse(state.IsLocalNetworkAllowed);

        // allowed later in the system's settings: the page's poll sees it, and asks nothing itself
        deviceUiProvider.IsLocalNetworkBlocked = false;
        Assert.IsTrue((await app.Api.App.GetRemoteAccess(TestCt)).IsLocalNetworkAllowed);
        Assert.IsTrue(app.State.IsLocalNetworkAllowed);
        Assert.AreEqual(1, deviceUiProvider.LocalNetworkRequestCount);

        // allowed already: the next start asks nothing
        await app.Api.App.StopRemoteAccess(TestCt);
        Assert.IsTrue((await app.Api.App.StartRemoteAccess(TestCt)).IsLocalNetworkAllowed);
        Assert.AreEqual(1, deviceUiProvider.LocalNetworkRequestCount);
    }

    [TestMethod]
    public async Task An_always_on_listener_keeps_no_screen_on()
    {
        // a developer's listener answers to no screen: nothing would ever let the screen go
        var deviceUiProvider = new TestDeviceUiProvider();
        var appOptions = CreateWebHostOptions(isDebugMode: true);
        appOptions.DeviceUiProvider = deviceUiProvider;
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        await app.Api.App.StartRemoteAccess(TestCt);
        Assert.IsFalse(deviceUiProvider.IsScreenKeptOn);
    }

    [TestMethod]
    public async Task Page_names_the_app_that_serves_it()
    {
        // the page is every app's: the host writes the app's name and logo into it as it serves it
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        appOptions.WebRootZipAsset = TestAppHelper.CreateWebRootZip("{appName}|{logoUrl}");
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var localUrl = await RequireHost(app.LocalWebHost, "local").EnsureStarted(TestCt);
        using var http = new HttpClient();

        StringAssert.Contains(await http.GetStringAsync(localUrl, TestCt),
            $"<title>{app.Descriptor.AppName}|/assets/{app.Descriptor.LogoAssetPath}</title>");
    }

    [TestMethod]
    public async Task Page_loads_in_the_themes_colours()
    {
        // the loading screen shows before any of the page runs, so the host writes the theme's colours
        // into it, out of the UI's own files
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        appOptions.WebRootZipAsset = TestAppHelper.CreateWebRootZip("{backgroundColor}|{barColor}");
        appOptions.UiZipAssets = [TestAppHelper.CreateZip("ui", ($"themes/{appOptions.UiTheme}/manifest.json",
            """{ "colors": { "windowBackground": "#1940b0", "progressBar": "#23c99d" } }"""u8.ToArray()))];
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var localUrl = await RequireHost(app.LocalWebHost, "local").EnsureStarted(TestCt);
        using var http = new HttpClient();

        StringAssert.Contains(await http.GetStringAsync(localUrl, TestCt), "<title>#1940b0ff|#23c99dff</title>");
    }

    [TestMethod]
    public async Task Page_files_go_compressed_where_gzip_is_taken()
    {
        // the page as published holds its files as name.gz: sent as they lie to a browser that takes
        // gzip, and unpacked for one that does not
        var script = "console.log('page');"u8.ToArray();
        var gzip = Gzip(script);
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        appOptions.WebRootZipAsset = TestAppHelper.CreateZip("web-root",
            ("index.html", Encoding.UTF8.GetBytes($"<html><title>{PageTitle}</title></html>")),
            ("main.js.gz", gzip));
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var localUrl = await RequireHost(app.LocalWebHost, "local").EnsureStarted(TestCt);
        using var http = new HttpClient(); // asks for no encoding and unpacks nothing itself

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(localUrl, "/main.js"));
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        using var compressed = await http.SendAsync(request, TestCt);
        CollectionAssert.AreEqual(new[] { "gzip" }, compressed.Content.Headers.ContentEncoding.ToArray());
        Assert.AreEqual("application/javascript", compressed.Content.Headers.ContentType?.MediaType);
        CollectionAssert.AreEqual(gzip, await compressed.Content.ReadAsByteArrayAsync(TestCt));

        using var plain = await http.GetAsync(new Uri(localUrl, "/main.js"), TestCt);
        Assert.IsEmpty(plain.Content.Headers.ContentEncoding);
        CollectionAssert.AreEqual(script, await plain.Content.ReadAsByteArrayAsync(TestCt));
    }

    // "gzip;q=0" refuses gzip, which the encoding's name alone took for a yes
    [TestMethod]
    public async Task A_browser_that_refuses_gzip_gets_the_file_unpacked()
    {
        var script = "console.log('page');"u8.ToArray();
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        appOptions.WebRootZipAsset = TestAppHelper.CreateZip("web-root",
            ("index.html", Encoding.UTF8.GetBytes($"<html><title>{PageTitle}</title></html>")),
            ("main.js.gz", Gzip(script)));
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var localUrl = await RequireHost(app.LocalWebHost, "local").EnsureStarted(TestCt);
        using var http = new HttpClient(); // asks for no encoding and unpacks nothing itself

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(localUrl, "/main.js"));
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip", 0));
        using var response = await http.SendAsync(request, TestCt);

        Assert.IsEmpty(response.Content.Headers.ContentEncoding);
        CollectionAssert.AreEqual(script, await response.Content.ReadAsByteArrayAsync(TestCt));
    }

    // "*;q=1, identity;q=0" takes any encoding but the plain file, gzip among them: the file went unpacked, as gzip was
    // not named. "*" speaks only for what is not named, "gzip;q=0, *;q=1" still refuses gzip, the plain file the
    // browser takes more gladly than the rest goes unpacked, and a plain file nothing names ranks after a named gzip
    [TestMethod]
    [DataRow("*;q=1, identity;q=0", true)]
    [DataRow("gzip;q=0, *;q=1", false)]
    [DataRow("identity;q=1, *;q=0.1", false)]
    [DataRow("gzip;q=0.8", true)]
    public async Task A_browsers_wildcard_speaks_for_gzip_where_gzip_is_not_named(string acceptEncoding, bool isPacked)
    {
        var script = "console.log('page');"u8.ToArray();
        var gzip = Gzip(script);
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        appOptions.WebRootZipAsset = TestAppHelper.CreateZip("web-root",
            ("index.html", Encoding.UTF8.GetBytes($"<html><title>{PageTitle}</title></html>")),
            ("main.js.gz", gzip));
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var localUrl = await RequireHost(app.LocalWebHost, "local").EnsureStarted(TestCt);
        using var http = new HttpClient(); // asks for no encoding and unpacks nothing itself

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(localUrl, "/main.js"));
        request.Headers.TryAddWithoutValidation("Accept-Encoding", acceptEncoding);
        using var response = await http.SendAsync(request, TestCt);

        CollectionAssert.AreEqual(isPacked ? new[] { "gzip" } : [], response.Content.Headers.ContentEncoding.ToArray());
        CollectionAssert.AreEqual(isPacked ? gzip : script, await response.Content.ReadAsByteArrayAsync(TestCt));
    }

    // the file as it lies was sent for index.html by its name: the template, the app's name and logo unfilled
    [TestMethod]
    public async Task Index_html_by_its_name_is_the_page_the_root_gets()
    {
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        appOptions.WebRootZipAsset = TestAppHelper.CreateWebRootZip("{appName}|{logoUrl}");
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var localUrl = await RequireHost(app.LocalWebHost, "local").EnsureStarted(TestCt);
        using var http = new HttpClient();

        Assert.AreEqual(await http.GetStringAsync(localUrl, TestCt),
            await http.GetStringAsync(new Uri(localUrl, "/index.html"), TestCt));
    }

    // A paired device could write the debug command that turns on the developer's open door, always on and asking no
    // token, and it was saved for good: the debug commands are the device's own.
    [TestMethod]
    public async Task A_paired_device_cannot_set_the_debug_commands()
    {
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var pairUrl = await RequireHost(app.RemoteWebHost, "remote").EnsureStarted(TestCt);
        using var http = new HttpClient();
        http.BaseAddress = new Uri($"http://{pairUrl.Host}:{pairUrl.Port}/");
        http.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", pairUrl.Query["?pair=".Length..]);
        var api = VpnHoodApiHttpFactory.Create(http);

        // a round trip of the settings saves
        var settings = (await api.App.GetInfo(TestCt)).UserSettings;
        settings.CultureCode = "fa";
        await api.App.SetUserSettings(settings, TestCt);
        Assert.AreEqual("fa", app.UserSettings.CultureCode);

        // a change of the debug commands is refused, the whole save with it
        settings.DebugData1 = DebugCommands.RemoteAccess;
        settings.CultureCode = "de";
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => api.App.SetUserSettings(settings, TestCt));
        Assert.IsNull(app.UserSettings.DebugData1);
        Assert.AreEqual("fa", app.UserSettings.CultureCode);
    }

    // a start with no LAN bound nothing and armed no watchdog, so remote access stayed down once the LAN was back,
    // until something asked for it again; always-on developer access asks only once, at the app's start
    [TestMethod]
    public async Task Remote_access_asked_for_with_no_lan_comes_up_with_the_lan()
    {
        var lan = new TestLanAddressSource();
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        appOptions.WebHostFactory = new TestWebHostFactory(lan, TimeSpan.FromSeconds(5)); // the watchdog's own timer
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => remote.EnsureStarted(TestCt));
        Assert.IsEmpty(remote.Urls);

        // the LAN is back: the watchdog, every 5 seconds, binds the start that failed
        lan.Addresses = [IPAddress.Loopback];
        await AssertEqualsWait(1, () => remote.Urls.Count, "remote access came up with the LAN", timeout: 15000);

        // and a stop is still the end of it
        await remote.Stop(TestCt);
        lan.Addresses = [IPAddress.Loopback];
        await Task.Delay(TimeSpan.FromSeconds(6), TestCt);
        Assert.IsEmpty(remote.Urls);
    }

    // A poll that had read the host as up bound it again after a stop that came meanwhile, as the pairing screen's own
    // close, and the listener stayed with nobody to stop it.
    [TestMethod]
    public async Task A_stop_during_a_poll_stays_a_stop()
    {
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await app.Api.App.StartRemoteAccess(TestCt);

        // the poll waits in its read of the addresses as the stop comes
        var addressRead = lan.HoldNextRead();
        var poll = app.Api.App.GetRemoteAccess(TestCt);
        await addressRead.Started.WaitAsync(TestCt);
        var stop = app.Api.App.StopRemoteAccess(TestCt);
        addressRead.Release([IPAddress.Loopback]);
        await poll;
        await stop;

        Assert.IsFalse(remote.IsActive);
        Assert.IsEmpty(remote.Urls);
    }

    // A bind that threw on an address the device had lost by then, as the free port's lookup does, left the listener it
    // had let go in place: the poll answered with an address nothing answered, and the host took itself for bound.
    [TestMethod]
    public async Task A_bind_that_throws_leaves_no_old_address()
    {
        // the case needs an address this machine cannot bind, so the free port's lookup throws
        var lostAddress = IPAddress.Parse("192.0.2.1");
        if (CanBind(lostAddress))
            Assert.Inconclusive($"This machine binds {lostAddress}, so its free port's lookup throws nothing.");

        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await app.Api.App.StartRemoteAccess(TestCt);
        Assert.AreEqual(1, remote.Urls.Count);

        // the LAN moved to an address the device does not have by the bind (TEST-NET-1)
        lan.Addresses = [lostAddress];
        var state = await app.Api.App.GetRemoteAccess(TestCt);
        Assert.IsEmpty(state.Urls);
        Assert.IsFalse(remote.IsActive);
    }

    // An address that moved under a listener that still listened was followed only where something asked for the host:
    // a developer's open door, which no pairing screen polls, stayed on an address the LAN had left
    [TestMethod]
    public async Task The_always_on_host_follows_an_address_that_moved_under_its_listener()
    {
        var addressB = IPAddress.Parse("127.0.0.2");
        var addressC = IPAddress.Parse("127.0.0.3");
        if (!CanBind(addressB) || !CanBind(addressC))
            Assert.Inconclusive("This machine cannot bind loopback addresses but 127.0.0.1.");

        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback, addressB] };
        var appOptions = CreateWebHostOptions(isDebugMode: true, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await remote.EnsureStarted(TestCt);
        await AssertEqualsWait("127.0.0.1,127.0.0.2", () => UrlHosts(remote), "The host did not take the LAN.");

        // the LAN moves off A and onto C; A's listener still listens, and nothing asks for the host but the watchdog
        lan.Addresses = [addressB, addressC];
        await remote.WatchdogTick(TestCt);
        Assert.AreEqual("127.0.0.2,127.0.0.3", UrlHosts(remote), "The host stayed on the addresses the LAN had left.");
    }

    // a watchdog's read of the LAN that a start's bind passed meanwhile is older than that bind
    [TestMethod]
    public async Task A_watchdog_read_older_than_a_starts_bind_is_left()
    {
        var addressB = IPAddress.Parse("127.0.0.2");
        if (!CanBind(addressB))
            Assert.Inconclusive($"This machine cannot bind {addressB}.");

        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: true, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await remote.EnsureStarted(TestCt);
        await AssertEqualsWait("127.0.0.1", () => UrlHosts(remote), "The host did not take the LAN.");

        // a debug app starts the host by itself too, whose read may come last, and would be the one held
        await AssertEqualsWait(2, () => lan.ReadCount, "The app did not start the host.");

        // a watchdog's tick, whose read is held while the LAN moves to B and a start binds it
        var staleRead = lan.HoldNextRead();
        var tick = remote.WatchdogTick(TestCt);
        await staleRead.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        lan.Addresses = [addressB];
        await remote.EnsureStarted(TestCt);

        // the held read comes back with the LAN as it was
        staleRead.Release([IPAddress.Loopback]);
        await tick.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.AreEqual("127.0.0.2", UrlHosts(remote), "The watchdog's older read bound the host back.");
    }

    private static string UrlHosts(VpnHoodAppWebHost host)
    {
        return string.Join(",", host.Urls.Select(x => x.Host).Order());
    }

    // A start whose first unpacking outlasted the watchdog's tick was bound by the watchdog meanwhile, and where the
    // start was canceled then, that listener stayed with nobody asking for it
    [TestMethod]
    public async Task A_canceled_start_whose_unpacking_was_slow_leaves_nothing_bound()
    {
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        var webRoot = new HeldAsset(appOptions.WebRootZipAsset ?? throw new InvalidOperationException("No web root."));
        appOptions.WebRootZipAsset = webRoot;
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");

        // the watchdog ticks while the unpacking waits; then the start is canceled
        using var startCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var start = remote.EnsureStarted(startCts.Token);
        await webRoot.Held.WaitAsync(TestCt);
        await remote.WatchdogTick(TestCt);
        await startCts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => start);

        Assert.IsEmpty(remote.Urls);
        Assert.IsFalse(remote.IsActive);
    }

    // Of two starts at once, the canceled one gave the ask back as it was before it, which took the other's: where that
    // one failed, the watchdog did not try it again
    [TestMethod]
    public async Task A_canceled_start_leaves_the_other_starts_ask()
    {
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        var webRoot = new HeldAsset(appOptions.WebRootZipAsset ?? throw new InvalidOperationException("No web root."));
        appOptions.WebRootZipAsset = webRoot;
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");

        // both wait for the unpacking; the first is canceled, then the unpacking fails the other
        using var firstCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var first = remote.EnsureStarted(firstCts.Token);
        await webRoot.Held.WaitAsync(TestCt);
        var second = remote.EnsureStarted(TestCt);
        await firstCts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => first);
        webRoot.Gate.SetException(new IOException("The page could not be unpacked."));
        await Assert.ThrowsExactlyAsync<IOException>(() => second);

        // the watchdog binds the failed start, its page read at the first request
        await remote.WatchdogTick(TestCt);
        Assert.HasCount(1, remote.Urls, "The failed start was not tried again.");
    }

    // a start whose read of the LAN failed did so before its ask was recorded and the watchdog armed, so nothing tried
    // it again
    [TestMethod]
    public async Task A_start_whose_lan_read_failed_is_tried_again()
    {
        var lan = new TestLanAddressSource { Failure = new NetworkInformationException() };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await Assert.ThrowsExactlyAsync<NetworkInformationException>(() => remote.EnsureStarted(TestCt));

        lan.Failure = null;
        lan.Addresses = [IPAddress.Loopback];
        await remote.WatchdogTick(TestCt);
        Assert.HasCount(1, remote.Urls, "The failed start was not tried again.");
    }

    // A Stop during a start's unpacking stands where the start's bind then fails: the start had asked for the host as it
    // came back, and the watchdog brought the stopped host up once the LAN let it
    [TestMethod]
    public async Task A_stop_during_a_start_whose_bind_fails_stays_a_stop()
    {
        // an address this machine cannot bind, so the start's bind fails (TEST-NET-1)
        var lostAddress = IPAddress.Parse("192.0.2.1");
        if (CanBind(lostAddress))
            Assert.Inconclusive($"This machine binds {lostAddress}, so the start's bind does not fail.");

        var lan = new TestLanAddressSource { Addresses = [lostAddress] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        var webRoot = new HeldAsset(appOptions.WebRootZipAsset ?? throw new InvalidOperationException("No web root."));
        appOptions.WebRootZipAsset = webRoot;
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");

        // the stop comes while the start unpacks; then the start's bind fails
        var start = remote.EnsureStarted(TestCt);
        await webRoot.Held.WaitAsync(TestCt);
        await remote.Stop(TestCt);
        webRoot.Gate.SetResult();
        await Assert.ThrowsAsync<Exception>(() => start);

        // the LAN comes to an address that binds, under a watchdog's tick
        lan.Addresses = [IPAddress.Loopback];
        await remote.WatchdogTick(TestCt);
        Assert.IsEmpty(remote.Urls);
        Assert.IsFalse(remote.IsActive);
    }

    // its other side: a start whose bind comes after a Stop during its unpacking is a start after the Stop, and serves
    [TestMethod]
    public async Task A_stop_during_a_start_whose_bind_works_leaves_the_start_serving()
    {
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        var webRoot = new HeldAsset(appOptions.WebRootZipAsset ?? throw new InvalidOperationException("No web root."));
        appOptions.WebRootZipAsset = webRoot;
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");

        var start = remote.EnsureStarted(TestCt);
        await webRoot.Held.WaitAsync(TestCt);
        await remote.Stop(TestCt);
        webRoot.Gate.SetResult();
        var pairUrl = await start;

        Assert.IsTrue(remote.IsActive);
        CollectionAssert.AreEqual(new[] { pairUrl }, remote.Urls.ToArray());
        using var http = new HttpClient();
        StringAssert.Contains(await http.GetStringAsync(pairUrl, TestCt), PageTitle,
            "The start's listener does not serve.");

        await remote.WatchdogTick(TestCt);
        Assert.IsTrue(remote.IsActive);
    }

    // A retry's read from before a Stop bound that LAN for a start after the Stop that had failed too: a Stop ends the
    // retries of the starts before it, and only a read after the failed start binds it
    [TestMethod]
    public async Task A_retry_read_from_before_a_stop_binds_nothing_for_the_next_start()
    {
        var addressB = IPAddress.Parse("127.0.0.2");
        if (!CanBind(addressB))
            Assert.Inconclusive($"This machine cannot bind {addressB}.");

        var lan = new TestLanAddressSource();
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        var restartCount = 0;
        remote.Restarted += (_, _) => Interlocked.Increment(ref restartCount);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => remote.EnsureStarted(TestCt));

        // the watchdog's retry reads the LAN while a stop comes, and a start that fails as well
        var oldRead = lan.HoldNextRead();
        var tick = remote.WatchdogTick(TestCt);
        await oldRead.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await remote.Stop(TestCt);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => remote.EnsureStarted(TestCt));

        // the old read comes back with the LAN as it was before the stop
        oldRead.Release([IPAddress.Loopback]);
        await tick.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.IsEmpty(remote.Urls, "A read from before the stop bound the start after it.");
        Assert.AreEqual(0, restartCount);

        // a retry's own read binds the LAN as it is now
        lan.Addresses = [addressB];
        await remote.WatchdogTick(TestCt);
        Assert.AreEqual("127.0.0.2", UrlHosts(remote));
        Assert.AreEqual(1, restartCount);
    }

    // A start that confirms the address its host is bound on is newer than a watchdog's read from before it, as a bind
    // is: that read, of a LAN since left, moves nothing, and no listener is said to come back
    [TestMethod]
    public async Task A_watchdog_read_older_than_a_starts_confirmation_is_left()
    {
        var addressB = IPAddress.Parse("127.0.0.2");
        if (!CanBind(addressB))
            Assert.Inconclusive($"This machine cannot bind {addressB}.");

        // the app's own start binds the always-on host
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: true, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await AssertEqualsWait("127.0.0.1", () => UrlHosts(remote), "The host did not take the LAN.");
        var urls = remote.Urls;
        var restartCount = 0;
        remote.Restarted += (_, _) => Interlocked.Increment(ref restartCount);

        // a watchdog's tick, whose read is held while a start confirms the address the host is bound on
        var staleRead = lan.HoldNextRead();
        var tick = remote.WatchdogTick(TestCt);
        await staleRead.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        Assert.AreEqual(urls[0], await remote.EnsureStarted(TestCt));

        // the held read comes back with B
        staleRead.Release([addressB]);
        await tick.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        CollectionAssert.AreEqual(urls.ToArray(), remote.Urls.ToArray(), "The watchdog's older read moved the host.");
        using var http = new HttpClient();
        StringAssert.Contains(await http.GetStringAsync(urls[0], TestCt), PageTitle);
        Assert.AreEqual(0, restartCount);
    }

    // a LAN read that keeps failing under the watchdog says so once, and again only after a tick that worked
    [TestMethod]
    public async Task A_lan_read_that_keeps_failing_is_said_once_until_a_tick_works()
    {
        var message = TestLogCapture.Instance.CreateMessage();
        var lan = new TestLanAddressSource();
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => remote.EnsureStarted(TestCt));

        // the retries read a LAN that fails twice, one with no address yet, then one that fails again
        lan.Failure = new IOException(message);
        await remote.WatchdogTick(TestCt);
        await remote.WatchdogTick(TestCt);
        lan.Failure = null;
        await remote.WatchdogTick(TestCt);
        lan.Failure = new IOException(message);
        await remote.WatchdogTick(TestCt);

        CollectionAssert.AreEqual(new[] { LogLevel.Error, LogLevel.Debug, LogLevel.Error },
            TestLogCapture.Instance.GetLevels(message).ToArray());
    }

    // A tick canceled while it read a LAN with no address yet ended as a tick that worked, and the watchdog said its
    // next failure as a new one, at Error
    [TestMethod]
    public async Task A_canceled_tick_is_no_tick_that_worked()
    {
        var message = TestLogCapture.Instance.CreateMessage();
        var lan = new TestLanAddressSource();
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => remote.EnsureStarted(TestCt));
        lan.Failure = new IOException(message);
        await remote.WatchdogTick(TestCt);

        // a tick canceled while its read waits, which then comes back with no address
        lan.Failure = null;
        var read = lan.HoldNextRead();
        using var tickCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var tick = remote.WatchdogTick(tickCts.Token);
        await read.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await tickCts.CancelAsync();
        read.Release([]);
        await Assert.ThrowsAsync<OperationCanceledException>(() => tick);

        lan.Failure = new IOException(message);
        await remote.WatchdogTick(TestCt);
        CollectionAssert.AreEqual(new[] { LogLevel.Error, LogLevel.Debug },
            TestLogCapture.Instance.GetLevels(message).ToArray());
    }

    // A retry that cannot bind says so once, a resume's as the watchdog's, and again only after the host bound or
    // stopped: the watchdog retries every few seconds
    [TestMethod]
    public async Task A_retry_that_cannot_bind_says_so_once_until_the_host_binds_or_stops()
    {
        // an address this machine cannot bind (TEST-NET-1)
        var lostAddress = IPAddress.Parse("192.0.2.1");
        if (CanBind(lostAddress))
            Assert.Inconclusive($"This machine binds {lostAddress}, so a retry there does not fail.");

        var warningCount = RetryWarningCount();
        var lan = new TestLanAddressSource();
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => remote.EnsureStarted(TestCt));

        // the resume's retry says so, the watchdog's next does not
        lan.Addresses = [lostAddress];
        AppUiContext.NotifyResumed();
        await AssertEqualsWait(warningCount + 1, RetryWarningCount, "The resume's failed retry was not said.");
        await remote.WatchdogTick(TestCt);
        Assert.AreEqual(warningCount + 1, RetryWarningCount());

        // a bind ends it: the next retries that fail say so once again
        lan.Addresses = [IPAddress.Loopback];
        await remote.WatchdogTick(TestCt);
        Assert.HasCount(1, remote.Urls);
        lan.Addresses = [lostAddress];
        await Assert.ThrowsAsync<Exception>(() => remote.EnsureStarted(TestCt));
        await remote.WatchdogTick(TestCt);
        await remote.WatchdogTick(TestCt);
        Assert.AreEqual(warningCount + 2, RetryWarningCount());

        // so does a stop
        await remote.Stop(TestCt);
        lan.Addresses = [];
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => remote.EnsureStarted(TestCt));
        lan.Addresses = [lostAddress];
        await remote.WatchdogTick(TestCt);
        Assert.AreEqual(warningCount + 3, RetryWarningCount());
    }

    // A host disposed while its watchdog's tick reads the LAN, another tick waiting, binds nothing from that read, and
    // both ticks end
    [TestMethod]
    public async Task A_host_disposed_during_a_ticks_read_binds_nothing_from_it()
    {
        var lan = new TestLanAddressSource();
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        var restartCount = 0;
        remote.Restarted += (_, _) => Interlocked.Increment(ref restartCount);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => remote.EnsureStarted(TestCt));

        var read = lan.HoldNextRead();
        var tick = remote.WatchdogTick(TestCt);
        await read.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        var nextTick = remote.WatchdogTick(TestCt);
        remote.Dispose();
        read.Release([IPAddress.Loopback]);
        await tick.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await nextTick.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        Assert.IsFalse(remote.IsActive);
        Assert.IsEmpty(remote.Urls);
        Assert.IsEmpty(remote.BoundListeners);
        Assert.AreEqual(0, restartCount);
    }

    // Restarted comes outside the host's lock, once its addresses are published: a handler of a listener that came back
    // on a moved address reads that address, and waits for a stop from another thread, which takes the lock
    [TestMethod]
    public async Task A_restarted_handler_reads_the_new_address_and_can_wait_for_a_stop()
    {
        var addressB = IPAddress.Parse("127.0.0.2");
        if (!CanBind(addressB))
            Assert.Inconclusive($"This machine cannot bind {addressB}.");

        // the app's own start binds the always-on host, which follows the LAN at each tick
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: true, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await AssertEqualsWait("127.0.0.1", () => UrlHosts(remote), "The host did not take the LAN.");
        IReadOnlyList<Uri> handlerUrls = [];
        var isStopped = false;
        remote.Restarted += (_, _) => {
            handlerUrls = remote.Urls;
            isStopped = Task.Run(() => remote.Stop(TestCt), TestCt).Wait(TimeSpan.FromSeconds(10), TestCt);
        };

        // the LAN moves from A to B
        lan.Addresses = [addressB];
        await remote.WatchdogTick(TestCt);

        Assert.AreEqual("127.0.0.2", handlerUrls.Single().Host, "The handler read the address before it moved.");
        Assert.IsTrue(isStopped, "A stop on another thread waited for the handler.");
    }

    // A port taken on one address leaves the other on the configured port, alone; taken on all, all move to one free
    // port, which the host keeps with its pairing across a stop, as a screen may still show it
    [TestMethod]
    public async Task A_remote_host_moves_its_port_only_where_no_address_can_take_it()
    {
        var addressB = IPAddress.Parse("127.0.0.2");
        if (!CanBind(addressB))
            Assert.Inconclusive($"This machine cannot bind {addressB}.");

        var port = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback).Port;
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback, addressB] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        appOptions.WebHostPort = port;
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");

        // taken on B: A alone, on the port
        using var takenOnB = TakePort(addressB, port);
        await remote.EnsureStarted(TestCt);
        CollectionAssert.AreEqual(new[] { $"127.0.0.1:{port}" }, UrlEndPoints(remote).ToArray());
        var listenerA = remote.BoundListeners.Single();

        // free on B again: a start only confirms the addresses asked for, and the watchdog binds B, A kept ahead of it,
        // both on the port
        takenOnB.Dispose();
        await remote.EnsureStarted(TestCt);
        Assert.HasCount(1, remote.Urls);
        await remote.WatchdogTick(TestCt);
        CollectionAssert.AreEqual(new[] { $"127.0.0.1:{port}", $"127.0.0.2:{port}" }, UrlEndPoints(remote).ToArray());
        Assert.AreSame(listenerA, remote.BoundListeners[0], "The listener on A was replaced.");

        // taken on both: a start after a stop puts both on one free port, A first
        await remote.Stop(TestCt);
        using var takenOnA = TakePort(IPAddress.Loopback, port);
        using var takenOnBAgain = TakePort(addressB, port);
        var pairUrl = await remote.EnsureStarted(TestCt);
        Assert.AreNotEqual(port, pairUrl.Port);
        CollectionAssert.AreEqual(new[] { $"127.0.0.1:{pairUrl.Port}", $"127.0.0.2:{pairUrl.Port}" },
            UrlEndPoints(remote).ToArray());

        // across a stop the host keeps that port and its pairing, its configured port free again
        await remote.Stop(TestCt);
        takenOnA.Dispose();
        takenOnBAgain.Dispose();
        Assert.AreEqual(pairUrl, await remote.EnsureStarted(TestCt));
    }

    // A pairing screen's poll confirms the addresses every second, and a watchdog's repair whose read one passed was
    // dropped: under a polling screen, a missing listener stayed down for good. A confirmation changes no listener.
    [TestMethod]
    public async Task A_repair_whose_read_a_confirming_poll_passed_still_binds()
    {
        var addressB = IPAddress.Parse("127.0.0.2");
        if (!CanBind(addressB))
            Assert.Inconclusive($"This machine cannot bind {addressB}.");

        var port = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback).Port;
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback, addressB] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        appOptions.WebHostPort = port;
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        var restartCount = 0;
        remote.Restarted += (_, _) => Interlocked.Increment(ref restartCount);

        // B's port is taken at the start, then free again: B is missing
        using var takenOnB = TakePort(addressB, port);
        await app.Api.App.StartRemoteAccess(TestCt);
        Assert.HasCount(1, remote.Urls);
        takenOnB.Dispose();

        // the watchdog's repair reads the LAN while the screen's poll confirms the addresses
        var read = lan.HoldNextRead();
        var tick = remote.WatchdogTick(TestCt);
        await read.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await app.Api.App.GetRemoteAccess(TestCt);
        read.Release([IPAddress.Loopback, addressB]);
        await tick.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        Assert.AreEqual("127.0.0.1,127.0.0.2", UrlHosts(remote), "The repair was dropped for a poll that confirmed.");
        Assert.AreEqual(1, restartCount);
    }

    // A repair whose read, older than a poll's, left out the address that served closed its listener, failed on the
    // other, and with no listener left took a free port: the address on the screen answered nothing for good
    [TestMethod]
    public async Task A_repair_keeps_the_live_listener_and_its_port_whatever_its_read()
    {
        var addressB = IPAddress.Parse("127.0.0.2");
        if (!CanBind(addressB))
            Assert.Inconclusive($"This machine cannot bind {addressB}.");

        var port = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback).Port;
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback, addressB] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        appOptions.WebHostPort = port;
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");

        // B's port stays taken: A alone serves, on the port
        using var takenOnB = TakePort(addressB, port);
        await app.Api.App.StartRemoteAccess(TestCt);
        var listenerA = remote.BoundListeners.Single();
        var pairUrl = remote.Urls.Single();

        // the watchdog's repair reads the LAN while the screen's poll confirms; the read comes back without A
        var read = lan.HoldNextRead();
        var tick = remote.WatchdogTick(TestCt);
        await read.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await app.Api.App.GetRemoteAccess(TestCt);
        read.Release([addressB]);
        await tick.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        Assert.AreSame(listenerA, remote.BoundListeners.Single(), "The repair closed the listener that served.");
        Assert.AreEqual(pairUrl, remote.Urls.Single(), "The host's address moved.");
    }

    // The always-on host's follow was dropped for every poll that confirmed the addresses during its read, and a poll
    // binds no address asked for already: on a LAN that stayed as it was, an address whose port came free stayed down
    [TestMethod]
    public async Task A_follow_whose_read_a_confirming_poll_passed_still_binds()
    {
        var addressB = IPAddress.Parse("127.0.0.2");
        if (!CanBind(addressB))
            Assert.Inconclusive($"This machine cannot bind {addressB}.");

        var port = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback).Port;
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback, addressB] };
        var appOptions = CreateWebHostOptions(isDebugMode: true, lan);
        appOptions.WebHostPort = port;

        // B's port is taken as the app's own start binds the always-on host, then free again: B is missing
        using var takenOnB = TakePort(addressB, port);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await AssertEqualsWait("127.0.0.1", () => UrlHosts(remote), "The host did not take the LAN.");
        takenOnB.Dispose();
        var restartCount = 0;
        remote.Restarted += (_, _) => Interlocked.Increment(ref restartCount);

        // the watchdog's follow reads the LAN while a poll confirms the addresses
        var read = lan.HoldNextRead();
        var tick = remote.WatchdogTick(TestCt);
        await read.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await app.Api.App.GetRemoteAccess(TestCt);
        read.Release([IPAddress.Loopback, addressB]);
        await tick.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        Assert.AreEqual("127.0.0.1,127.0.0.2", UrlHosts(remote), "The follow was dropped for a poll that confirmed.");
        Assert.AreEqual(1, restartCount);
    }

    // The local host's port is nobody's contract: a rebind takes the configured port back once it is free, with a new
    // token, where a start that finds the host bound changes neither
    [TestMethod]
    public async Task The_local_host_takes_its_port_back_at_a_rebind_only()
    {
        var port = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback).Port;
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        appOptions.WebHostPort = port;
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var local = (VpnHoodAppWebHost)RequireHost(app.LocalWebHost, "local");
        using var taken = TakePort(IPAddress.Loopback, port);
        var url = await local.EnsureStarted(TestCt);
        Assert.AreNotEqual(port, url.Port);

        taken.Stop();
        Assert.AreEqual(url, await local.EnsureStarted(TestCt), "A start that found the host bound moved it.");

        local.Rebind();
        var reboundUrl = local.Urls.Single();
        Assert.AreEqual(port, reboundUrl.Port);
        Assert.AreNotEqual(LocalApiToken.Read(url), LocalApiToken.Read(reboundUrl));
    }

    // A free port was looked for on the first address alone: one the device had lost by the bind threw, and the host
    // stayed down though another address could take a free port
    [TestMethod]
    public async Task A_free_port_is_looked_for_on_each_address()
    {
        var lostAddress = IPAddress.Parse("192.0.2.1");
        if (CanBind(lostAddress))
            Assert.Inconclusive($"This machine binds {lostAddress}.");

        var port = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback).Port;
        var lan = new TestLanAddressSource { Addresses = [lostAddress, IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        appOptions.WebHostPort = port;
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        using var taken = TakePort(IPAddress.Loopback, port);

        var url = await remote.EnsureStarted(TestCt);
        Assert.AreEqual("127.0.0.1", url.Host);
        Assert.AreNotEqual(port, url.Port);
        Assert.HasCount(1, remote.Urls);
    }

    // A tick that only let a listener go, or failed to add one, said a listener came back, and a page reloaded for
    // nothing: only one that came back is
    [TestMethod]
    public async Task Restarted_is_raised_only_where_a_listener_came_back()
    {
        var addressB = IPAddress.Parse("127.0.0.2");
        var addressC = IPAddress.Parse("127.0.0.3");
        var lostAddress = IPAddress.Parse("192.0.2.1");
        if (!CanBind(addressB) || !CanBind(addressC) || CanBind(lostAddress))
            Assert.Inconclusive("This machine cannot bind loopback addresses but 127.0.0.1, or binds TEST-NET-1.");

        // the app's own start binds the always-on host, which follows the LAN at each tick
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback, addressB] };
        var appOptions = CreateWebHostOptions(isDebugMode: true, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await AssertEqualsWait("127.0.0.1,127.0.0.2", () => UrlHosts(remote), "The host did not take the LAN.");
        var listenerB = remote.BoundListeners[1];
        var restartCount = 0;
        remote.Restarted += (_, _) => Interlocked.Increment(ref restartCount);

        lan.Addresses = [addressB];
        await remote.WatchdogTick(TestCt);
        Assert.AreEqual("127.0.0.2", UrlHosts(remote));
        Assert.AreEqual(0, restartCount, "A listener let go was said to come back.");

        // an address that cannot bind: the follow tries it at each tick, and warns of it once
        var lostEndPoint = new IPEndPoint(lostAddress, remote.Urls.Single().Port);
        var warningCount = BindWarningCount(lostEndPoint);
        lan.Addresses = [addressB, lostAddress];
        await remote.WatchdogTick(TestCt);
        await remote.WatchdogTick(TestCt);
        Assert.AreEqual("127.0.0.2", UrlHosts(remote));
        Assert.AreEqual(0, restartCount, "A listener that failed to bind was said to come back.");
        Assert.AreEqual(warningCount + 1, BindWarningCount(lostEndPoint),
            "A bind that kept failing warned at each tick.");

        lan.Addresses = [addressB, addressC];
        await remote.WatchdogTick(TestCt);
        CollectionAssert.AreEqual(new[] { "127.0.0.2", "127.0.0.3" }, remote.Urls.Select(x => x.Host).ToArray());
        Assert.AreEqual(1, restartCount);
        Assert.AreSame(listenerB, remote.BoundListeners[0], "The listener that stayed was replaced.");
    }

    // A bind failure that lasted was still taken for said once the LAN it was on was served whole again, so the first
    // failure on an address that came after went to Debug
    [TestMethod]
    public async Task A_bind_failure_after_the_host_was_whole_again_is_a_new_one()
    {
        var lostB = IPAddress.Parse("192.0.2.1");
        var lostC = IPAddress.Parse("192.0.2.2");
        if (CanBind(lostB) || CanBind(lostC))
            Assert.Inconclusive("This machine binds TEST-NET-1.");

        // the app's own start binds the always-on host, which follows the LAN at each tick
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: true, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await AssertEqualsWait("127.0.0.1", () => UrlHosts(remote), "The host did not take the LAN.");
        var endPointB = new IPEndPoint(lostB, remote.Urls.Single().Port);
        var endPointC = new IPEndPoint(lostC, remote.Urls.Single().Port);
        var warningsOnB = BindWarningCount(endPointB);
        var warningsOnC = BindWarningCount(endPointC);

        lan.Addresses = [IPAddress.Loopback, lostB];
        await remote.WatchdogTick(TestCt);
        await remote.WatchdogTick(TestCt);
        lan.Addresses = [IPAddress.Loopback];
        await remote.WatchdogTick(TestCt);
        lan.Addresses = [IPAddress.Loopback, lostC];
        await remote.WatchdogTick(TestCt);

        Assert.AreEqual(warningsOnB + 1, BindWarningCount(endPointB));
        Assert.AreEqual(warningsOnC + 1, BindWarningCount(endPointC), "A new failure was said at Debug.");
    }

    // A probe that judged a listener gone, and read the LAN while that listener was replaced on its address and port,
    // leaves the replacement: it judged another instance
    [TestMethod]
    public async Task A_late_probe_leaves_the_listener_that_replaced_the_one_it_judged()
    {
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        var pairUrl = await remote.EnsureStarted(TestCt);

        // the listener dies; a start, its caller's sign that it could not reach the host, probes it and reads the LAN
        remote.BoundListeners.Single().Stop();
        var startRead = lan.HoldNextRead();
        var start = remote.EnsureStarted(TestCt);
        await startRead.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        var probeRead = lan.HoldNextRead();
        startRead.Release([IPAddress.Loopback]);
        await probeRead.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        // meanwhile a rebind replaces it on the same address and port
        remote.Rebind();
        var replacement = remote.BoundListeners.Single();
        Assert.AreEqual(pairUrl, remote.Urls.Single());

        probeRead.Release([IPAddress.Loopback]);
        Assert.AreEqual(pairUrl, await start.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        Assert.AreSame(replacement, remote.BoundListeners.Single(), "The late probe let the replacement go.");
        Assert.IsTrue(replacement.IsListening);
    }

    // Of two starts over a dead listener, the first one's probe read the LAN before the second bound a new address B:
    // applied, that older read closed B's listener; dropped, the first start returned the dead listener's address,
    // which nothing answered. It looks again instead.
    [TestMethod]
    public async Task Overlapping_starts_over_a_dead_listener_return_addresses_that_answer()
    {
        var addressB = IPAddress.Parse("127.0.0.2");
        if (!CanBind(addressB))
            Assert.Inconclusive($"This machine cannot bind {addressB}.");

        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await remote.EnsureStarted(TestCt);
        remote.BoundListeners.Single().Stop();

        // the first start finds A's listener dead and reads the LAN, which has A alone
        var firstRead = lan.HoldNextRead();
        var first = remote.EnsureStarted(TestCt);
        await firstRead.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        var firstProbeRead = lan.HoldNextRead();
        firstRead.Release([IPAddress.Loopback]);
        await firstProbeRead.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        // the second binds B, then finds A's listener dead and reads the LAN in turn
        lan.Addresses = [IPAddress.Loopback, addressB];
        var secondRead = lan.HoldNextRead();
        var second = remote.EnsureStarted(TestCt);
        await secondRead.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        var secondProbeRead = lan.HoldNextRead();
        secondRead.Release([IPAddress.Loopback, addressB]);
        await secondProbeRead.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        var listenerB = remote.BoundListeners.Single(x => x.Address.Equals(addressB));

        // the first start's read, older than B, comes back
        firstProbeRead.Release([IPAddress.Loopback]);
        var firstUrl = await first.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        using var http = new HttpClient();
        StringAssert.Contains(await http.GetStringAsync(firstUrl, TestCt), PageTitle,
            "The first start's address does not answer.");

        Assert.AreSame(listenerB, remote.BoundListeners.SingleOrDefault(x => x.Address.Equals(addressB)),
            "An older read closed B's listener.");

        secondProbeRead.Release([IPAddress.Loopback, addressB]);
        var secondUrl = await second.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        StringAssert.Contains(await http.GetStringAsync(secondUrl, TestCt), PageTitle,
            "The second start's address does not answer.");

        Assert.AreEqual("127.0.0.1,127.0.0.2", UrlHosts(remote));
    }

    // A start, as a page that failed to load sends, and a resume, after which iOS may have closed the socket, each
    // probe the listeners and bring back one that died, saying so once
    [TestMethod]
    public async Task A_start_and_a_resume_bring_back_a_listener_that_died()
    {
        var lan = new TestLanAddressSource();
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var local = (VpnHoodAppWebHost)RequireHost(app.LocalWebHost, "local");
        await local.EnsureStarted(TestCt);
        var restartCount = 0;
        local.Restarted += (_, _) => Interlocked.Increment(ref restartCount);
        using var http = new HttpClient();

        var listener = local.BoundListeners.Single();
        listener.Stop();
        var url = await local.EnsureStarted(TestCt);
        Assert.AreNotSame(listener, local.BoundListeners.Single());
        StringAssert.Contains(await http.GetStringAsync(url, TestCt), PageTitle);
        Assert.AreEqual(1, restartCount);

        listener = local.BoundListeners.Single();
        listener.Stop();
        AppUiContext.NotifyResumed();
        await AssertEqualsWait(2, () => restartCount, "The resume did not bring the listener back.");
        Assert.AreNotSame(listener, local.BoundListeners.Single());
        StringAssert.Contains(await http.GetStringAsync(local.Urls.Single(), TestCt), PageTitle);
    }

    // A LAN that named an address twice asked for a listener more than the host could bind, so every tick found the
    // host short and read the LAN again; the same addresses in another order are the same LAN
    [TestMethod]
    public async Task An_address_named_twice_binds_once_and_leaves_the_host_whole()
    {
        var addressB = IPAddress.Parse("127.0.0.2");
        if (!CanBind(addressB))
            Assert.Inconclusive($"This machine cannot bind {addressB}.");

        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback, IPAddress.Loopback, addressB] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        await remote.EnsureStarted(TestCt);
        CollectionAssert.AreEqual(new[] { "127.0.0.1", "127.0.0.2" }, remote.Urls.Select(x => x.Host).ToArray());
        var listeners = remote.BoundListeners;

        var readCount = lan.ReadCount;
        await remote.WatchdogTick(TestCt);
        Assert.AreEqual(readCount, lan.ReadCount, "A tick found the host short of a listener.");

        // the same addresses in another order: the same listeners, in their order
        lan.Addresses = [addressB, IPAddress.Loopback];
        await remote.EnsureStarted(TestCt);
        CollectionAssert.AreEqual(listeners.ToArray(), remote.BoundListeners.ToArray());
        readCount = lan.ReadCount;
        await remote.WatchdogTick(TestCt);
        Assert.AreEqual(readCount, lan.ReadCount, "A tick found the host short of a listener.");
    }

    // CavemanTcp binds at once, but says it listens only once its accept loop, which a task runs, has begun: a look
    // right after a start took the live listener for dead
    [TestMethod]
    public void A_listener_says_it_listens_as_its_start_returns()
    {
        for (var i = 0; i < 20; i++) {
            var port = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback).Port;
            using var listener = new WebServerListener("test", IPAddress.Loopback, port, new TestWebServerFactory());
            listener.Start();
            Assert.IsTrue(listener.IsListening, "A live listener read as dead.");
        }
    }

    // A start whose accept loop a busy pool had not begun in its time threw, and the listener went: remote access moved
    // off its port. The listener stays bound, with a warning, and listens once its loop runs. The start never hears the
    // loop begin, as where a pool too busy to run it in time holds it
    [TestMethod]
    public async Task A_listener_whose_accept_loop_is_late_stays_bound()
    {
        var logCapture = TestLogCapture.Instance; // in the log before the start
        var port = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback).Port;
        using var listener = new WebServerListener("late", IPAddress.Loopback, port, new TestWebServerFactory()) {
            AcceptLoopStartTimeout = TimeSpan.FromMilliseconds(300),
            IsAcceptLoopStarted = _ => false
        };

        listener.Start();
        Assert.IsTrue(logCapture.GetWarnings().Any(x => x.StartsWith(
            "The late web server listener has not begun to accept connections", StringComparison.Ordinal)));

        await AssertEqualsWait(true, () => listener.IsListening);
        Assert.IsTrue(await listener.IsReachable(TestCt));
    }

    // A tick right after a start took the live listener for dead, before its accept loop had begun: it read the LAN
    // again, bound the listener anew and raised Restarted, which reloads the page. One that is gone still comes back
    [TestMethod]
    public async Task A_bound_listener_before_its_accept_loop_is_not_restarted()
    {
        var lan = new TestLanAddressSource { Addresses = [IPAddress.Loopback] };
        var appOptions = CreateWebHostOptions(isDebugMode: false, lan);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = (VpnHoodAppWebHost)RequireHost(app.RemoteWebHost, "remote");
        var restartCount = 0;
        remote.Restarted += (_, _) => Interlocked.Increment(ref restartCount);

        for (var i = 0; i < 10; i++) {
            await remote.Stop(TestCt);
            await remote.EnsureStarted(TestCt);
            var listeners = remote.BoundListeners;
            var readCount = lan.ReadCount;
            await remote.WatchdogTick(TestCt);
            CollectionAssert.AreEqual(listeners.ToArray(), remote.BoundListeners.ToArray(),
                "A tick replaced a live listener.");

            Assert.AreEqual(readCount, lan.ReadCount, "A tick took a live listener for dead.");
        }

        Assert.AreEqual(0, restartCount);

        // a listener that is gone comes back
        remote.BoundListeners[0].Stop();
        await remote.WatchdogTick(TestCt);
        Assert.AreEqual(1, restartCount);
    }

    // a zip whose reads wait for the test's word, as a slow first unpacking does, or fail where the word is a failure
    private sealed class HeldAsset(IAsset asset) : IAsset
    {
        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Held => _held.Task;
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<Stream> OpenReadAsync(CancellationToken cancellationToken)
        {
            _held.TrySetResult();
            await Gate.Task.WaitAsync(cancellationToken);
            return await asset.OpenReadAsync(cancellationToken);
        }
    }

    private static bool CanBind(IPAddress address)
    {
        try {
            var listener = new TcpListener(address, 0);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException) {
            return false;
        }
    }

    // a port held on an address, as another program holds it, which nothing else can bind there
    private static TcpListener TakePort(IPAddress address, int port)
    {
        var listener = new TcpListener(address, port);
        if (OperatingSystem.IsWindows())
            listener.ExclusiveAddressUse = true; // else Windows gives it to a socket that asks to reuse the address

        listener.Start();
        return listener;
    }

    // the address and port of each URL, in the host's order
    private static IReadOnlyList<string> UrlEndPoints(IAppWebHost host)
    {
        return host.Urls.Select(x => $"{x.Host}:{x.Port}").ToArray();
    }

    // the remote host's failed retries said at Warning: one host at a time makes them, as the class runs alone
    private static int RetryWarningCount()
    {
        return TestLogCapture.Instance.GetWarnings()
            .Count(x => x.StartsWith("The remote web host could not bind again", StringComparison.Ordinal));
    }

    // the failed binds on an address and port said at Warning
    private static int BindWarningCount(IPEndPoint endPoint)
    {
        return TestLogCapture.Instance.GetWarnings()
            .Count(x => x.Equals($"Could not bind the web host on {endPoint}.", StringComparison.Ordinal));
    }

    // a disposed always-on host said it was on, and a poll that held it across the app's close answered so
    [TestMethod]
    public async Task A_disposed_always_on_host_is_off()
    {
        var appOptions = CreateWebHostOptions(isDebugMode: true);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var remote = RequireHost(app.RemoteWebHost, "remote");
        Assert.IsTrue(remote.IsAlwaysOn);

        remote.Dispose();
        Assert.IsFalse(remote.IsActive);
    }

    private static byte[] Gzip(byte[] bytes)
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(bytes);

        return stream.ToArray();
    }

    [TestMethod]
    public async Task Loopback_api_asks_for_the_token()
    {
        // a release build: a loopback call to the API carries the token the local address does
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        PlantPromotionImage(appOptions);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var local = RequireHost(app.LocalWebHost, "local");
        var localUrl = await local.EnsureStarted(TestCt);
        var token = LocalApiToken.Read(localUrl);
        Assert.IsNotNull(token, "the local address carries its token after #");
        using var http = new HttpClient(new HttpClientHandler { UseCookies = false });

        // the page and its files are the install's: no token
        StringAssert.Contains(await http.GetStringAsync(localUrl, TestCt), PageTitle);

        // the API: refused without it, with another, or with it only as a cookie
        using var bare = await http.GetAsync(new Uri(localUrl, "api/app/state"), TestCt);
        Assert.AreEqual(HttpStatusCode.Unauthorized, bare.StatusCode);
        using var wrong = new HttpRequestMessage(HttpMethod.Get, new Uri(localUrl, "api/app/state"));
        wrong.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "nope");
        using var wrongResponse = await http.SendAsync(wrong, TestCt);
        Assert.AreEqual(HttpStatusCode.Unauthorized, wrongResponse.StatusCode);
        using var cookie = new HttpRequestMessage(HttpMethod.Get, new Uri(localUrl, "api/app/state"));
        cookie.Headers.Add("Cookie", $"vh-pair={token}");
        using var cookieResponse = await http.SendAsync(cookie, TestCt);
        Assert.AreEqual(HttpStatusCode.Unauthorized, cookieResponse.StatusCode, "loopback takes no cookie");
        using var withToken = LocalCall(HttpMethod.Get, localUrl, "api/app/state");
        using var withTokenResponse = await http.SendAsync(withToken, TestCt);
        Assert.AreEqual(HttpStatusCode.OK, withTokenResponse.StatusCode);

        // the promotion image holds nothing secret, and a preflight carries no credentials
        using var promotion = await http.GetAsync(new Uri(localUrl, "api/app/promotion.jpg"), TestCt);
        Assert.AreEqual(HttpStatusCode.OK, promotion.StatusCode);
        CollectionAssert.AreEqual(PromotionImageBytes, await promotion.Content.ReadAsByteArrayAsync(TestCt));
        using var preflight = new HttpRequestMessage(HttpMethod.Options, new Uri(localUrl, "api/app/state"));
        using var preflightResponse = await http.SendAsync(preflight, TestCt);
        Assert.AreEqual(HttpStatusCode.OK, preflightResponse.StatusCode);

        // a rebind makes a new token, and the old one is refused from then on
        ((VpnHoodAppWebHost)local).Rebind();
        var reboundUrl = local.Urls[0];
        Assert.AreNotEqual(token, LocalApiToken.Read(reboundUrl));
        using var stale = new HttpRequestMessage(HttpMethod.Get, new Uri(reboundUrl, "api/app/state"));
        stale.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var staleResponse = await http.SendAsync(stale, TestCt);
        Assert.AreEqual(HttpStatusCode.Unauthorized, staleResponse.StatusCode);
        using var fresh = LocalCall(HttpMethod.Get, reboundUrl, "api/app/state");
        using var freshResponse = await http.SendAsync(fresh, TestCt);
        Assert.AreEqual(HttpStatusCode.OK, freshResponse.StatusCode);
    }

    [TestMethod]
    public async Task A_box_with_no_screen_asks_for_its_password_once_one_is_set()
    {
        // A router's release build: remote access is its UI, on from the start, and no stop closes it. It asks for no
        // pairing, which no screen could show: it is open until a password is set from its page, then a browser signs
        // in once and keeps its session, across the app's runs too; a new password signs every browser out
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        appOptions.IsRemoteAccessKept = true;
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

        string session;
        await using (var app = TestAppHelper.CreateClientApp(appOptions)) {
            var remote = RequireHost(app.RemoteWebHost, "remote");
            Assert.IsTrue(remote.IsAlwaysOn);
            var url = await remote.EnsureStarted(TestCt);
            Assert.AreEqual(string.Empty, url.Query, "A box with no screen asked for a pairing.");
            Assert.IsTrue(app.Descriptor.IsRemoteAccessKept);
            Assert.IsFalse((await app.Api.App.GetState(TestCt)).IsRemoteAccessPasswordSet);

            // open before a password is set: the page, and the API that sets the first one
            using (var page = await http.GetAsync(url, TestCt))
                Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);
            using (var set = await SetRemoteAccessPassword(http, url, null, "first-password", null))
                Assert.AreEqual(HttpStatusCode.NoContent, set.StatusCode);
            Assert.IsTrue((await app.Api.App.GetState(TestCt)).IsRemoteAccessPasswordSet);

            // then a navigation gets the sign-in page and an API call is refused, but the UI's files stay open
            using (var page = await http.GetAsync(url, TestCt)) {
                Assert.AreEqual(HttpStatusCode.Unauthorized, page.StatusCode);
                StringAssert.Contains(await page.Content.ReadAsStringAsync(TestCt), "name=\"password\"");
            }
            using (var api = await http.GetAsync(new Uri(url, "api/app/state"), TestCt))
                Assert.AreEqual(HttpStatusCode.Unauthorized, api.StatusCode);
            using (var logo = await http.GetAsync(new Uri(url, "assets/" + app.Descriptor.LogoAssetPath.TrimStart('/')),
                TestCt))
                Assert.AreNotEqual(HttpStatusCode.Unauthorized, logo.StatusCode);

            // a wrong password signs nobody in; the right one gives the session, which opens the page
            using (var wrong = await SignIn(http, url, "wrong-password"))
                Assert.AreEqual(HttpStatusCode.Unauthorized, wrong.StatusCode);
            using (var right = await SignIn(http, url, "first-password")) {
                Assert.AreEqual(HttpStatusCode.SeeOther, right.StatusCode);
                session = ReadSessionCookie(right);
            }
            using (var page = await GetWithSession(http, url, session))
                Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);

            // nothing closes it while the app runs
            await remote.Stop(TestCt);
            Assert.IsTrue(remote.IsActive);
        }

        // the next run asks for the same password, and the session holds
        await using (var app = TestAppHelper.CreateClientApp(appOptions)) {
            var remote = RequireHost(app.RemoteWebHost, "remote");
            var url = await remote.EnsureStarted(TestCt);
            using (var page = await GetWithSession(http, url, session))
                Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);

            // a change asks for the current password, and signs every browser out
            using (var noCurrent = await SetRemoteAccessPassword(http, url, session, "second-password", null))
                Assert.AreEqual(HttpStatusCode.Forbidden, noCurrent.StatusCode);
            using (var change = await SetRemoteAccessPassword(http, url, session, "second-password", "first-password"))
                Assert.AreEqual(HttpStatusCode.NoContent, change.StatusCode);
            using (var old = await GetWithSession(http, url, session))
                Assert.AreEqual(HttpStatusCode.Unauthorized, old.StatusCode);
            using (var right = await SignIn(http, url, "second-password"))
                Assert.AreEqual(HttpStatusCode.SeeOther, right.StatusCode);
        }

        // the password's file deleted, as its reset does, the page is open again for a new one
        File.Delete(Path.Combine(appOptions.StorageFolderPath, "remote-access-password"));
        await using (var app = TestAppHelper.CreateClientApp(appOptions)) {
            var url = await RequireHost(app.RemoteWebHost, "remote").EnsureStarted(TestCt);
            using var page = await http.GetAsync(url, TestCt);
            Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);
        }
    }

    // A forgotten password is cleared at the box's own command line, which the sign-in page names where the app has
    // one, as a block of its own that reads left to right in every language; an app with no command keeps the words,
    // and the command's block stays hidden. The page is its embedded template, every placeholder filled in, a word
    // that holds a placeholder's name included.
    [TestMethod]
    [DataRow("vhclient remote-access reset-password")]
    [DataRow(null)]
    public void The_sign_in_page_names_the_password_reset(string? command)
    {
        var words = new SignInPageWords {
            Description = "Enter the password for {appName}.",
            Password = "Password",
            Continue = "Continue",
            WrongPassword = "Wrong password.",
            ForgotPassword = "Forgot the password?"
        };

        var page = SignInPage.Create(words, appName: "VpnHood", logoUrl: "/assets/logo.png", backgroundColor: "#000000",
            accentColor: "#ffffff", language: "fa", isRightToLeft: true, isWrongPassword: false,
            passwordResetCommand: command == null ? null : command + " <b>&");

        StringAssert.Contains(page, "<html lang=\"fa\" dir=\"rtl\">");
        StringAssert.Contains(page, "<p>Enter the password for {appName}.</p>", "A word was read as a placeholder.");
        StringAssert.Contains(page, "<p class=\"error\" role=\"alert\" hidden>Wrong password.</p>",
            "The wrong password's line shows with no wrong password.");
        StringAssert.Contains(page, "Forgot the password?");
        Assert.IsFalse(Regex.IsMatch(page.Replace("{appName}.</p>", ""), @"\{\w+\}"), "A placeholder was left.");
        if (command == null)
            StringAssert.Contains(page, "<code dir=\"ltr\" hidden></code>", "A command was named with none given.");
        else
            StringAssert.Contains(page, $"<code dir=\"ltr\">{command} &lt;b&gt;&amp;</code>",
                "The command was not named, as one block left to right, with its markup encoded.");
    }

    // A box with no screen's page is open until its password is set, so a public address, as a server's or a router's
    // internet side, never carries it, while its network's addresses do. No machine here has a public address to bind,
    // so the addresses it would bind are checked.
    [TestMethod]
    public void A_box_with_no_screen_listens_on_no_public_address()
    {
        IReadOnlyList<IPAddress> lanAddresses = [
            IPAddress.Parse("8.8.8.8"), IPAddress.Parse("192.168.1.1"), IPAddress.Parse("10.0.0.5"),
            IPAddress.Parse("203.0.114.7"), IPAddress.Parse("100.64.0.9"), IPAddress.Parse("172.16.4.2")
        ];

        var listened = VpnHoodAppWebHost.NonPublicAddresses(lanAddresses).Select(x => x.ToString()).ToArray();

        CollectionAssert.AreEqual(new[] { "192.168.1.1", "10.0.0.5", "100.64.0.9", "172.16.4.2" }, listened);
    }

    private Task<HttpResponseMessage> SignIn(HttpClient http, Uri url, string password)
    {
        return http.PostAsync(new Uri(url, "sign-in"),
            new FormUrlEncodedContent([new KeyValuePair<string, string>("password", password)]), TestCt);
    }

    private async Task<HttpResponseMessage> GetWithSession(HttpClient http, Uri url, string session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", $"vh-session={session}");
        return await http.SendAsync(request, TestCt);
    }

    private async Task<HttpResponseMessage> SetRemoteAccessPassword(HttpClient http, Uri url, string? session,
        string newPassword, string? currentPassword)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url, "api/app/remote-access/password"));
        request.Content = JsonContent.Create(new RemoteAccessPasswordRequest {
            NewPassword = newPassword,
            CurrentPassword = currentPassword
        });

        if (session != null)
            request.Headers.Add("Cookie", $"vh-session={session}");
        return await http.SendAsync(request, TestCt);
    }

    // the session the sign-in gave, as the cookie that carries it names it
    private static string ReadSessionCookie(HttpResponseMessage response)
    {
        var cookie = response.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("vh-session=", StringComparison.Ordinal));
        StringAssert.Contains(cookie, "HttpOnly");
        return cookie["vh-session=".Length..cookie.IndexOf(';')];
    }

    [TestMethod]
    public async Task Remote_access_is_always_on_for_a_developer()
    {
        // a debug build: the LAN listeners come up by themselves at Init and ask for no pairing, so
        // no screen holds them and closing one changes nothing
        var appOptions = CreateWebHostOptions(isDebugMode: true);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var local = RequireHost(app.LocalWebHost, "local");
        var remote = RequireHost(app.RemoteWebHost, "remote");
        using var http = new HttpClient();
        Assert.IsTrue(remote.IsAlwaysOn);
        Assert.IsTrue(remote.IsActive);

        var url = await remote.EnsureStarted(TestCt);
        var urls = remote.Urls;
        Assert.AreNotEqual(0, urls.Count, "the machine running the test has no LAN address");
        foreach (var address in urls)
            Assert.AreEqual(string.Empty, address.Query, "no pairing for a developer");

        var remoteAccess = await app.Api.App.GetRemoteAccess(TestCt);
        Assert.IsTrue(remoteAccess.IsAlwaysOn);
        Assert.IsTrue(remoteAccess.IsActive);

        // a bare address answers, and the web view's own listener is still loopback
        StringAssert.Contains(await http.GetStringAsync(url, TestCt), PageTitle);
        var localUrl = await local.EnsureStarted(TestCt);
        Assert.IsTrue(IPAddress.IsLoopback(IPAddress.Parse(localUrl.Host)));
        StringAssert.Contains(await http.GetStringAsync(localUrl, TestCt), PageTitle);

        // and its API asks for no token either: a developer's build keeps the door open on loopback too
        using var noToken = await http.GetAsync(new Uri(localUrl, "api/app/state"), TestCt);
        Assert.AreEqual(HttpStatusCode.OK, noToken.StatusCode);

        // any origin is welcome, echoed as itself, and passes the gate for the same reason: a
        // developer's build is deliberately open to whatever port their dev server is on
        using var corsRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(url, "api/app/state"));
        corsRequest.Headers.Add("Origin", "http://dev.example:5173");
        using var corsResponse = await http.SendAsync(corsRequest, TestCt);
        Assert.AreEqual("http://dev.example:5173", corsResponse.Headers.GetValues("Access-Control-Allow-Origin").Single());

        // a stranger's name in Host is still refused
        using var rebound = new HttpRequestMessage(HttpMethod.Get, new Uri(url, "api/app/state"));
        rebound.Headers.Host = "stranger.example";
        using var reboundResponse = await http.SendAsync(rebound, TestCt);
        Assert.AreEqual(HttpStatusCode.Forbidden, reboundResponse.StatusCode);

        // a stop is refused by a host nothing holds
        await remote.Stop(TestCt);
        Assert.IsTrue(remote.IsActive);
        Assert.IsTrue(remote.IsAlwaysOn);
        StringAssert.Contains(await http.GetStringAsync(url, TestCt), PageTitle);
    }

    [TestMethod]
    public async Task Local_host_waits_for_whatever_loads_from_it()
    {
        var appOptions = CreateWebHostOptions(isDebugMode: false);
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var local = RequireHost(app.LocalWebHost, "local");
        Assert.IsFalse(local.IsActive, "a head that shows a native UI never asks for it");

        await local.EnsureStarted(TestCt);
        Assert.IsTrue(local.IsActive);
    }
}
