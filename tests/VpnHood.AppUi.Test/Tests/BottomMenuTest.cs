using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using VpnHood.AppLogic.Test;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Styles;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Test.Providers;

namespace VpnHood.AppUi.Test.Tests;

// The bar at the foot of the app, in a look whose menu is there: its pages stand in each other's place right above the home, so
// Back leads home from any of them, and a page that one of them opens is a page as ever.
[TestClass]
public class BottomMenuTest : UiTestBase
{
    private const string BottomLook = """{ "basedOn": "blue", "tones": {}, "home": "cards", "menu": "bottom" }""";

    [TestCleanup]
    public Task RestoreLook()
    {
        // the UI is one for the process, and so is its look
        return AppTheme.PrepareAsync(new TextAssetProvider("", ""), uiTheme: null, CancellationToken.None);
    }

    [TestMethod]
    public Task Back_leads_home_from_each_of_its_pages()
    {
        return RunUi(async () => {
            var view = await StartWithServers();
            AssertTab(view, view.Tabs.HomeTab);

            Press(view, view.Tabs.SettingsTab);
            Assert.IsInstanceOfType<SettingsView>(view.CurrentPage);
            AssertTab(view, view.Tabs.SettingsTab);

            Press(view, view.Tabs.ServersTab);
            Assert.IsInstanceOfType<LocationsView>(view.CurrentPage);
            AssertTab(view, view.Tabs.ServersTab);

            Assert.IsTrue(view.GoBack());
            Settle();
            AssertTab(view, view.Tabs.HomeTab);
            Assert.IsFalse(view.GoBack(), "Back on the home page is the host's.");

            Press(view, view.Tabs.MenuTabButton);
            Assert.IsInstanceOfType<MenuView>(view.CurrentPage);
            Press(view, view.Tabs.HomeTab);
            AssertTab(view, view.Tabs.HomeTab);
        });
    }

    [TestMethod]
    public Task A_page_opened_from_one_of_its_pages_has_no_bar_and_leads_back_there()
    {
        return RunUi(async () => {
            var view = await StartWithServers();
            Press(view, view.Tabs.MenuTabButton);
            var menu = view.CurrentPage;
            view.OpenFromMenu(new CreditsView(view));
            Settle();

            Assert.IsInstanceOfType<CreditsView>(view.CurrentPage);
            Assert.IsFalse(view.Tabs.IsVisible, "The bar is under a page that it doesn't lead to.");
            Assert.AreEqual(0, ((CreditsView)view.CurrentPage).Padding.Bottom, "The page keeps clear of a bar that isn't there.");
            Assert.IsTrue(IsBackVisible(view), "The page has no way back.");

            Assert.IsTrue(view.GoBack());
            Settle();
            Assert.AreSame(menu, view.CurrentPage);
            AssertTab(view, view.Tabs.MenuTabButton);
        });
    }

    // the same page has its way back where the drawer leads to it
    [TestMethod]
    public Task A_look_with_the_drawer_has_no_bar()
    {
        return RunUi(async () => {
            CreateApp();
            var view = await StartUi();
            Assert.IsFalse(view.Tabs.IsVisible);
            Assert.IsTrue(view.ViewModel.HasDrawer);

            view.OpenDrawer();
            view.OpenFromMenu(new SettingsView(view));
            Settle();
            Assert.IsInstanceOfType<SettingsView>(view.CurrentPage);
            Assert.IsFalse(view.Tabs.IsVisible);
            Assert.IsTrue(IsBackVisible(view), "The page has no way back.");
        });
    }

    // with a server to choose from: without one its page says why instead of opening
    private async Task<MainView> StartWithServers()
    {
        var app = CreateApp(appOptions => appOptions.IsAddAccessKeySupported = true);
        app.VpnProfileService.ImportAccessKey(TestAppHelper.CreateOfflineToken().ToAccessKey());
        return await StartUi(ownLook: BottomLook);
    }

    // The bar is there with the page's own tab lit, the page keeps clear of it, and it alone is the way.
    private static void AssertTab(MainView view, Button tab)
    {
        Assert.IsTrue(view.Tabs.IsVisible, "The bar isn't there.");
        var selected = view.Tabs.GetLogicalDescendants().OfType<Button>().Where(x => x.Classes.Contains("selected")).ToArray();
        Assert.HasCount(1, selected);
        Assert.AreSame(tab, selected[0]);

        var page = view.CurrentPage as UserControl ?? throw new InvalidOperationException("The page is no control.");
        Assert.AreEqual(BottomMenu.TabsHeight, page.Padding.Bottom);
        Assert.IsFalse(IsBackVisible(view), "The page has a way back beside the bar.");
        Assert.IsFalse(view.ViewModel.HasDrawer, "The home has a button for the drawer too.");
    }

    private static bool IsBackVisible(MainView view)
    {
        return ((Control)view.CurrentPage).GetLogicalDescendants().OfType<PageHeader>().Any(x => x.IsBackVisible);
    }

    // with a mouse, where it stands: nothing else may lie over it
    private static void Press(MainView view, Button button)
    {
        var window = TopLevel.GetTopLevel(view) as Window ?? throw new InvalidOperationException("The view is in no window.");
        var center = button.TranslatePoint(new Rect(button.Bounds.Size).Center, window) ??
                     throw new InvalidOperationException("The button is in no window.");

        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Settle();
    }
}
