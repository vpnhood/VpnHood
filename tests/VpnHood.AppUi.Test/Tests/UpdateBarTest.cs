using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppLogic.Api.Updaters;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Services.Updaters;
using VpnHood.AppLogic.App.Utils;
using VpnHood.AppLogic.Test;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.AppUi.Avalonia.Classic;
using VpnHood.AppUi.Avalonia.Classic.Styles;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppUi.Avalonia.Classic.Views.Homes;
using VpnHood.AppUi.Common;
using VpnHood.AppUi.Test.Providers;
using VpnHood.Test;
using ProviderUpdateStage = VpnHood.AppLogic.Abstractions.Updaters.AppUpdateStage;

namespace VpnHood.AppUi.Test.Tests;

// A newer version was told by a panel over the top quarter of the home. It is one line in the header's place, and a press on
// its words opens the rest
[TestClass]
public class UpdateBarTest : UiTestBase
{
    private readonly TestPackageUpdaterProvider _updater = new() { IsAutomaticUpdateOnValue = false };
    private static Version AppVersion => typeof(VpnHoodApp).Assembly.GetName().Version ?? throw new InvalidOperationException("The app has no version.");
    private static Version NewerVersion => new(AppVersion.Major, AppVersion.Minor, AppVersion.Build + 1);

    [TestCleanup]
    public async Task RestoreUi()
    {
        // the UI is one for the process, and so are its look and its language
        await AppTheme.PrepareAsync(new TextAssetProvider("", ""), uiTheme: null, CancellationToken.None);
        AvaloniaUiHosting.HasSystemProxy = null;
    }

    [TestMethod]
    [DataRow("classic")]
    [DataRow("map")]
    [DataRow("globe")]
    [DataRow("switch")]
    [DataRow("cards")]
    public Task The_line_takes_the_headers_place_and_covers_nothing_else(string home)
    {
        return RunUi(async () => {
            AvaloniaUiHosting.HasSystemProxy = () => true;
            using var accessManager = await TestHelper.CreateAccessManager();
            await using var server = await TestHelper.CreateServer(accessManager);
            var app = CreateUpdatableApp();
            var token = await TestHelper.CreateAccessToken(server);
            await app.Connect(app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId, TestCt);

            var view = await StartUi(ownLook: $$"""{ "basedOn": "blue", "tones": {}, "home": "{{home}}" }""");
            await SettleUntil(() => view.UpdateNotice.IsVisible && view.ViewModel.HasBadges, "The line or the badges do not show.");
            foreach (var hasNoticeBar in new[] { true, false }) {
                if (!hasNoticeBar)
                    view.ViewModel.CloseSystemProxyNotice();
                await view.ViewModel.ReloadInfo(TestCt);

                foreach (var size in new[] { new Size(320, 480), new Size(360, 568), new Size(640, 400), new Size(400, 800), new Size(1000, 600) }) {
                    var window = TopLevel.GetTopLevel(view) as Window ?? throw new InvalidOperationException("The view is in no window.");
                    window.Width = size.Width;
                    window.Height = size.Height;
                    Settle();
                    Assert.AreEqual(hasNoticeBar, view.SystemProxyBar.IsVisible);
                    AssertPlaced(view, $"{home}, {size}, {(hasNoticeBar ? "with" : "without")} a notice bar");
                }
            }

            // closed, the header has its place back
            Press(view.UpdateNotice, "CloseButton");
            var header = view.GetVisualDescendants().OfType<HomeHeader>().Single();
            Assert.IsFalse(view.UpdateNotice.IsVisible);
            Assert.IsTrue(header.IsEffectivelyEnabled);
            Assert.IsNull(header.RenderTransform);
            Assert.AreEqual(0, ((HomePage)view.CurrentPage).Padding.Top);
        });
    }

    [TestMethod]
    public Task The_cross_puts_it_off_and_the_menu_opens_over_it()
    {
        return RunUi(async () => {
            var app = CreateUpdatableApp();
            var view = await StartWithUpdate();
            Press(view.UpdateNotice, "MenuButton");
            Assert.IsTrue(view.DrawerLayer.IsVisible, "The menu did not open.");
            view.CloseDrawer();
            await SettleUntil(() => !view.DrawerLayer.IsVisible, "The menu did not close.");

            // over the home only
            view.Navigate(new SettingsView(view));
            Settle();
            Assert.IsFalse(view.UpdateNotice.IsVisible, "The line lies over a page that is no home.");
            view.GoBack();
            Settle();
            Assert.IsTrue(view.UpdateNotice.IsVisible);

            Find<Button>(view.UpdateNotice, "CloseButton").Focus();
            Press(view.UpdateNotice, "CloseButton");
            Assert.IsFalse(view.UpdateNotice.IsVisible);
            Assert.IsTrue(Find<Button>(view, "ConnectButton").IsFocused, "The home did not take the focus back.");
            await SettleUntil(() => app.State.UpdaterStatus?.Prompt == false, "The update was not put off.");
            await view.ViewModel.ReloadInfo(TestCt);
            Settle();
            Assert.IsFalse(view.UpdateNotice.IsVisible, "The line came back.");
        });
    }

    // the line downloads at once, and says first what an install does to a session
    [TestMethod]
    public Task The_line_updates_the_app()
    {
        return RunUi(async () => {
            using var accessManager = await TestHelper.CreateAccessManager();
            await using var server = await TestHelper.CreateServer(accessManager);
            var app = CreateUpdatableApp();
            var token = await TestHelper.CreateAccessToken(server);
            var view = await StartWithUpdate();
            AssertTitle(view, Strings.Current.UpdateAvailable, hasAction: true);

            Press(view.UpdateNotice, "ActionButton");
            await SettleUntil(() => _updater.StartedRelease != null, "The download did not start.");
            await view.ViewModel.ReloadInfo(TestCt);
            Settle();
            AssertTitle(view, Strings.Current.UpdateDownloading(50), hasAction: false);
            Assert.IsTrue(Find<ProgressBar>(view.UpdateNotice, "DownloadProgress").IsVisible);

            await app.Connect(app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId, TestCt);
            await MoveTo(view, ProviderUpdateStage.Downloaded);
            AssertTitle(view, Strings.Current.UpdateReady, hasAction: true);

            Press(view.UpdateNotice, "ActionButton");
            var dialog = FindDialog(view);
            Assert.IsNull(_updater.CompletedRelease, "It installed without a word on the session.");
            Assert.AreEqual(Strings.Current.UpdateVpnDisconnects, Find<TextBlock>(dialog, "MessageText").Text);

            Press(dialog, "ActionButton");
            await SettleUntil(() => _updater.CompletedRelease != null, "It did not install.");
            Assert.IsFalse(view.DialogLayer.IsVisible, "The details stayed open.");

            // with nothing to say first
            _updater.CompletedRelease = null;
            await app.Disconnect();
            await view.ViewModel.ReloadInfo(TestCt);
            Settle();
            Press(view.UpdateNotice, "ActionButton");
            await SettleUntil(() => _updater.CompletedRelease != null, "It did not install at once.");
        });
    }

    // no cross for a version that stops working soon, so nobody closes it unread; the details have Later
    [TestMethod]
    public Task A_version_that_stops_working_is_put_off_in_the_details_alone()
    {
        return RunUi(async () => {
            CreateUpdatableApp(AppVersion);
            var view = await StartWithUpdate();
            AssertTitle(view, Strings.Current.VersionTooOld, hasAction: true);
            Assert.IsFalse(Find<Button>(view.UpdateNotice, "CloseButton").IsVisible);

            Press(view.UpdateNotice, "DetailsButton");
            var dialog = FindDialog(view);
            Assert.IsTrue(Find<TextBlock>(dialog, "DeprecatedText").IsVisible);
            Press(dialog, "LaterButton");
            Assert.IsFalse(view.DialogLayer.IsVisible);
            Assert.IsFalse(view.UpdateNotice.IsVisible);
        });
    }

    // an app that does not update itself: the store, and the other way for a person who cannot reach it
    [TestMethod]
    public Task The_details_have_another_way_than_the_store()
    {
        return RunUi(async () => {
            CreateUpdatableApp(hasUpdater: false, googlePlayUrl: new Uri("https://localhost/store"));
            var view = await StartWithUpdate();
            Press(view.UpdateNotice, "DetailsButton");
            var dialog = FindDialog(view);
            Assert.AreEqual(Strings.Current.UpdateFromGooglePlay, Find<Button>(dialog, "ActionButton").Content);
            Assert.IsFalse(Find<StackPanel>(dialog, "AlternativePanel").IsVisible);

            // a second later it is still what the person asked for
            Press(dialog, "NoStoreButton");
            await view.ViewModel.ReloadInfo(TestCt);
            Settle();
            Assert.IsFalse(Find<Button>(dialog, "NoStoreButton").IsVisible);
            Assert.IsTrue(Find<StackPanel>(dialog, "AlternativePanel").IsVisible);

            // the update gone, there is nothing more to tell
            view.ViewModel.Update.Hide();
            Settle();
            Assert.IsFalse(view.DialogLayer.IsVisible);
        });
    }

    // a remote was six presses away from it, and a button that goes with its stage took the focus with it
    [TestMethod]
    public Task A_tvs_remote_has_the_line_as_it_comes_and_as_the_update_moves_on()
    {
        return RunUi(async () => {
            var app = CreateUpdatableApp(newVersion: AppVersion);
            app.UserSettings.DebugData1 = DebugCommands.TvMode;
            var view = await StartUi();
            Assert.IsTrue(VhApp.IsTvUi);
            Assert.IsFalse(view.UpdateNotice.IsVisible);
            Assert.IsTrue(Find<Button>(view, "ConnectButton").IsFocused);

            SetRelease(NewerVersion);
            await view.ViewModel.CheckForUpdate(TestCt);
            await view.ViewModel.ReloadInfo(TestCt);
            Settle();
            Assert.IsFalse(Find<Button>(view.UpdateNotice, "MenuButton").IsVisible);
            Assert.IsTrue(Find<Button>(view.UpdateNotice, "ActionButton").IsFocused, "The remote does not have the line.");

            await MoveTo(view, ProviderUpdateStage.Downloading);
            Assert.IsTrue(Find<Button>(view.UpdateNotice, "CloseButton").IsFocused, "The focus went with the button.");
            await MoveTo(view, ProviderUpdateStage.Downloaded);
            Assert.IsTrue(Find<Button>(view.UpdateNotice, "ActionButton").IsFocused, "The remote does not have Install.");
        });
    }

    [TestMethod]
    [DataRow(320)]
    [DataRow(360)]
    public Task The_words_fit_in_every_language(int width)
    {
        return RunUi(async () => {
            var app = CreateUpdatableApp();
            var view = await StartWithUpdate();
            var window = TopLevel.GetTopLevel(view) as Window ?? throw new InvalidOperationException("The view is in no window.");
            window.Width = width;
            window.Height = 640;
            try {
                var cut = new List<string>();
                foreach (var culture in ClassicAvaloniaApp.AvailableCultures) {
                    app.UserSettings.CultureCode = culture;
                    await view.ViewModel.ReloadInfo(TestCt);
                    await SettleUntil(() => Strings.Current.CultureName == culture, $"The words are not {culture}.");
                    foreach (var stage in Enum.GetValues<ProviderUpdateStage>().Except([ProviderUpdateStage.None])) {
                        await MoveTo(view, stage);
                        var title = view.UpdateNotice.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Classes.Contains("update-title"));
                        if (title.TextLayout.TextLines.Any(x => x.HasCollapsed) || title.TextLayout.Height > title.Bounds.Height + 0.5)
                            cut.Add($"{culture}: {title.Text} ({title.TextLayout.TextLines.Count} lines, {title.TextLayout.Height:0.#} in {title.Bounds.Height:0.#}, {(title.TextLayout.TextLines.Any(x => x.HasCollapsed) ? "cut" : "whole")})");
                    }
                }

                Assert.IsEmpty(cut, string.Join(" | ", cut));
            }
            finally {
                app.UserSettings.CultureCode = "en";
                await view.ViewModel.ReloadInfo(CancellationToken.None);
                await SettleUntil(() => Strings.Current.CultureName == "en", "The words are not English again.");
            }
        });
    }

    // an app with a newer version out, which it downloads and installs itself unless the test needs the links
    private VpnHoodApp CreateUpdatableApp(Version? deprecatedVersion = null, bool hasUpdater = true, Uri? googlePlayUrl = null,
        Version? newVersion = null)
    {
        SetRelease(newVersion ?? NewerVersion, deprecatedVersion, googlePlayUrl);
        return CreateApp(options => options.UpdaterOptions = new AppUpdaterOptions {
            UpdateInfoUrl = TestHelper.WebServer.LocalEps.HttpUrl1,
            UpdaterProvider = hasUpdater ? _updater : null
        });
    }

    private void SetRelease(Version version, Version? deprecatedVersion = null, Uri? googlePlayUrl = null)
    {
        TestHelper.WebServer.FileContent1 = JsonSerializer.Serialize(new PublishInfo {
            Version = version,
            UpdateInfoUrl = TestHelper.WebServer.LocalEps.HttpUrl1,
            PackageUrl = new Uri("https://localhost/package.msi"),
            GooglePlayUrl = googlePlayUrl,
            InstallationPageUrl = new Uri("https://localhost/page.html"),
            DeprecatedVersion = deprecatedVersion ?? new Version(1, 0, 0),
            ReleaseDate = DateTime.UtcNow.AddDays(-30)
        });
    }

    private async Task<MainView> StartWithUpdate()
    {
        var view = await StartUi();
        await view.ViewModel.CheckForUpdate(TestCt);
        await view.ViewModel.ReloadInfo(TestCt);
        await SettleUntil(() => view.UpdateNotice.IsVisible, "The line does not show.");
        return view;
    }

    private async Task MoveTo(MainView view, ProviderUpdateStage stage)
    {
        _updater.Stage = stage;
        await view.ViewModel.ReloadInfo(TestCt);
        Settle();
    }

    private static void AssertTitle(MainView view, string title, bool hasAction)
    {
        Assert.AreEqual(title, view.UpdateNotice.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Classes.Contains("update-title")).Text);
        Assert.AreEqual(hasAction, Find<Button>(view.UpdateNotice, "ActionButton").IsVisible);
    }

    // The line covers all of the header, its menu's button is the header's, and no button of the page is under the bars
    private static void AssertPlaced(MainView view, string screen)
    {
        var header = view.GetVisualDescendants().OfType<HomeHeader>().Single();
        var headerPlace = PlaceOf(view, header);
        var bar = PlaceOf(view, view.UpdateNotice);
        Assert.IsTrue(bar.Contains(headerPlace), $"{screen}: the line does not cover the header.");
        Assert.IsFalse(header.IsEffectivelyEnabled, $"{screen}: the covered header takes input.");
        Assert.AreEqual(headerPlace.X, PlaceOf(view, Find<Button>(view.UpdateNotice, "MenuButton")).X, 1, $"{screen}: the menu's button moved.");

        var bars = new List<Rect> { bar };
        if (view.SystemProxyBar.IsVisible) {
            bars.Add(PlaceOf(view, view.SystemProxyBar));
            Assert.AreEqual(bar.Bottom, bars[1].Top, 1, $"{screen}: the notice bar is not under the line.");
        }

        foreach (var button in ((HomePage)view.CurrentPage).GetVisualDescendants().OfType<Button>()
                     .Where(x => x.IsEffectivelyVisible && x.Bounds.Width > 0 && !header.IsVisualAncestorOf(x)))
            Assert.IsFalse(bars.Any(x => x.Deflate(0.5).Intersects(PlaceOf(view, button).Deflate(0.5))), $"{screen}: a bar lies over {button.Name}.");

        // the line's own parts are apart, and in the window
        var parts = view.UpdateNotice.GetVisualDescendants().OfType<Button>().Where(x => x.IsEffectivelyVisible).Select(x => PlaceOf(view, x)).ToArray();
        Assert.IsTrue(parts.All(x => bar.Inflate(0.5).Contains(x)), $"{screen}: a button is beyond the line.");
        for (var i = 1; i < parts.Length; i++)
            Assert.IsFalse(parts[i - 1].Deflate(0.5).Intersects(parts[i].Deflate(0.5)), $"{screen}: two buttons of the line meet.");
    }

    private static Rect PlaceOf(MainView view, Visual control)
    {
        return new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(view) ?? default);
    }

    private static UpdateDialog FindDialog(MainView view)
    {
        return view.GetVisualDescendants().OfType<UpdateDialog>().Single();
    }

    private static T Find<T>(Visual root, string name) where T : Control
    {
        return root.GetVisualDescendants().OfType<T>().Single(x => x.Name == name);
    }

    private static void Press(Visual root, string name)
    {
        var button = Find<Button>(root, name);
        Assert.IsTrue(button is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }, $"{name} cannot be pressed.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle();
    }
}
