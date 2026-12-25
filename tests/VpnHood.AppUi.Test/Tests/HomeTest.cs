using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.App.Utils;
using VpnHood.AppLogic.Test;
using VpnHood.AppUi.Avalonia.Classic;
using VpnHood.AppUi.Avalonia.Classic.Styles;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Avalonia.Classic.Views.Homes;
using VpnHood.AppUi.Common;
using VpnHood.AppUi.Test.Providers;
using VpnHood.Test;

namespace VpnHood.AppUi.Test.Tests;

// The homes a product's look can have, each with its settings as rows, as buttons or in a drawer: whatever the home, its button
// connects, and its settings are within reach.
[TestClass]
public class HomeTest : UiTestBase
{
    [TestCleanup]
    public Task RestoreLook()
    {
        // the UI is one for the process, and so is its look
        return AppTheme.PrepareAsync(new TextAssetProvider("", ""), uiTheme: null, CancellationToken.None);
    }

    [TestMethod]
    [DataRow("classic", typeof(HomeView))]
    [DataRow("map", typeof(MapHomeView))]
    [DataRow("globe", typeof(GlobeHomeView))]
    [DataRow("switch", typeof(SwitchHomeView))]
    [DataRow("cards", typeof(CardsHomeView))]
    public Task The_homes_button_connects_and_disconnects(string home, Type pageType)
    {
        return RunUi(async () => {
            using var accessManager = await TestHelper.CreateAccessManager();
            await using var server = await TestHelper.CreateServer(accessManager);
            var app = CreateApp();
            var vpnProfile = app.VpnProfileService.ImportAccessKey((await TestHelper.CreateAccessToken(server)).ToAccessKey());
            app.UserSettings.VpnProfileId = vpnProfile.VpnProfileId;

            var view = await StartUi(ownLook: CreateLook(home));
            Assert.IsInstanceOfType(view.CurrentPage, pageType);
            Assert.IsTrue(Find(view, "ConnectButton").IsFocused, "The input does not start on the button that connects.");

            Press(view, "ConnectButton");
            await SettleUntil(() => IsInState(view, AppConnectionState.Connected), "The button did not connect.");

            // a second press within a second of the first is no press of its own (MainViewModel.ToggleConnect)
            await Task.Delay(1000, TestCt);
            Press(view, "ConnectButton");
            await SettleUntil(() => IsInState(view, AppConnectionState.None), "The button did not disconnect.");
        });
    }

    [TestMethod]
    [DataRow("classic", 480)]
    [DataRow("classic", 900)]
    [DataRow("map", 480)]
    [DataRow("map", 900)]
    [DataRow("globe", 480)]
    [DataRow("globe", 900)]
    [DataRow("switch", 480)]
    [DataRow("switch", 900)]
    [DataRow("cards", 480)]
    [DataRow("cards", 900)]
    public Task The_settings_are_within_reach_however_they_are_shown(string home, int width)
    {
        return RunUi(async () => {
            CreateApp();
            foreach (var settings in new[] { "rows", "buttons", "drawer" }) {
                var view = await StartUi(ownLook: CreateLook(home, settings));
                GetWindow(view).Width = width;
                Settle();

                // the page draws no setting twice, and the drawer keeps all but the first
                var isInDrawer = settings == "drawer";
                Assert.IsTrue(Find(view, "ServersButton").IsEffectivelyEnabled);
                Assert.HasCount(isInDrawer ? 0 : 1, FindAll(view, "ProtocolButton"));
                if (isInDrawer)
                    await OpenDrawer(view);

                Press(view, "ProtocolButton");
                Assert.IsInstanceOfType<ProtocolsView>(view.CurrentPage, $"{home}, {settings}");
                await AssertNoDrawer(view);

                view.GoBack();
                Settle();
                Assert.IsInstanceOfType<HomePage>(view.CurrentPage);
                GetWindow(view).Close();
                view.ViewModel.Dispose();
            }
        });
    }

    // The classic home's button lay under the first row on a small phone with the bar at its foot, and was cut in a low window.
    [TestMethod]
    [DataRow("classic")]
    [DataRow("map")]
    [DataRow("globe")]
    [DataRow("switch")]
    [DataRow("cards")]
    public Task Nothing_lies_over_the_rest_on_a_small_screen(string home)
    {
        return RunUi(async () => {
            CreateApp();
            foreach (var settings in new[] { "rows", "buttons", "drawer" }) {
                var view = await StartUi(ownLook: CreateLook(home, settings, "bottom"));
                foreach (var size in new[] { new Size(360, 568), new Size(640, 400), new Size(400, 800), new Size(1000, 600) }) {
                    GetWindow(view).Width = size.Width;
                    GetWindow(view).Height = size.Height;
                    Settle();
                    AssertApart(view, $"{home}, {settings}, {size}");
                }

                GetWindow(view).Close();
                view.ViewModel.Dispose();
            }
        });
    }

    // A notice bar lay over the badges and Go Premium. It has a row of its own under the header, and the page makes the room
    [TestMethod]
    [DataRow("classic")]
    [DataRow("map")]
    [DataRow("globe")]
    [DataRow("switch")]
    [DataRow("cards")]
    public Task A_notice_bar_lies_over_nothing_on_the_home(string home)
    {
        return RunUi(async () => {
            AvaloniaUiHosting.HasSystemProxy = () => true;
            try {
                using var accessManager = await TestHelper.CreateAccessManager();
                await using var server = await TestHelper.CreateServer(accessManager);
                var app = CreateApp();
                var token = await TestHelper.CreateAccessToken(server);
                await app.Connect(app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId, TestCt);

                var view = await StartUi(ownLook: CreateLook(home));
                var bar = view.FindControl<Border>("SystemProxyBar") ?? throw new InvalidOperationException("The view has no bar.");
                await SettleUntil(() => bar.IsVisible && view.ViewModel.HasBadges, "The bar or the badges do not show.");
                foreach (var size in new[] { new Size(360, 568), new Size(640, 400), new Size(400, 800), new Size(1000, 600) }) {
                    GetWindow(view).Width = size.Width;
                    GetWindow(view).Height = size.Height;
                    Settle();
                    AssertApart(view, $"{home}, {size}");
                    AssertUnderHeader(view, bar, $"{home}, {size}");
                }

                // closed, the page takes the room back
                var header = view.GetVisualDescendants().OfType<HomeHeader>().Single();
                view.ViewModel.CloseSystemProxyNotice();
                await view.ViewModel.ReloadInfo(TestCt);
                Settle();
                Assert.IsFalse(bar.IsVisible);
                Assert.IsNull(header.RenderTransform);
                Assert.AreEqual(0, ((HomePage)view.CurrentPage).Padding.Top);
            }
            finally {
                AvaloniaUiHosting.HasSystemProxy = null;
            }
        });
    }

    // The first card lay over the second badge on a small phone, and the speeds were a large empty box without a connection
    [TestMethod]
    [DataRow("rows")]
    [DataRow("buttons")]
    [DataRow("drawer")]
    public Task The_cards_lie_over_no_badge_and_stay_as_the_speeds_come(string settings)
    {
        return RunUi(async () => {
            using var accessManager = await TestHelper.CreateAccessManager();
            await using var server = await TestHelper.CreateServer(accessManager);
            var app = CreateApp();
            var vpnProfile = app.VpnProfileService.ImportAccessKey((await TestHelper.CreateAccessToken(server)).ToAccessKey());
            app.UserSettings.VpnProfileId = vpnProfile.VpnProfileId;
            var view = await StartUi(ownLook: CreateLook("cards", settings));
            var speeds = Find(view, "StatisticsButton");
            var sizes = new[] { new Size(320, 480), new Size(360, 640), new Size(640, 400), new Size(400, 800), new Size(1000, 600) };

            var before = new List<Rect>();
            Assert.AreEqual(0, speeds.Opacity, "The speeds show without a connection.");
            foreach (var size in sizes) {
                Resize(view, size);
                before.Add(PlaceOf(view, Find(view, "ConnectButton")));
            }

            await app.Connect(vpnProfile.VpnProfileId, TestCt);
            await SettleUntil(() => IsInState(view, AppConnectionState.Connected), "The app did not connect.");
            Assert.AreEqual(1, speeds.Opacity);
            for (var i = 0; i < sizes.Length; i++) {
                Resize(view, sizes[i]);
                Assert.AreEqual(before[i], PlaceOf(view, Find(view, "ConnectButton")), $"{settings}, {sizes[i]}: the button moved.");
            }

            // as many as there are features that have one
            var badges = view.GetVisualDescendants().OfType<HomeStatus>().Single().GetVisualDescendants().OfType<ItemsControl>().Single();
            badges.ItemsSource = Enumerable.Range(0, 4).Select(x => new FeatureBadge(Mdi.Dns, null, $"Badge {x}", FeaturePage.Dns)).ToArray();
            badges.IsVisible = true;
            foreach (var size in sizes) {
                Resize(view, size);
                AssertApart(view, $"{settings}, {size}");
                var card = view.GetVisualDescendants().OfType<Border>().Single(x => x.Classes.Contains("home-tile"));
                var badgePlaces = view.GetVisualDescendants().OfType<Button>().Where(x => x.Classes.Contains("badge")).Select(x => PlaceOf(view, x)).ToArray();
                Assert.HasCount(4, badgePlaces);
                Assert.IsFalse(badgePlaces.Any(x => x.Deflate(0.5).Intersects(PlaceOf(view, card))), $"{settings}, {size}: a card lies over a badge.");
            }
        });
    }

    // "Disconnected" was cut in two on the smallest phones
    [TestMethod]
    [DataRow(320)]
    [DataRow(360)]
    public Task The_cards_break_no_word_of_the_state(int width)
    {
        return RunUi(async () => {
            var app = CreateApp();
            var view = await StartUi(ownLook: CreateLook("cards"));
            Resize(view, new Size(width, 640));
            var block = view.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Classes.Contains("home-state"));
            try {
                var broken = new List<string>();
                foreach (var culture in ClassicAvaloniaApp.AvailableCultures) {
                    app.UserSettings.CultureCode = culture;
                    await view.ViewModel.ReloadInfo(TestCt);
                    await SettleUntil(() => Strings.Current.CultureName == culture, $"The words are not {culture}.");
                    foreach (var text in Enum.GetValues<AppConnectionState>().Select(Strings.Current.ConnectionStateText).Distinct()) {
                        block.Text = text;
                        Settle();

                        // Chinese has no spaces, and breaks anywhere
                        var ends = block.TextLayout.TextLines.SkipLast(1).Select(x => x.FirstTextSourceIndex + x.Length);
                        if (culture != "zh" && ends.Any(x => !char.IsWhiteSpace(text[x - 1]) && text[x - 1] != '-'))
                            broken.Add($"{culture}: {text}");
                    }
                }

                Assert.IsEmpty(broken, string.Join(" | ", broken));
            }
            finally {
                app.UserSettings.CultureCode = "en";
                await view.ViewModel.ReloadInfo(CancellationToken.None);
                await SettleUntil(() => Strings.Current.CultureName == "en", "The words are not English again.");
            }
        });
    }

    [TestMethod]
    public Task The_drawer_closes_as_the_menus_does()
    {
        return RunUi(async () => {
            CreateApp();
            var view = await StartUi(ownLook: CreateLook("map", "drawer"));
            var handle = Find(view, "DrawerButton");
            handle.Focus();

            // Back takes the drawer, and nothing else, and the input is where it was
            await OpenDrawer(view);
            Assert.IsTrue(FindDrawer(view)?.IsKeyboardFocusWithin, "The input is not in the drawer.");
            Assert.IsTrue(view.GoBack());
            await AssertNoDrawer(view);
            Assert.IsInstanceOfType<MapHomeView>(view.CurrentPage);
            Assert.IsTrue(handle.IsFocused, "The input did not come back to the page.");
            Assert.IsFalse(view.GoBack(), "Back on the home page is the host's.");

            // a press beside it
            await OpenDrawer(view);
            GetWindow(view).MouseDown(new Point(240, 40), MouseButton.Left);
            GetWindow(view).MouseUp(new Point(240, 40), MouseButton.Left);
            await AssertNoDrawer(view);

            // its own handle
            await OpenDrawer(view);
            Press(view, "DrawerButton");
            await AssertNoDrawer(view);
        });
    }

    [TestMethod]
    public Task A_finger_pulls_the_drawer_up_and_takes_it_down()
    {
        return RunUi(async () => {
            CreateApp();
            var view = await StartUi(ownLook: CreateLook("classic", "drawer"));

            // up by the location, which is a button of its own: it is not pressed
            var servers = CenterOf(view, Find(view, "ServersButton"));
            await Swipe(view, servers, servers - new Point(0, 90));
            await AssertDrawer(view);
            Assert.IsInstanceOfType<HomeView>(view.CurrentPage);

            // a little way down, it goes back up; half the way, it goes
            var place = CenterOf(view, Find(view, "ProtocolButton"));
            await Swipe(view, place, place + new Point(0, 40));
            await AssertDrawer(view);
            Assert.AreEqual(place, CenterOf(view, Find(view, "ProtocolButton")), "The drawer is not back in its place.");

            await Swipe(view, place, place + new Point(0, 160));
            await AssertNoDrawer(view);
            Assert.IsInstanceOfType<HomeView>(view.CurrentPage);
        });
    }

    // a remote has nothing to pull, and Settings hands the rest to a phone
    [TestMethod]
    [DataRow("rows")]
    [DataRow("buttons")]
    [DataRow("drawer")]
    public Task A_TV_has_every_setting_on_its_home(string settings)
    {
        return RunUi(async () => {
            var app = CreateApp();
            app.UserSettings.DebugData1 = DebugCommands.TvMode;
            var view = await StartUi(ownLook: CreateLook("switch", settings, "bottom"));
            GetWindow(view).Width = 960;
            GetWindow(view).Height = 540;
            Settle();

            Assert.HasCount(0, FindAll(view, "DrawerButton"));
            Assert.HasCount(1, FindAll(view, "ServersButton"));
            Assert.HasCount(1, FindAll(view, "ProtocolButton"));
            Assert.IsFalse(view.Tabs.IsVisible, "A TV has the bar at the foot.");

            Press(view, "PhoneButton");
            Assert.IsInstanceOfType<PairingView>(view.CurrentPage);
        });
    }

    // every button whole in the window, none over another, and the one that connects still large enough for a finger
    private static void AssertApart(MainView view, string screen)
    {
        var window = GetWindow(view);
        var buttons = view.GetVisualDescendants().OfType<Button>().Where(x => x.IsEffectivelyVisible && x.Bounds.Width > 0).ToArray();
        var places = buttons.Select(x => new Rect(x.Bounds.Size).TransformToAABB(x.TransformToVisual(window) ?? default)).ToArray();
        for (var i = 0; i < places.Length; i++) {
            var name = $"{screen}: {buttons[i].Name} at {places[i]}";
            Assert.IsTrue(new Rect(window.ClientSize).Inflate(0.5).Contains(places[i]), $"{name} is beyond the edge.");
            for (var j = i + 1; j < places.Length; j++)
                Assert.IsFalse(places[i].Deflate(0.5).Intersects(places[j].Deflate(0.5)), $"{name} lies over {buttons[j].Name} at {places[j]}.");
        }

        var connect = places[Array.FindIndex(buttons, x => x.Name == "ConnectButton")];
        Assert.IsGreaterThan(28, connect.Height, $"{screen}: the button that connects is too small.");
    }

    // the bar begins where the header ends, and no button of the page is under it
    private static void AssertUnderHeader(MainView view, Border bar, string screen)
    {
        var barPlace = PlaceOf(view, bar);
        var header = PlaceOf(view, view.GetVisualDescendants().OfType<HomeHeader>().Single());
        Assert.AreEqual(header.Bottom, barPlace.Top, 1, $"{screen}: the bar is not under the header.");
        Assert.IsGreaterThanOrEqualTo(0, header.Top, $"{screen}: the header is beyond the edge.");

        var page = (HomePage)view.CurrentPage;
        foreach (var button in page.GetVisualDescendants().OfType<Button>().Where(x => x.IsEffectivelyVisible && x.Bounds.Width > 0))
            Assert.IsFalse(PlaceOf(view, button).Deflate(0.5).Intersects(barPlace.Deflate(0.5)), $"{screen}: the bar lies over {button.Name}.");
    }

    private static void Resize(MainView view, Size size)
    {
        GetWindow(view).Width = size.Width;
        GetWindow(view).Height = size.Height;
        Settle();
    }

    private static Rect PlaceOf(MainView view, Visual control)
    {
        return new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(GetWindow(view)) ?? default);
    }

    private static string CreateLook(string home, string settings = "rows", string menu = "drawer")
    {
        return $$"""{ "basedOn": "blue", "tones": {}, "home": "{{home}}", "settings": "{{settings}}", "menu": "{{menu}}" }""";
    }

    // as the UI has it, whose clock reads the app
    private static bool IsInState(MainView view, AppConnectionState connectionState)
    {
        return VhApp.State.ConnectionState == connectionState && view.ViewModel.IsConnected == (connectionState == AppConnectionState.Connected);
    }

    private async Task OpenDrawer(MainView view)
    {
        Press(view, "DrawerButton");
        await AssertDrawer(view);
    }

    // open, and its slide over
    private Task AssertDrawer(MainView view)
    {
        return SettleUntil(() => FindDrawer(view) != null && view.DrawerScrim.Opacity >= 1, "The drawer is not open.");
    }

    private Task AssertNoDrawer(MainView view)
    {
        return SettleUntil(() => FindDrawer(view) == null, "The drawer is still there.");
    }

    private static SettingsDrawer? FindDrawer(MainView view)
    {
        return view.GetVisualDescendants().OfType<SettingsDrawer>().SingleOrDefault(x => x.IsEffectivelyVisible);
    }

    // with a mouse, where it stands: nothing else may lie over it
    private static void Press(MainView view, string name)
    {
        var center = CenterOf(view, Find(view, name));
        GetWindow(view).MouseDown(center, MouseButton.Left);
        GetWindow(view).MouseUp(center, MouseButton.Left);
        Settle();
    }

    // slowly, as a throw is judged by its speed
    private async Task Swipe(MainView view, Point start, Point end)
    {
        var window = GetWindow(view);
        var finger = window.TouchBegin(start);
        const int steps = 10;
        for (var i = 1; i <= steps; i++) {
            await Task.Delay(50, TestCt);
            window.TouchMove(finger, start + (end - start) * ((double)i / steps));
            Settle();
        }

        // held where it is, so it lets go at no speed
        for (var i = 0; i < 3; i++) {
            await Task.Delay(50, TestCt);
            window.TouchMove(finger, end);
        }

        window.TouchEnd(finger, end);
        Settle();
    }

    private static Button Find(MainView view, string name)
    {
        var buttons = FindAll(view, name);
        Assert.HasCount(1, buttons, $"The buttons with the name {name}.");
        return buttons[0];
    }

    // those that a person sees and reaches: of the open drawer alone, once it lies over the page
    private static IReadOnlyList<Button> FindAll(MainView view, string name)
    {
        Visual root = FindDrawer(view) is { } drawer ? drawer : view;
        return root.GetVisualDescendants().OfType<Button>().Where(x => x.Name == name && x.IsEffectivelyVisible).ToArray();
    }

    private static Point CenterOf(MainView view, Visual control)
    {
        return control.TranslatePoint(new Rect(control.Bounds.Size).Center, GetWindow(view)) ??
               throw new InvalidOperationException("The control is in no window.");
    }

    private static Window GetWindow(MainView view)
    {
        return TopLevel.GetTopLevel(view) as Window ?? throw new InvalidOperationException("The view is in no window.");
    }
}
