using ClientPolicy = VpnHood.Core.Common.Tokens.ClientPolicy;

namespace VpnHood.AppLogic.Test.Tests;

// Each UI reads its information, the VPN profiles and their choices among it, again when the state's ConfigTime moves.
// A key a server sends changes a profile's choices with no settings saved, and the time moved only with the settings,
// so the connect page kept the old choices until the app restarted. The time must move on a profile's change, and stay
// put on a plain read, or a UI would read its information at every state.
[TestClass]
public class ConfigTimeTest : TestAppBase
{
    [TestMethod]
    public async Task Moves_when_a_profile_changes()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var token = TestAppHelper.CreateOfflineToken();
        token.IsPublic = true;
        token.ClientPolicies = [new ClientPolicy { ClientCountries = ["*"], Normal = 0, PremiumByRewardedAd = 60 }];
        app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        var configTime = app.State.ConfigTime;
        Assert.AreEqual(configTime, app.State.ConfigTime, "a plain read changes nothing");

        // the key again, as a server sends it, with another policy
        token.ClientPolicies = [new ClientPolicy { ClientCountries = ["*"], Normal = 60, NormalByRewardedAd = 180 }];
        app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        var profileTime = app.State.ConfigTime;
        Assert.IsTrue(profileTime > configTime, "a profile's change moves the time on");
        Assert.AreEqual(profileTime, app.State.ConfigTime, "a plain read after it changes nothing");

        // the settings after it, which a later profile time must not hide
        app.SettingsService.Save();
        Assert.IsTrue(app.State.ConfigTime > profileTime, "a save of the settings moves the time on");
    }
}
