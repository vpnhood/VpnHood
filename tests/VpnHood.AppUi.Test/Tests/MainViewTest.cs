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
}
