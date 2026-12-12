using VpnHood.AppLogic.App.Android.Activities;

namespace VpnHood.AppLogic.Test.Tests;

// The Android film's plays (AssetVideoPlays, AssetVideoActivity). A play was its activity result's request code, the
// play's count in 256 codes: a late result of an old play ended the play 256 later, and a code of a head's own ended
// one at once. Its result went to the activity that started it, whose instance a foldable's change made again, so the
// play waited for the connect's timeout. The screen now ends its own play, by an id no other play has, and only while
// it holds the play.
[TestClass]
public class AssetVideoPlaysTest
{
    [TestMethod]
    public async Task A_late_word_of_an_ended_play_cannot_end_the_current_one()
    {
        var plays = new AssetVideoPlays<object, string>();
        var oldResult = new TaskCompletionSource<string>();
        var oldPlayId = plays.Begin(oldResult);
        var oldScreen = new object();
        Assert.IsTrue(plays.Attach(oldPlayId, oldScreen));
        plays.Abandon(oldPlayId);

        var result = new TaskCompletionSource<string>();
        var playId = plays.Begin(result);
        var screen = new object();
        Assert.IsTrue(plays.Attach(playId, screen));
        Assert.IsFalse(plays.Complete(oldPlayId, oldScreen, "late"));
        Assert.IsFalse(plays.Complete(playId, oldScreen, "late"), "another play's screen ended this one");
        Assert.IsFalse(result.Task.IsCompleted);

        Assert.IsTrue(plays.Complete(playId, screen, "current"));
        Assert.AreEqual("current", await result.Task);
        Assert.IsFalse(oldResult.Task.IsCompleted);
    }

    // Android brings a film back with its intent after the process ended: the new process's plays are its own
    [TestMethod]
    public void A_screen_brought_back_in_a_new_process_finds_no_play()
    {
        var endedProcess = new AssetVideoPlays<object, string>();
        var oldPlayId = endedProcess.Begin(new TaskCompletionSource<string>());

        var plays = new AssetVideoPlays<object, string>();
        var result = new TaskCompletionSource<string>();
        var playId = plays.Begin(result);
        Assert.IsTrue(plays.Attach(playId, new object()));

        var broughtBack = new object();
        Assert.IsFalse(plays.Attach(oldPlayId, broughtBack));
        Assert.IsFalse(plays.Complete(oldPlayId, broughtBack, "left"), "the screen's destroy after its close");
        Assert.IsFalse(plays.Complete(playId, broughtBack, "left"));
        Assert.IsFalse(result.Task.IsCompleted);
    }

    [TestMethod]
    public async Task A_screen_made_again_takes_its_play_over()
    {
        var plays = new AssetVideoPlays<object, string>();
        var result = new TaskCompletionSource<string>();
        var playId = plays.Begin(result);
        var screen = new object();
        var screenMadeAgain = new object();

        Assert.IsTrue(plays.Attach(playId, screen));
        plays.Detach(playId, screen);
        Assert.IsTrue(plays.Attach(playId, screenMadeAgain));
        Assert.IsFalse(result.Task.IsCompleted, "the change ended the play");

        // the old screen's late words leave the play to the new one
        plays.Detach(playId, screen);
        Assert.IsFalse(plays.Complete(playId, screen, "left"));
        Assert.IsTrue(plays.Complete(playId, screenMadeAgain, "closed"));
        Assert.AreEqual("closed", await result.Task);
    }

    [TestMethod]
    public void A_screen_that_comes_after_its_play_was_canceled_finds_no_play()
    {
        var plays = new AssetVideoPlays<object, string>();
        var playId = plays.Begin(new TaskCompletionSource<string>());

        Assert.IsNull(plays.Abandon(playId), "no screen yet");
        Assert.IsFalse(plays.Attach(playId, new object()));
        Assert.IsFalse(plays.Attach(Guid.Empty, new object()), "an intent with no play");
    }

    [TestMethod]
    public async Task A_play_ends_once()
    {
        var plays = new AssetVideoPlays<object, string>();
        var result = new TaskCompletionSource<string>();
        var playId = plays.Begin(result);
        var screen = new object();
        plays.Attach(playId, screen);

        Assert.IsTrue(plays.Complete(playId, screen, "closed"));
        Assert.IsFalse(plays.Complete(playId, screen, "left"), "the screen's destroy after its own answer");
        Assert.IsFalse(plays.Fail(playId, screen, new InvalidOperationException()));
        Assert.IsNull(plays.Abandon(playId), "an ended play's screen is no longer the caller's to close");
        Assert.AreEqual("closed", await result.Task);
    }
}
