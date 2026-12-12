using VpnHood.AppHosting.Desktop;
using VpnHood.AppHosting.Desktop.Window;
using VpnHood.AppLogic.Test.Daemon;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.Test.Tests;

// A window's launch with an access key, as opening a key's file or a vh: link starts it (AccessKeyInput,
// DesktopUiWindow): a head that takes no keys read the file the launch named before its app refused the key, so a file
// another program held failed the launch with the file's error, and one it could read went to the window as a key.
[TestClass]
public class LaunchAccessKeyTest : TestAppBase
{
    [TestMethod]
    public async Task A_head_that_takes_no_keys_says_so_before_it_reads_the_launchs_file()
    {
        var keyFilePath = await CreateKeyFile();
        var ui = new TestDesktopUi();

        // held as another program may hold it, so a read fails wherever it is tried
        await using var heldFile = new FileStream(keyFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var accessKey = TryReadAccessKey(ui, keyFilePath, isAddAccessKeySupported: false);

        Assert.IsNull(accessKey);
        CollectionAssert.AreEqual(new[] { "This app takes no access keys." }, ui.Messages.ToArray());
        Assert.ThrowsExactly<NotSupportedException>(() =>
            AccessKeyInput.ReadForLaunch(keyFilePath, isAddAccessKeySupported: false), "the debugger's run (dev)");
    }

    [TestMethod]
    public async Task A_head_that_takes_keys_reads_the_launchs_file()
    {
        var keyFilePath = await CreateKeyFile();
        var ui = new TestDesktopUi();

        Assert.AreEqual("vh:the-file's-key", TryReadAccessKey(ui, keyFilePath, isAddAccessKeySupported: true));
        Assert.AreEqual(0, ui.Messages.Count);
    }

    // the launch's read, with its message run on this thread, as the host's main thread runs it
    private static string? TryReadAccessKey(TestDesktopUi ui, string keyOrPath, bool isAddAccessKeySupported)
    {
        var initParams = new DesktopInitParams {
            AppId = "VpnHoodTest",
            AppName = "VpnHood Test",
            AppVersion = new Version(1, 0),
            AppOptionsFactory = _ => throw new NotSupportedException("The test starts no app."),
            Ui = ui,
            IsAddAccessKeySupported = isAddAccessKeySupported
        };

        using var mainThread = new MainThreadQueue();
        var read = DesktopUiWindow.TryReadAccessKey(new TestDesktopPaths(), initParams, mainThread, keyOrPath,
            CancellationToken.None);

        mainThread.RunUntil(read);
        return read.VhWaitSync();
    }

    private async Task<string> CreateKeyFile()
    {
        Directory.CreateDirectory(TestHelper.WorkingPath);
        var keyFilePath = Path.Combine(TestHelper.WorkingPath, "key.cdy");
        await File.WriteAllTextAsync(keyFilePath, "vh:the-file's-key", TestCt);
        return keyFilePath;
    }
}
