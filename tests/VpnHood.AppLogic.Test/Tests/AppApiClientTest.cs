using System.Net;
using System.Net.Http.Headers;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.AppLogic.Api.WebHost;
using VpnHood.AppLogic.Api.HttpClients;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.Api.SplitTunneling;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Services.Updaters;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Common.Tokens;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Exceptions;
using VpnHood.Net.Toolkit.Utils;
using ConnectPlanId = VpnHood.AppLogic.Api.App.ConnectPlanId;
// ReSharper disable ShortLivedHttpClient

namespace VpnHood.AppLogic.Test.Tests;

// The HTTP client of the web host's API, against the local web host itself: what a paired browser
// dials, read back into the same DTOs the in-process controllers hand a UI on the device.
[TestClass]
[DoNotParallelize] // the web hosts follow the process-wide AppUiContext
public class AppApiClientTest : TestAppBase
{
    private static Token CreateToken()
    {
        var randomId = Guid.NewGuid();
        return new Token {
            Name = "Default Test Server",
            IssuedAt = DateTime.UtcNow,
            SupportId = "1",
            TokenId = randomId.ToString(),
            Secret = randomId.ToByteArray(),
            ServerToken = new ServerToken {
                HostEndPoints = [IPEndPoint.Parse("127.0.0.1:443")],
                CertificateHash = randomId.ToByteArray(),
                HostName = randomId.ToString(),
                HostPort = 443,
                Secret = randomId.ToByteArray(),
                CreatedTime = DateTime.UtcNow,
                IsValidHostName = false
            }
        };
    }

    // a release build, whose loopback API asks for the token
    private AppOptions CreateAppOptions()
    {
        var appOptions = TestAppHelper.CreateAppOptions(isDebugMode: false);
        appOptions.WebHostFactory = new VpnHoodAppWebHostFactory();
        appOptions.WebRootZipAsset = TestAppHelper.CreateWebRootZip("web-root-test");
        return appOptions;
    }

    // The address without the web view's cache-buster: the client builds its own paths on it, and sends the token the
    // address carries, as the window does.
    private async Task<HttpClient> CreateHttpClient(VpnHoodApp app)
    {
        var localHost = app.LocalWebHost ?? throw new InvalidOperationException("The app has no local web host.");
        var localUrl = await localHost.EnsureStarted(TestCt);
        var http = new HttpClient { BaseAddress = new Uri(localUrl.GetLeftPart(UriPartial.Authority) + "/") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            LocalApiToken.Read(localUrl) ?? throw new InvalidOperationException("The local address carries no token."));
        return http;
    }

    // a UI over HTTP names the server alone, and the app repeats the failed trial, not the ordinary plan
    [TestMethod]
    public async Task A_diagnose_over_http_repeats_the_last_connect()
    {
        var token = CreateToken();
        token.ServerToken.HostEndPoints = [VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback)];
        await using var app = TestAppHelper.CreateClientApp(CreateAppOptions());
        var vpnProfileId = app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId;
        var otherToken = CreateToken();
        otherToken.ServerToken.HostEndPoints = token.ServerToken.HostEndPoints;
        var otherProfileId = app.VpnProfileService.ImportAccessKey(otherToken.ToAccessKey()).VpnProfileId;
        using var http = await CreateHttpClient(app);
        var api = VpnHoodApiHttpFactory.Create(http);

        await Assert.ThrowsAsync<Exception>(() =>
            api.App.Connect(vpnProfileId, null, ConnectPlanId.PremiumByTrial, TestCt));
        Assert.IsTrue((await api.App.GetState(TestCt)).HasPremiumTrialFailed);

        // one answer is enough for the check before the connect, whatever this machine's network
        app.Diagnoser.TestPingIpAddresses = [IPAddress.Loopback];
        await Assert.ThrowsAsync<Exception>(() => api.App.Diagnose(vpnProfileId: null, TestCt));
        var state = await api.App.GetState(TestCt);
        Assert.AreEqual(vpnProfileId, state.VpnProfile?.VpnProfileId);
        Assert.IsTrue(state.HasDiagnoseRequested);
        Assert.IsTrue(state.HasPremiumTrialFailed, "The diagnose was no trial.");

        // the server named is the one diagnosed, with nothing of its own to repeat
        await Assert.ThrowsAsync<Exception>(() => api.App.Diagnose(otherProfileId, TestCt));
        state = await api.App.GetState(TestCt);
        Assert.AreEqual(otherProfileId, state.VpnProfile?.VpnProfileId);
        Assert.IsFalse(state.HasPremiumTrialFailed);
    }

    [TestMethod]
    public async Task Http_client_reads_and_writes_through_the_web_host()
    {
        var appOptions = CreateAppOptions();
        var token = CreateToken();
        appOptions.AccessKeys = [token.ToAccessKey()];
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        using var http = await CreateHttpClient(app);
        var api = VpnHoodApiHttpFactory.Create(http);

        // the configuration, whole: the descriptor, the state, the settings, the profiles, the languages
        var config = await api.App.Configure(new ConfigParams { AvailableCultures = ["en", "fa"] }, TestCt);
        Assert.AreEqual(app.Descriptor.AppId, config.Descriptor.AppId);
        Assert.IsTrue(config.Descriptor.IsSplitCountrySupported, "the test app has the IP-location data");
        Assert.IsFalse(config.IsRemote, "loopback is the app's own web view");
        Assert.AreEqual(1, config.VpnProfileInfos.Count);
        Assert.AreEqual(token.TokenId, config.VpnProfileInfos[0].TokenId);
        CollectionAssert.AreEqual(new[] { "en", "fa" }, config.AvailableCultureInfos.Select(x => x.Code).ToArray());
        Assert.AreEqual(app.State.ConnectionState, config.State.ConnectionState);

        // the settings written as one and read back by the app
        var settings = config.UserSettings;
        settings.CultureCode = "fa";
        await api.App.SetUserSettings(settings, TestCt);
        Assert.AreEqual("fa", app.UserSettings.CultureCode);
        var state = await api.App.GetState(TestCt);
        Assert.AreEqual("fa", state.CurrentUiCultureInfo.Code);

        // a profile, through its own controller
        var profileId = config.VpnProfileInfos[0].VpnProfileId;
        var profile = await api.VpnProfiles.Get(profileId, TestCt);
        Assert.AreEqual(token.Name, profile.VpnProfileName);
        var renamed = await api.VpnProfiles.Update(profileId,
            new VpnProfileUpdateParams { VpnProfileName = new Patch<string?>("Renamed") }, TestCt);
        Assert.AreEqual("Renamed", renamed.VpnProfileName);

        // a split list
        await api.App.SetSplitDomains(new SplitDomains { Excludes = "example.com", Includes = "", Blocks = "" },
            TestCt);
        var domains = await api.App.GetSplitDomains(TestCt);
        Assert.AreEqual("example.com", domains.Excludes);

        // nothing to say is an empty reply, not a failure
        Assert.IsNull(await api.Account.Get(TestCt));
        Assert.IsNull(await api.Account.GetPasswordResetUrl(TestCt));

        // the two replies that are not JSON: the log as text, the promotion image as bytes - while
        // the access code IS json, so a quoted empty string must come back as an empty one
        Assert.IsNotNull(await api.App.Log(TestCt));
        Assert.AreEqual(string.Empty, await api.VpnProfiles.GetAccessCode(profileId, TestCt));
        await Assert.ThrowsExactlyAsync<NotExistsException>(() => api.App.PromotionImage(TestCt));

        // a failure the server reported comes back as the exception it names
        await Assert.ThrowsExactlyAsync<NotExistsException>(() => api.VpnProfiles.Get(Guid.NewGuid(), TestCt));
    }

    // The local network's Allow from a paired browser: the device asks on its own screen, and the button's choice to
    // open the system's settings, where the system no longer asks, crosses with it
    [TestMethod]
    public async Task Http_client_carries_the_choice_to_open_the_settings()
    {
        var appOptions = CreateAppOptions();
        var deviceUiProvider = new TestDeviceUiProvider { IsLocalNetworkBlocked = true, LocalNetworkAnswer = false };
        appOptions.DeviceUiProvider = deviceUiProvider;
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        using var http = await CreateHttpClient(app);
        var api = VpnHoodApiHttpFactory.Create(http);

        Assert.IsFalse(await api.Intents.RequestLocalNetwork(openSettings: true, TestCt));
        Assert.IsTrue(deviceUiProvider.LastLocalNetworkOpenSettings);
        Assert.IsFalse(await api.Intents.RequestLocalNetwork(openSettings: false, TestCt));
        Assert.IsFalse(deviceUiProvider.LastLocalNetworkOpenSettings);
        Assert.IsFalse((await api.App.GetState(TestCt)).IsLocalNetworkAllowed);
    }

    // A failure of a type only the app knows - a connect refused while the app installs its update - comes back as an
    // ApiException with the app's message and the type's name, which the web host's camelCase body carries.
    [TestMethod]
    public async Task An_app_failure_comes_back_with_its_message_and_name()
    {
        var appOptions = CreateAppOptions();
        var folderPath = Directory.CreateDirectory(Path.Combine(TestHelper.WorkingPath, $"desktop-{Guid.NewGuid():N}"))
            .FullName;
        var updater = new TestDesktopUpdaterProvider(folderPath);
        appOptions.UpdaterOptions = new AppUpdaterOptions { UpdaterProvider = updater };
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        using var http = await CreateHttpClient(app);
        var api = VpnHoodApiHttpFactory.Create(http);

        Directory.CreateDirectory(updater.UpdatesPath);
        await File.WriteAllTextAsync(Path.Combine(updater.UpdatesPath, "2.0.0-setup.exe"), "setup", TestCt);
        var install = updater.InstallDownloadedUpdate(isStillIdle: () => true, TestCt);
        var exception = await Assert.ThrowsExactlyAsync<ApiException>(() =>
            api.App.Connect(null, null, ConnectPlanId.Normal, TestCt));
        Assert.AreEqual(new AppUpdatingException().Message, exception.Message);
        Assert.AreEqual(nameof(AppUpdatingException), exception.ExceptionTypeName);

        updater.InstallerEnd.SetResult("The installed version is up to date.");
        await install;
    }
}
