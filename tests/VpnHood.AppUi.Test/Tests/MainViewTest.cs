using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Test.Pages;

namespace VpnHood.AppUi.Test.Tests;

// A page that holds its leave (ILeaveGuard) is asked once for a Back, however many come while it answers, and goes
// only while it is still on top.
[TestClass]
public class MainViewTest : UiTestBase
{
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
