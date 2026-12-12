using VpnHood.AppHosting.Avalonia.Desktop;

namespace VpnHood.AppUi.Test.Tests;

// The desktop window hidden while the app's VPN is up, whose poll ends the run once the VPN is down
// (AvaloniaWindowHides, AvaloniaDesktopHost). The hide read the shows asked for after the window had hidden, and the
// poll ended the run after its last look without a check, so a show asked for in either gap, posted to the window but
// not yet on it, was lost with the run.
[TestClass]
public class AvaloniaWindowHidesTest
{
    // asked for between the hide and the poll's first look, on its way to the window or on it already
    [TestMethod]
    public void A_show_asked_for_after_the_hide_keeps_the_run()
    {
        var hides = new AvaloniaWindowHides();
        var hide = hides.Hide();
        Assert.IsTrue(hides.BeginShow());

        Assert.IsFalse(hides.IsHidden(hide));
        Assert.IsFalse(hides.TryEnd(hide), "a show on its way");
        hides.EndShow();
        Assert.IsFalse(hides.TryEnd(hide), "a show done");
    }

    // asked for between the poll's last look and its end, as after a state read that failed
    [TestMethod]
    public void A_show_asked_for_after_the_polls_last_look_keeps_the_run()
    {
        var hides = new AvaloniaWindowHides();
        var hide = hides.Hide();
        Assert.IsTrue(hides.IsHidden(hide), "the poll's last look");

        Assert.IsTrue(hides.BeginShow());
        Assert.IsFalse(hides.TryEnd(hide));
    }

    // asked for before the close, and posted to the window, which the close's hide then hid
    [TestMethod]
    public void A_show_on_its_way_as_the_window_hides_keeps_the_run()
    {
        var hides = new AvaloniaWindowHides();
        Assert.IsTrue(hides.BeginShow());
        var hide = hides.Hide();

        Assert.IsFalse(hides.TryEnd(hide));
    }

    [TestMethod]
    public void The_poll_of_an_older_hide_cannot_end_the_run_of_a_newer_one()
    {
        var hides = new AvaloniaWindowHides();
        var olderHide = hides.Hide();
        hides.BeginShow();
        hides.EndShow();
        var newerHide = hides.Hide();

        Assert.IsFalse(hides.TryEnd(olderHide));
        Assert.IsTrue(hides.TryEnd(newerHide));
    }

    [TestMethod]
    public void A_run_that_is_ending_shows_nothing_more()
    {
        var hides = new AvaloniaWindowHides();
        var hide = hides.Hide();

        Assert.IsTrue(hides.TryEnd(hide));
        Assert.IsFalse(hides.BeginShow());
        Assert.IsFalse(hides.IsHidden(hide), "a poll after the end");
    }
}
