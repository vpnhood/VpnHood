using System.Diagnostics;
using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.Test;
using VpnHood.AppUi.Avalonia.Classic;
using VpnHood.Core.Client.Devices.Abstractions;
using VpnHood.AppUi.Avalonia.Classic.Styles;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Test.Providers;
using VpnHood.Core.Common.Tokens;
using VpnHood.Net.Toolkit.Assets;

namespace VpnHood.AppUi.Test;

// The classic UI on a real app, with no screen. Avalonia's headless session, one for the process as the UI is one,
// runs each test on its UI thread; the UI starts as a host starts it, on the app's API and the store beside the tests,
// and its main view stays in a window of its own until the test ends.
public abstract class UiTestBase : TestAppBase
{
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(10);
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() =>
        HeadlessUnitTestSession.StartNew(typeof(UiTestBase), AvaloniaTestIsolationLevel.PerAssembly));

    private VpnHoodApp? _app;
    private Window? _window;
    private MainView? _view;

    // the session makes the UI's application from this
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<ClassicAvaloniaApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }

    // The test's body on the UI thread. Then the view's clock stops, its window closes and the app goes, in that order,
    // as the view reads the app until its clock stops.
    protected Task RunUi(Func<Task> test)
    {
        return Session.Value.Dispatch(async () => {
            try {
                await test();
            }
            finally {
                _view?.ViewModel.Dispose();
                _window?.Close();
                if (_app != null)
                    await _app.DisposeAsync();
            }

            return true;
        }, TestCt);
    }

    // The app as the app's own tests make it, with the UI's store, for the test to set up before the UI starts on it; a
    // Debug build unless the test needs a release's difference, on the test's own device unless it needs another.
    protected VpnHoodApp CreateApp(Action<AppOptions>? configure = null, bool isDebugMode = true, IDevice? device = null)
    {
        var appOptions = TestAppHelper.CreateAppOptions(isDebugMode);
        appOptions.UiZipAssets = [new Asset(TestAppHelper.AssetProvider, "assets/ui.zip")];
        configure?.Invoke(appOptions);
        _app = TestAppHelper.CreateClientApp(appOptions, device);
        return _app;
    }

    // a server's profile, the one in use, which an account needs
    protected static Guid ImportProfile(VpnHoodApp app)
    {
        var randomId = Guid.NewGuid();
        var token = new Token {
            Name = "Test Server",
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

        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        app.UserSettings.VpnProfileId = vpnProfile.VpnProfileId;
        app.SettingsService.Save();
        return vpnProfile.VpnProfileId;
    }

    // The UI started on the app as a host starts it, through the API given or the app's own, with the first run's
    // questions answered, and its main view shown: in the app's look, or in a product's of this manifest.
    protected async Task<MainView> StartUi(VpnHoodApi? api = null, string? ownLook = null)
    {
        var app = _app ?? throw new InvalidOperationException("The test has made no app.");
        app.UserSettings.IsLicenseAccepted = true;
        app.UserSettings.IsAnonymousTrackerPrompted = true;
        app.SettingsService.Save();

        await AvaloniaUiHosting.StartAsync<ClassicAvaloniaApp>(api ?? app.Api, app.UiAssetProvider, TestCt);
        if (ownLook != null)
            await AppTheme.PrepareAsync(new TextAssetProvider("themes/own/manifest.json", ownLook), "own", TestCt);

        _view = new MainView();
        _window = new Window { Width = 480, Height = 900, Content = _view };
        _window.Show();
        Settle();
        return _view;
    }

    // Settles the UI again and again until it is so. On the UI thread all the way, which AssertEqualsWait leaves at its first
    // wait.
    protected async Task SettleUntil(Func<bool> condition, string message)
    {
        var startTime = Stopwatch.GetTimestamp();
        Settle();
        while (!condition()) {
            if (Stopwatch.GetElapsedTime(startTime) > SettleTimeout)
                Assert.Fail(message);

            await Task.Delay(20, TestCt);
            Settle();
        }
    }

    // what the UI thread has been given to do, done: the posts, the layout, and a frame for the transitions
    protected static void Settle()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }
}
