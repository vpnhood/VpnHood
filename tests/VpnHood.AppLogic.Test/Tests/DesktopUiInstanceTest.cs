using VpnHood.AppLogic.Test.Daemon;
using VpnHood.AppHosting.Desktop.Window;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.Test.Tests;

// One window per person and session: of launches at the same moment - a sign-in's start and a
// person's click - one opens the window and the others bring it forward and end.
[TestClass]
public class DesktopUiInstanceTest
{
    public required TestContext TestContext { get; set; }
    private CancellationToken TestCt => TestContext.CancellationToken;

    [TestMethod]
    public async Task Launches_at_the_same_moment_open_one_window()
    {
        const int launchCount = 8;
        var paths = new TestDesktopPaths("VpnHoodTest-" + Guid.CreateVersion7().ToString("N"));
        var ui = new TestDesktopUi();
        var desktopSession = new TestDesktopSession();

        var claims = await Task.WhenAll(Enumerable.Range(0, launchCount)
            .Select(_ => Task.Run(() =>
                DesktopUiInstance.TryClaim(paths, desktopSession, ui, accessKey: null, isQuickLaunch: false, TestCt))));
        try {
            Assert.AreEqual(1, claims.Count(x => x != null));
            Assert.AreEqual(launchCount - 1, desktopSession.HandForegroundCount);
            await VhTestUtil.AssertEqualsWait(launchCount - 1, () => ui.BringToFrontCount, cancellationToken: TestCt);
        }
        finally {
            foreach (var claim in claims.OfType<DesktopUiInstance>())
                await claim.DisposeAsync();
        }

        // the window gone, the next launch opens one
        await using var next = await DesktopUiInstance.TryClaim(paths, desktopSession, ui, accessKey: null,
            isQuickLaunch: false, TestCt);
        Assert.IsNotNull(next);
    }

    // An access key's file opened while the window is open: the second launch hands the key to it, whose UI
    // imports it, and brings it forward.
    [TestMethod]
    public async Task A_second_launch_hands_its_access_key_to_the_open_window()
    {
        const string accessKey = "vh:test-access-key";
        var paths = new TestDesktopPaths("VpnHoodTest-" + Guid.CreateVersion7().ToString("N"));
        var ui = new TestDesktopUi();
        var desktopSession = new TestDesktopSession();

        await using var window = await DesktopUiInstance.TryClaim(paths, desktopSession, ui, accessKey: null,
            isQuickLaunch: false, TestCt);
        Assert.IsNotNull(window);
        Assert.IsNull(await DesktopUiInstance.TryClaim(paths, desktopSession, ui, accessKey, isQuickLaunch: false,
            TestCt));

        await VhTestUtil.AssertEqualsWait(1, () => ui.BringToFrontCount, cancellationToken: TestCt);
        CollectionAssert.AreEqual(new[] { accessKey }, ui.ImportedAccessKeys.ToArray());
        Assert.AreEqual(0, ui.QuickLaunchCount);
    }

    // The Store edition's Quick Launch entry while the window is open: the second launch has the open window
    // connect, and brings it forward.
    [TestMethod]
    public async Task A_second_launch_for_quick_launch_has_the_open_window_connect()
    {
        var paths = new TestDesktopPaths("VpnHoodTest-" + Guid.CreateVersion7().ToString("N"));
        var ui = new TestDesktopUi();
        var desktopSession = new TestDesktopSession();

        await using var window = await DesktopUiInstance.TryClaim(paths, desktopSession, ui, accessKey: null,
            isQuickLaunch: false, TestCt);
        Assert.IsNotNull(window);
        Assert.IsNull(await DesktopUiInstance.TryClaim(paths, desktopSession, ui, accessKey: null,
            isQuickLaunch: true, TestCt));

        await VhTestUtil.AssertEqualsWait(1, () => ui.BringToFrontCount, cancellationToken: TestCt);
        Assert.AreEqual(1, ui.QuickLaunchCount);
        Assert.AreEqual(0, ui.ImportedAccessKeys.Count);
    }

    // A person signed in at the console and over Remote Desktop has a window in each.
    [TestMethod]
    public async Task Each_session_of_a_person_has_a_window_of_its_own()
    {
        var paths = new TestDesktopPaths("VpnHoodTest-" + Guid.CreateVersion7().ToString("N"));

        await using var consoleWindow = await DesktopUiInstance.TryClaim(paths, new TestDesktopSession("1"),
            new TestDesktopUi(), accessKey: null, isQuickLaunch: false, TestCt);
        await using var remoteWindow = await DesktopUiInstance.TryClaim(paths, new TestDesktopSession("2"),
            new TestDesktopUi(), accessKey: null, isQuickLaunch: false, TestCt);
        Assert.IsNotNull(consoleWindow);
        Assert.IsNotNull(remoteWindow);
    }

    // Two apps whose executables share a name, as a Debug build and the installed release do when the head names its
    // executable by the package title alone: another app id, so each has a window and neither brings the other's forward.
    [TestMethod]
    public async Task Two_apps_with_one_executable_name_have_a_window_each()
    {
        var instanceName = "VpnHoodTest-" + Guid.CreateVersion7().ToString("N");
        var release = new TestDesktopPaths(instanceName, appId: instanceName + ".release");
        var debug = new TestDesktopPaths(instanceName, appId: instanceName + ".debug");
        var desktopSession = new TestDesktopSession();
        var releaseUi = new TestDesktopUi();

        await using var releaseWindow = await DesktopUiInstance.TryClaim(release, desktopSession, releaseUi,
            accessKey: null, isQuickLaunch: false, TestCt);
        await using var debugWindow = await DesktopUiInstance.TryClaim(debug, desktopSession, new TestDesktopUi(),
            accessKey: null, isQuickLaunch: false, TestCt);
        Assert.IsNotNull(releaseWindow);
        Assert.IsNotNull(debugWindow);
        Assert.AreEqual(0, releaseUi.BringToFrontCount);
    }

    [TestMethod]
    public async Task A_second_close_after_the_first_does_nothing()
    {
        var paths = new TestDesktopPaths("VpnHoodTest-" + Guid.CreateVersion7().ToString("N"));
        var instance = await DesktopUiInstance.TryClaim(paths, new TestDesktopSession(), new TestDesktopUi(),
            accessKey: null, isQuickLaunch: false, TestCt);
        Assert.IsNotNull(instance);

        await instance.DisposeAsync();
        await instance.DisposeAsync();
    }
}
