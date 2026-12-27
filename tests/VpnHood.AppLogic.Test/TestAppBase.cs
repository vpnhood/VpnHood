using VpnHood.AppLogic.App;
using VpnHood.Test;

namespace VpnHood.AppLogic.Test;

public abstract class TestAppBase : TestBase
{
    protected TestAppHelper TestAppHelper => (TestAppHelper)TestHelper;

    protected override TestHelper CreateTestHelper()
    {
        return new TestAppHelper(TestCt);
    }

    // a server's profile, the one in use, which an account needs
    protected static Guid ImportProfile(VpnHoodApp app)
    {
        var vpnProfile = app.VpnProfileService.ImportAccessKey(TestAppHelper.CreateOfflineToken().ToAccessKey());
        app.UserSettings.VpnProfileId = vpnProfile.VpnProfileId;
        app.SettingsService.Save();
        return vpnProfile.VpnProfileId;
    }
}
