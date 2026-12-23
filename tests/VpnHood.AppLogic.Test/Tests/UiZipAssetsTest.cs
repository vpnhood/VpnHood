using System.IO.Compression;
using VpnHood.AppHosting.Desktop;
using VpnHood.AppHosting.Desktop.Window;
using VpnHood.AppLogic.Test.Daemon;
using VpnHood.Net.Toolkit.Assets;

namespace VpnHood.AppLogic.Test.Tests;

// The UI's store as a head names it (AppOptions.UiZipAssets), with a fork's zip named before it:
// the first zip that holds a file is the one it is read from, so a fork replaces the files it ships -
// its logo - and every other file still comes from the store.
[TestClass]
public class UiZipAssetsTest : TestAppBase
{
    [TestMethod]
    public async Task A_zip_named_before_the_store_replaces_only_its_own_files()
    {
        var folderPath = TestAppHelper.WorkingPath;
        var store = CreateZip(folderPath, "store.zip", ("images/logo.png", "store-logo"), ("locales/en.json", "store-words"));
        var fork = CreateZip(folderPath, "fork.zip", ("images/logo.png", "fork-logo"));

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.UiZipAssets = [fork, store];
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        var assets = app.UiAssetProvider ?? throw new InvalidOperationException("The app made no UI asset provider.");

        Assert.AreEqual("fork-logo", await ReadText(assets, "images/logo.png"));
        Assert.AreEqual("store-words", await ReadText(assets, "locales/en.json"));
    }

    // A desktop's window is a process of its own, which makes no options, so its head names the zips for it again
    // (DesktopInitParams.UiZipAssetPaths). It had the store alone: an app of the template showed an empty terms page there.
    [TestMethod]
    public async Task A_desktops_window_has_the_forks_files_too()
    {
        // the window looks for them beside the binary
        var folderName = $"ui_{Guid.CreateVersion7()}";
        var folderPath = Path.Combine(AppContext.BaseDirectory, folderName);
        CreateZip(folderPath, "store.zip", ("images/logo.png", "store-logo"), ("locales/en.json", "store-words"));
        CreateZip(folderPath, "fork.zip", ("images/logo.png", "fork-logo"));
        try {
            var initParams = new DesktopInitParams {
                AppId = "VpnHoodTest",
                AppName = "VpnHood Test",
                AppVersion = new Version(1, 0),
                AppOptionsFactory = _ => throw new NotSupportedException("The test starts no app."),
                Ui = new TestDesktopUi(),
                IsAddAccessKeySupported = false,
                UiZipAssetPaths = [$"{folderName}/fork.zip", $"{folderName}/store.zip"]
            };

            var assets = DesktopUiWindow.CreateUiAssets(new TestDesktopPaths(folderName), initParams);
            Assert.AreEqual("fork-logo", await ReadText(assets, "images/logo.png"));
            Assert.AreEqual("store-words", await ReadText(assets, "locales/en.json"));
        }
        finally {
            Directory.Delete(folderPath, recursive: true);
        }
    }

    private static FileAsset CreateZip(string folderPath, string fileName, params (string Path, string Text)[] files)
    {
        Directory.CreateDirectory(folderPath);
        var path = Path.Combine(folderPath, fileName);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create)) {
            foreach (var (entryPath, text) in files) {
                using var writer = new StreamWriter(archive.CreateEntry(entryPath).Open());
                writer.Write(text);
            }
        }

        return new FileAsset(path);
    }

    private async Task<string> ReadText(IAssetProvider assets, string assetPath)
    {
        await using var stream = await assets.OpenReadAsync(assetPath, TestContext.CancellationToken);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(TestContext.CancellationToken);
    }
}
