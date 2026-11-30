using System.Text.Json.Nodes;
using VpnHood.AppLogic.Api.Settings;

namespace VpnHood.AppLogic.Test.Tests;

// The System proxy mode is gone, and the settings files of older versions may still hold it: as the name Device, or,
// from before the names, as the number 1, beside Manual's 2. Such a file that did not read would turn every setting back
// to its default, and a number read with another meaning would change the person's mode.
[TestClass]
public class ProxyModeSettingsTest : TestAppBase
{
    [TestMethod]
    [DataRow("\"Device\"", AppProxyMode.NoProxy)]
    [DataRow("\"device\"", AppProxyMode.NoProxy)]
    [DataRow("1", AppProxyMode.NoProxy)]
    [DataRow("2", AppProxyMode.Manual)]
    public async Task Load_settings_saved_with_the_System_proxy_mode(string savedMode, AppProxyMode mode)
    {
        await using var app1 = TestAppHelper.CreateClientApp();
        app1.UserSettings.DropUdp = true;
        app1.SettingsService.Save();
        await app1.DisposeAsync();

        // the file as an older version wrote it
        var filePath = Path.Combine(app1.StorageFolderPath, "settings.json");
        var root = JsonNode.Parse(await File.ReadAllTextAsync(filePath, TestCt)) ?? throw new InvalidDataException("No JSON.");
        var proxySettings = root["UserSettings"]?["ProxySettings"]?.AsObject() ??
                            throw new InvalidDataException("No proxy settings.");
        proxySettings["Mode"] = JsonNode.Parse(savedMode);
        await File.WriteAllTextAsync(filePath, root.ToJsonString(), TestCt);

        var appOptions = TestAppHelper.CreateAppOptions(storagePath: app1.StorageFolderPath);
        await using var app2 = TestAppHelper.CreateClientApp(appOptions: appOptions);
        Assert.AreEqual(mode, app2.UserSettings.ProxySettings.Mode);
        Assert.IsTrue(app2.UserSettings.DropUdp);

        // the file no longer holds the System mode
        Assert.DoesNotContain("\"Device\"", await File.ReadAllTextAsync(filePath, TestCt));
    }
}
