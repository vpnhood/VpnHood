using System.Globalization;
using System.Text.Json;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Settings;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
public class PromotionTest : TestAppBase
{
    // the start was read the other way round: a promotion that had begun never showed, and one yet to begin did
    [TestMethod]
    [DataRow(-1, true)]
    [DataRow(1, false)]
    [DoNotParallelize] // sets the process-wide AppRegionInfo: the app shows no promotion in China
    public async Task A_promotion_shows_from_its_start(int startInDays, bool isShown)
    {
        AppRegionInfo.CurrentRegion = new RegionInfo("US");
        try {
            await AssertPromotion(startInDays, isShown);
        }
        finally {
            AppRegionInfo.Reset();
        }
    }

    private async Task AssertPromotion(int startInDays, bool isShown)
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        var storagePath = appOptions.StorageFolderPath;
        Directory.CreateDirectory(Path.Combine(storagePath, "promotions"));
        await File.WriteAllBytesAsync(Path.Combine(storagePath, "promotions", "image.jpg"), [0xFF, 0xD8, 0xFF, 0xD9],
            TestCt);

        // the remote settings as the app keeps them after a download; their address answers nothing
        var remoteSettings = new RemoteSettings {
            PromotionImageUrl = new Uri("https://example.com/promotion.jpg"),
            PromotionStartDate = DateTime.UtcNow.AddDays(startInDays),
            PromotionEndDate = DateTime.UtcNow.AddDays(2)
        };

        await File.WriteAllTextAsync(Path.Combine(storagePath, "remote_settings.json"),
            JsonSerializer.Serialize(remoteSettings), TestCt);

        appOptions.RemoteSettingsUrl = new Uri("http://127.0.0.1:9/remote_settings.json");
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        Assert.AreEqual(isShown, app.State.PromotionExists);
    }
}
