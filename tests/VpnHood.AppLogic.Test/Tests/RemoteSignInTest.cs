using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.WebHost;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Test.Providers;
using ApiSignInMethods = VpnHood.AppLogic.Api.Accounts.SignInMethods;
using ApiSignInOptions = VpnHood.AppLogic.Api.Accounts.SignInOptions;
using ApiSignInResult = VpnHood.AppLogic.Api.Accounts.SignInResult;
using ApiSignInState = VpnHood.AppLogic.Api.Accounts.SignInState;

namespace VpnHood.AppLogic.Test.Tests;

// A TV's sign-in from the browser of its paired phone, as the app's web host serves it: the phone is told of the ways that work
// there, the app is told where that browser is, and the browser that the sign-in's page leads back goes on.
[TestClass]
[DoNotParallelize] // remote access follows the process-wide AppUiContext
public class RemoteSignInTest : TestAppBase
{
    private const string ReturnPath = "/sign-in-return?state=a-state";

    private readonly TestAccountProvider _accountProvider = new() { Account = new Account { UserId = Guid.Empty.ToString() } };
    private TestAuthenticationProvider Provider => _accountProvider.TestAuthenticationProvider;

    // The app knows a browser elsewhere by its connection, whatever the call says of itself: a page of the app's own device could
    // else be sent to a browser anywhere.
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task App_is_told_where_the_browser_of_another_device_is(bool isRemote)
    {
        await using var app = CreateApp();
        using var http = CreateBrowser();
        var url = isRemote ? await PairPhone(app, http) : await OpenLocal(app, http);

        var signInMethods = await http.GetFromJsonAsync<ApiSignInMethods>(new Uri(url, "api/account/sign-in-methods"), TestCt);
        Assert.AreEqual(isRemote ? "password,google,openid" : "password",
            string.Join(',', signInMethods?.Methods.Select(x => x.ProviderId) ?? []));

        using var response = await http.PostAsJsonAsync(new Uri(url, "api/account/sign-in"),
            new ApiSignInOptions { ProviderId = AuthProviders.Password, ReturnUrl = new Uri("http://stranger.example/") }, TestCt);
        response.EnsureSuccessStatusCode();
        Assert.AreEqual(isRemote ? new Uri(url, "/") : null, Provider.SignInCalls.Single().ReturnUrl);
    }

    // The page asks the TV something by way of the browser, which goes straight back with the answer: the UI, which would take
    // seconds to start on a phone, has no part in it.
    [TestMethod]
    public async Task Browser_goes_straight_back_to_the_page_with_the_apps_answer()
    {
        Provider.AnsweredPageUrl = new Uri("https://shop.example/signin/connect/authorize?state=a-state&device_proof=a%2Fproof");
        await using var app = CreateApp();
        using var http = CreateBrowser();
        var url = await PairPhone(app, http);
        using var response = await http.GetAsync(new Uri(url, $"{ReturnPath}&challenge=a-challenge"), TestCt);

        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        Assert.AreEqual(Provider.AnsweredPageUrl.AbsoluteUri, response.Headers.Location?.OriginalString);
        Assert.AreEqual("no-store", response.Headers.CacheControl?.ToString());
        Assert.AreEqual("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());

        var signIn = Provider.SignInCalls.Single();
        Assert.AreEqual(new Uri(url, $"{ReturnPath}&challenge=a-challenge"), signIn.PageUrl);
        Assert.AreEqual(new Uri(url, "/"), signIn.ReturnUrl);
    }

    // The sign-in ends as the browser is back, also where that is gone again before its phone has loaded the UI. The UI gets the
    // address, and asks by it who is signed in.
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Sign_in_ends_as_the_browser_is_back(bool isUiLoaded)
    {
        await using var app = CreateApp();
        using var http = CreateBrowser();
        var url = await PairPhone(app, http);
        await ReturnToUi(http, url, ReturnPath);
        await ReturnToUi(http, url, ReturnPath); // the browser asks again

        var signIn = isUiLoaded ? AskSignIn(http, url, ReturnPath) : null;
        Assert.IsNull(Provider.UserId);
        Provider.PageAnswer.SetResult();
        await AssertEqualsWait(Provider.NextUserId, () => Provider.UserId, "The sign-in does not end.");
        if (signIn != null) {
            using var response = await signIn;
            Assert.AreEqual(ApiSignInState.SignedIn, (await response.Content.ReadFromJsonAsync<ApiSignInResult>(TestCt))?.State);
        }

        Assert.AreEqual(new Uri(url, ReturnPath), Provider.SignInCalls.Single().PageUrl);
    }

    // what went wrong is the UI's to say too, also where the app has no answer for the page
    [TestMethod]
    [DataRow(ReturnPath)]
    [DataRow(ReturnPath + "&challenge=a-challenge")]
    public async Task UI_is_told_what_went_wrong(string path)
    {
        await using var app = CreateApp();
        using var http = CreateBrowser();
        var url = await PairPhone(app, http);
        Provider.PageAnswer.SetException(new InvalidOperationException("The sign-in on that page is over."));
        await ReturnToUi(http, url, path);
        using var response = await AskSignIn(http, url, path);
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("The sign-in on that page is over.", await response.Content.ReadAsStringAsync(TestCt));
        Assert.HasCount(1, Provider.SignInCalls);
    }

    // A window may close while its sign-in waits for the browser. The log, which a person sends with a report, tells no error of it.
    [TestMethod]
    public async Task Window_that_is_gone_before_its_answer_is_no_error()
    {
        const string goneText = "The caller was gone before its answer. Path: /api/account/sign-in";
        TestLogCapture.Instance.CaptureLines(goneText);
        var errorCount = TestLogCapture.Instance.GetErrors().Count;
        await using var app = CreateApp();
        using var window = new HttpClient(new SocketsHttpHandler { ConnectCallback = ConnectToReset });
        var url = await OpenLocal(app, window);
        using var closeCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var signIn = window.PostAsJsonAsync(new Uri(url, "api/account/sign-in"),
            new ApiSignInOptions { ProviderId = AuthProviders.OpenId, PageUrl = TestAuthenticationProvider.PageUrl }, closeCts.Token);

        await AssertEqualsWait(1, () => Provider.SignInCalls.Count, "The app is not asked.");
        await closeCts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => signIn);
        await Task.Delay(200, TestCt); // the app's side of the connection learns of it
        Provider.PageAnswer.SetResult();
        await AssertEqualsWait(1, () => TestLogCapture.Instance.GetLines(goneText).Count, "The app does not see that the window is gone.");
        Assert.HasCount(errorCount, TestLogCapture.Instance.GetErrors());
    }

    // a browser in the network that was never paired gets nothing of it, as of everything here
    [TestMethod]
    public async Task Browser_that_is_not_paired_goes_nowhere()
    {
        await using var app = CreateApp();
        using var phone = CreateBrowser();
        var url = await PairPhone(app, phone);
        using var stranger = CreateBrowser();
        using var response = await stranger.GetAsync(new Uri(url, $"{ReturnPath}&challenge=a-challenge"), TestCt);
        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.IsEmpty(Provider.SignInCalls);
    }

    // a TV's app, whose own screen has the password alone, and whose phone has the page too
    private VpnHoodApp CreateApp()
    {
        Provider.ProviderIds = [AuthProviders.Password];
        Provider.SignInMethods = new SignInMethods {
            Methods = [new SignInMethod { ProviderId = AuthProviders.Password }],
            RemoteMethods = [
                new SignInMethod { ProviderId = AuthProviders.Password },
                new SignInMethod { ProviderId = AuthProviders.Google, IsPageOpenedByUi = true },
                new SignInMethod { ProviderId = AuthProviders.OpenId, IsPageOpenedByUi = true }
            ]
        };

        // a debug build asks no phone for its pairing
        var appOptions = TestAppHelper.CreateAppOptions(isDebugMode: false);
        appOptions.AccountProvider = _accountProvider;
        appOptions.WebHostFactory = new VpnHoodAppWebHostFactory();
        appOptions.WebRootZipAsset = TestAppHelper.CreateWebRootZip("remote-sign-in-test");
        var app = TestAppHelper.CreateClientApp(appOptions);
        ImportProfile(app);
        return app;
    }

    private async Task ReturnToUi(HttpClient http, Uri url, string path)
    {
        using var response = await http.GetAsync(new Uri(url, path), TestCt);
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        Assert.AreEqual($"/#{path}", response.Headers.Location?.OriginalString);
    }

    // as the UI does with the address that it finds after "#"
    private Task<HttpResponseMessage> AskSignIn(HttpClient http, Uri url, string path)
    {
        return http.PostAsJsonAsync(new Uri(url, "api/account/sign-in"),
            new ApiSignInOptions { ProviderId = AuthProviders.OpenId, PageUrl = new Uri(url, path) }, TestCt);
    }

    // a browser that shows each step, and keeps the cookies of its own
    private static HttpClient CreateBrowser()
    {
        return new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
    }

    // a connection that ends in a reset, so that nothing written to it after that seems to arrive
    private static async ValueTask<Stream> ConnectToReset(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { LingerState = new LingerOption(true, 0) };
        await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
        return new NetworkStream(socket, ownsSocket: true);
    }

    // the phone scans the code on the TV, whose address then opens in its browser
    private async Task<Uri> PairPhone(VpnHoodApp app, HttpClient http)
    {
        var remoteAccess = await app.Api.App.StartRemoteAccess(TestCt);
        var pairUrl = remoteAccess.Urls.FirstOrDefault();
        if (pairUrl == null)
            Assert.Inconclusive("This machine has no LAN address to pair over.");

        using var response = await http.GetAsync(pairUrl, TestCt);
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        return new Uri(pairUrl, "/");
    }

    // the app's own window
    private async Task<Uri> OpenLocal(VpnHoodApp app, HttpClient http)
    {
        var localHost = app.LocalWebHost ?? throw new InvalidOperationException("The app has no web host.");
        var url = await localHost.EnsureStarted(TestCt);
        http.DefaultRequestHeaders.Authorization = new("Bearer", LocalApiToken.Read(url));
        return new Uri(url, "/");
    }
}
