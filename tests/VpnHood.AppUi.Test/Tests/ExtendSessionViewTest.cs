using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.Test;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.Test;

namespace VpnHood.AppUi.Test.Tests;

// The extend page says what the next ad gives as the server tells it: time of the session's own kind, which never
// changes between free and premium, and the minutes, 0 for no limit.
[TestClass]
public class ExtendSessionViewTest : UiTestBase
{
    // the page called every ad's time premium, with premium's minutes from the key, in a free session too (bug 336)
    [TestMethod]
    [DataRow(false, 30, "More Free Time", "Add 30 minutes of free time to this session after the ad.")]
    [DataRow(true, 30, "Extend Premium Session", "Add 30 minutes to current session after watch ad.")]
    [DataRow(false, 0, "More Free Time", "After the ad, this session has no time limit.")]
    public Task The_page_says_what_the_ad_gives_as_the_server_tells_it(bool isPremium, int minutes, string title,
        string line)
    {
        return RunUi(async () => {
            using var accessManager = await TestHelper.CreateAccessManager();
            await using var server = await TestHelper.CreateServer(accessManager);
            accessManager.CanExtendPremiumByAd = true;
            accessManager.ExtendByRewardedAdMinutes = minutes;
            accessManager.IsPremium = isPremium;
            accessManager.SessionExpirationTime = DateTime.UtcNow.AddHours(1);

            var app = CreateApp(appOptions => appOptions.AdProviderItems =
                [new AppAdProviderItem { AdProvider = new TestAdProvider(accessManager) }]);
            var token = await TestHelper.CreateAccessToken(server);
            token.IsPublic = true;
            var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
            await app.Connect(vpnProfile.VpnProfileId, TestCt);

            var host = await StartUi();
            var page = new ExtendSessionView(host);
            host.Navigate(page);
            Settle();

            Assert.AreEqual(title, TextOf(page.FindControl<TextBlock>("TitleText")));
            var row = page.GetVisualDescendants().OfType<PromoteRow>().First();
            Assert.AreEqual(line, row.FindControl<TextBlock>("DescriptionText")?.Text);
        });
    }

    // the words of a block whose markup became runs
    private static string? TextOf(TextBlock? block)
    {
        return block?.Inlines is { Count: > 0 } inlines
            ? string.Concat(inlines.OfType<Run>().Select(x => x.Text))
            : block?.Text;
    }
}
