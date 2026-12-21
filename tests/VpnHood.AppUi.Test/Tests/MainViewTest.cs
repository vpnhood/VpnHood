using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Test;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.AppUi.Avalonia.Classic;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppUi.Common;
using VpnHood.AppUi.Test.Pages;
using VpnHood.AppUi.Test.Providers;
using VpnHood.Net.Toolkit.Exceptions;

namespace VpnHood.AppUi.Test.Tests;

// A page that holds its leave (ILeaveGuard) is asked once for a Back, however many come while it answers, and goes
// only while it is still on top.
[TestClass]
public class MainViewTest : UiTestBase
{
    // A view's clock ran on after the view left its window, as at an Android activity's destroy, and its model kept
    // the view, and the activity with it, alive through the clock's tick: the clock runs only while the view is in a
    // window, and runs again once the view is back
    [TestMethod]
    public Task Detached_view_stops_polling_and_reattaching_resumes_once()
    {
        return RunUi(async () => {
            CreateApp();
            var view = await StartUi();
            Assert.IsTrue(view.ViewModel.IsPolling);

            var window = TopLevel.GetTopLevel(view) as Window ??
                         throw new InvalidOperationException("The view is in no window.");

            window.Content = null;
            Settle();
            Assert.IsFalse(view.ViewModel.IsPolling, "The clock ran on with its view out of the window.");

            window.Content = view;
            Settle();
            Assert.IsTrue(view.ViewModel.IsPolling, "The clock did not run again with its view back.");
        });
    }

    // The clock was made running, as the overload with the callback starts it, so a view never in a window read the
    // app's state each second, and the clock kept the view alive: it starts as the view enters a window
    [TestMethod]
    public Task A_view_never_in_a_window_never_reads_the_state()
    {
        return RunUi(async () => {
            CreateApp();
            await StartUi();
            var view = new MainView();
            try {
                Assert.IsFalse(view.ViewModel.IsPolling, "The clock runs on a view in no window.");
            }
            finally {
                view.ViewModel.Dispose();
            }
        });
    }

    // A window opened from the tray showed the state of the app's start until the clock's first beat, a second later,
    // and a press meanwhile acted on it: the view reads the state as it enters a window
    [TestMethod]
    public Task A_view_reads_the_state_as_it_enters_a_window()
    {
        return RunUi(async () => {
            var app = CreateApp();
            var appApi = CountingAppApi.Create(app.Api.App);
            var shownView = await StartUi(CountingAppApi.CreateApi(app.Api, appApi));
            shownView.ViewModel.StopPolling(); // its beats stay out of the count

            var view = new MainView();
            var window = new Window { Width = 480, Height = 900 };
            window.Show();
            Settle();
            try {
                var stateReads = appApi.GetStateCount;
                window.Content = view;
                Settle();
                Assert.AreEqual(stateReads + 1, appApi.GetStateCount, "The view entered its window with no read.");
            }
            finally {
                window.Close();
                view.ViewModel.Dispose();
            }
        });
    }

    // A key a launch brings to a tray-started desktop app before its window first shows found no view, as views joined
    // only as they entered a window: the UI made its view for that window, which takes the key, and shows it there
    [TestMethod]
    public Task A_key_the_launch_brings_before_the_window_shows_is_imported()
    {
        return RunUi(async () => {
            var app = CreateApp();
            app.UserSettings.IsLicenseAccepted = true;
            app.UserSettings.IsAnonymousTrackerPrompted = true;
            app.SettingsService.Save();
            await AvaloniaUiHosting.StartAsync<ClassicAvaloniaApp>(app.Api, app.UiAssetProvider, TestCt);

            // the view the host makes for its window, which is not shown yet; then the launch's key
            var ui = Application.Current as ClassicAvaloniaApp ??
                     throw new InvalidOperationException("The UI is not the classic one.");

            var view = CreateMainView(ui);
            var window = new Window { Width = 480, Height = 900 };
            try {
                var token = TestAppHelper.CreateOfflineToken();
                await ui.ImportAccessKey(token.ToAccessKey(), TestCt);
                Assert.IsTrue(app.VpnProfileService.List().Any(x => x.Token.TokenId == token.TokenId),
                    "The key the launch brought was not imported.");

                window.Content = view;
                window.Show();
                Settle();
            }
            finally {
                window.Close();
                view.ViewModel.Dispose();
            }
        });
    }

    // A view out of its window consumed the app's error at a late refresh, showing it nowhere, so the next view in a
    // window never had it: only a view in its window takes the error
    [TestMethod]
    public Task A_view_out_of_its_window_leaves_the_apps_error_to_the_next()
    {
        return RunUi(async () => {
            var app = CreateApp();
            var view = await StartUi();
            var window = TopLevel.GetTopLevel(view) as Window ??
                         throw new InvalidOperationException("The view is in no window.");

            window.Content = null;
            Settle();

            // the app records an error, as a connect that failed does; a late refresh reaches the view out of its
            // window
            await Assert.ThrowsAsync<NotExistsException>(() =>
                app.Connect(Guid.CreateVersion7(), cancellationToken: TestCt));

            Assert.IsNotNull(app.State.LastError, "The failed connect left no error.");
            await VhApp.ReloadState(TestCt);
            view.ViewModel.Refresh();
            Settle();
            Assert.IsNotNull(app.State.LastError, "The view out of its window took the app's error.");

            // the view back in its window shows it
            window.Content = view;
            await AssertEqualsWait(true, () => view.GetVisualDescendants().OfType<ErrorDialog>().Any(),
                "The view in its window did not show the error.");
        });
    }

    // A failure's words depend on the account, a subscription's or a code's, which the state no longer waits for: a
    // failure shown at a start, before the account's read came back, was worded for no account
    [TestMethod]
    public Task A_failure_waits_for_the_accounts_read_under_way()
    {
        return RunUi(async () => {
            var app = CreateApp(options => options.AccountProvider = new TestAccountProvider());
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var api = app.Api;
            var view = await StartUi(new VpnHoodApi(api.App, api.VpnProfiles,
                HeldReadAccountApi.Create(api.Account, release.Task), api.Billing, api.Intents, api.ProxyEndPoints,
                api.Starlink));

            // the app records an error, as a connect that failed does, while the account's read is under way
            await Assert.ThrowsAsync<NotExistsException>(() =>
                app.Connect(Guid.CreateVersion7(), cancellationToken: TestCt));

            await VhApp.ReloadState(TestCt);
            view.ViewModel.Refresh();
            Settle();
            Assert.IsTrue(VhApp.IsAccountReloading, "No read of the account is under way.");
            Assert.IsFalse(view.GetVisualDescendants().OfType<ErrorDialog>().Any(),
                "The failure was shown before the account came.");

            release.SetResult();
            await AssertEqualsWait(false, () => {
                Settle();
                return VhApp.IsAccountReloading;
            });

            view.ViewModel.Refresh();
            await AssertEqualsWait(true, () => view.GetVisualDescendants().OfType<ErrorDialog>().Any(),
                "The failure was not shown once the account came.");
        });
    }

    // the view a host makes for its window, as the UI makes it (VpnHoodAvaloniaAppBase.CreateMainView)
    private static MainView CreateMainView(ClassicAvaloniaApp ui)
    {
        var method = typeof(ClassicAvaloniaApp).GetMethod("CreateMainView",
                         BindingFlags.Instance | BindingFlags.NonPublic) ??
                     throw new InvalidOperationException("The UI makes no view.");

        return method.Invoke(ui, null) as MainView ??
               throw new InvalidOperationException("The view is not the main one.");
    }

    // a second Back during the ask asked again, and the two answers took the page under the guarded one too
    [TestMethod]
    public Task A_second_Back_while_a_page_answers_takes_only_that_page()
    {
        return RunUi(async () => {
            CreateApp();
            var host = await StartUi();
            var below = new TestPage();
            var guarded = new GuardedTestPage();
            host.Navigate(below);
            host.Navigate(guarded);

            host.GoBack();
            host.GoBack();
            guarded.Answer(true);
            Settle();

            Assert.AreEqual(1, guarded.AskCount, "A second Back asked the page again.");
            Assert.AreSame(below, host.CurrentPage);
        });
    }

    // an answer that came after the page had gone home by itself, as the internal ad's page does, took the home page
    [TestMethod]
    public Task A_page_that_went_home_while_it_answered_leaves_the_home_page()
    {
        return RunUi(async () => {
            CreateApp();
            var host = await StartUi();
            var guarded = new GuardedTestPage();
            host.Navigate(guarded);

            host.GoBack();
            host.GoHome();
            guarded.Answer(true);
            Settle();

            Assert.IsInstanceOfType<HomeView>(host.CurrentPage);
        });
    }

    // the answer of a page that went home, after another page was opened, took that page
    [TestMethod]
    public Task A_page_that_went_home_while_it_answered_leaves_the_page_opened_since()
    {
        return RunUi(async () => {
            CreateApp();
            var host = await StartUi();
            var guarded = new GuardedTestPage();
            var opened = new TestPage();
            host.Navigate(guarded);

            host.GoBack();
            host.GoHome();
            host.Navigate(opened);
            guarded.Answer(true);
            Settle();

            Assert.AreSame(opened, host.CurrentPage);
        });
    }

    // a page that went home while it answered held the Back of a guarded page opened since, which was not asked
    [TestMethod]
    public Task A_page_opened_since_another_went_home_while_it_answered_is_asked_for_its_own_Back()
    {
        return RunUi(async () => {
            CreateApp();
            var host = await StartUi();
            var gone = new GuardedTestPage();
            var opened = new GuardedTestPage();
            host.Navigate(gone);

            host.GoBack();
            host.GoHome();
            host.Navigate(opened);
            host.GoBack();
            Assert.AreEqual(1, opened.AskCount, "The Back of the page opened since was not asked.");

            // the gone page's answer ends its ask alone: a Back now still waits for the opened page's answer
            gone.Answer(true);
            Settle();
            host.GoBack();
            Assert.AreEqual(1, opened.AskCount, "The opened page was asked again before it answered.");

            opened.Answer(true);
            Settle();
            Assert.IsInstanceOfType<HomeView>(host.CurrentPage);
        });
    }

    // a page still answering under a guarded page opened above it was asked again, once that page had gone
    [TestMethod]
    public Task A_page_still_answering_under_another_is_not_asked_again()
    {
        return RunUi(async () => {
            CreateApp();
            var host = await StartUi();
            var below = new GuardedTestPage();
            var above = new GuardedTestPage();
            host.Navigate(below);

            host.GoBack();
            host.Navigate(above);
            host.GoBack();
            above.Answer(true);
            Settle();
            Assert.AreSame(below, host.CurrentPage);

            host.GoBack();
            Assert.AreEqual(1, below.AskCount, "The page still answering was asked again.");

            below.Answer(true);
            Settle();
            Assert.IsInstanceOfType<HomeView>(host.CurrentPage);
        });
    }
}
