using System.Globalization;
using System.Text.Json;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Settings;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
[DoNotParallelize] // sets the process-wide AppRegionInfo: the app shows no promotion in China
public class PromotionTest : TestAppBase
{
    // the start was read the other way round: a promotion that had begun never showed, and one yet to begin did
    [TestMethod]
    [DataRow(-1, true)]
    [DataRow(1, false)]
    public async Task A_promotion_shows_from_its_start(int startInDays, bool isShown)
    {
        AppRegionInfo.CurrentRegion = new RegionInfo("US");
        try {
            var imageUrl = new Uri("https://example.com/promotion.jpg");
            await using var app = await CreateApp(imageUrl, startInDays);

            // the promotion's own image, where the app keeps it
            await File.WriteAllBytesAsync(app.SettingsService.BuildPromoteImageFilePath(imageUrl), JpegBytes, TestCt);
            Assert.AreEqual(isShown, app.State.PromotionExists);
        }
        finally {
            AppRegionInfo.Reset();
        }
    }

    // the image was kept by its kind alone, so a new promotion whose image had not come yet showed the last one's
    [TestMethod]
    public async Task A_new_promotion_shows_no_image_of_the_last_one()
    {
        AppRegionInfo.CurrentRegion = new RegionInfo("US");
        try {
            await using var app = await CreateApp(new Uri("https://example.com/new-promotion.jpg"), startInDays: -1);

            // the last promotion's image, as the app kept it
            await File.WriteAllBytesAsync(Path.Combine(app.StorageFolderPath, "promotions", "image.jpg"), JpegBytes,
                TestCt);
            Assert.IsFalse(app.State.PromotionExists);
        }
        finally {
            AppRegionInfo.Reset();
        }
    }

    private static readonly byte[] JpegBytes = [0xFF, 0xD8, 0xFF, 0xD9];

    // an app whose remote settings, as it keeps them after a download, name a promotion till two days on; their
    // address answers nothing
    private async Task<VpnHoodApp> CreateApp(Uri imageUrl, int startInDays)
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        var storagePath = appOptions.StorageFolderPath;
        Directory.CreateDirectory(Path.Combine(storagePath, "promotions"));
        var remoteSettings = new RemoteSettings {
            PromotionImageUrl = imageUrl,
            PromotionStartDate = DateTime.UtcNow.AddDays(startInDays),
            PromotionEndDate = DateTime.UtcNow.AddDays(2)
        };

        await File.WriteAllTextAsync(Path.Combine(storagePath, "remote_settings.json"),
            JsonSerializer.Serialize(remoteSettings), TestCt);

        appOptions.RemoteSettingsUrl = new Uri("http://127.0.0.1:9/remote_settings.json");
        return TestAppHelper.CreateClientApp(appOptions);
    }
}
