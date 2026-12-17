using Avalonia.Controls;
using Avalonia.VisualTree;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.Test;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Test;

namespace VpnHood.AppUi.Test.Tests;

// The home's countdown wears the crown only on a premium session: a free session's time, by an ad or not, is never
// premium.
[TestClass]
public class HomeCountdownTest : UiTestBase
{
    // a free session's countdown wore the crown, so its time, and an ad's more of it, read as premium
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task The_crown_marks_only_a_premium_session(bool isPremium)
    {
        return RunUi(async () => {
            using var accessManager = await TestHelper.CreateAccessManager();
            await using var server = await TestHelper.CreateServer(accessManager);
            accessManager.CanExtendPremiumByAd = true;
            accessManager.ExtendByRewardedAdMinutes = 180;
            accessManager.IsPremium = isPremium;
            accessManager.SessionExpirationTime = DateTime.UtcNow.AddHours(1);

            var app = CreateApp(appOptions => appOptions.AdProviderItems =
                [new AppAdProviderItem { AdProvider = new TestAdProvider(accessManager) }]);
            var token = await TestHelper.CreateAccessToken(server);
            token.IsPublic = true;
            var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
            await app.Connect(vpnProfile.VpnProfileId, TestCt);

            // the test server's session answer brings its own key, which is never public, and a premium key shows no
            // countdown: the public key again, as CONNECT's own stays
            app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

            var view = await StartUi();
            Settle();

            var chip = view.GetVisualDescendants().OfType<Border>().Single(x => x.Name == "CountdownChip");
            Assert.IsTrue(chip.IsEffectivelyVisible,
                $"No countdown on a timed session. Connected: {view.ViewModel.IsConnected}, " +
                $"premium key: {app.State.VpnProfile?.IsPremium}, ends: {app.State.SessionStatus?.SessionExpirationTime}");
            var crown = chip.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Classes.Contains("countdown-crown"));
            Assert.AreEqual(isPremium, crown.IsVisible);
        });
    }
}
