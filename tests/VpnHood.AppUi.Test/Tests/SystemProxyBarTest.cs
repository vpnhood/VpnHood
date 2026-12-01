using Avalonia.Controls;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppLogic.Test;
using VpnHood.Test;

namespace VpnHood.AppUi.Test.Tests;

// Windows keeps a proxy it has for its apps while the VPN is on, and they take it rather than the VPN: the home says so
// in a session, and no more once the person closes it
[TestClass]
public class SystemProxyBarTest : UiTestBase
{
    [TestMethod]
    public Task A_system_proxy_is_told_in_a_session_until_closed()
    {
        return RunUi(async () => {
            AvaloniaUiHosting.HasSystemProxy = () => true;
            try {
                using var accessManager = await TestHelper.CreateAccessManager();
                await using var server = await TestHelper.CreateServer(accessManager);
                var app = CreateApp();
                var token = await TestHelper.CreateAccessToken(server);
                var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

                var host = await StartUi();
                var bar = host.FindControl<Border>("SystemProxyBar") ??
                          throw new InvalidOperationException("The home has no system proxy bar.");
                Settle();
                Assert.IsFalse(bar.IsVisible, "no session");

                await app.Connect(vpnProfile.VpnProfileId, TestCt);
                await host.ViewModel.ReloadInfo(TestCt);
                Settle();
                Assert.IsTrue(bar.IsVisible, "in a session");

                host.ViewModel.CloseSystemProxyNotice();
                await host.ViewModel.ReloadInfo(TestCt);
                Settle();
                Assert.IsFalse(bar.IsVisible, "closed");
            }
            finally {
                AvaloniaUiHosting.HasSystemProxy = null;
            }
        });
    }
}
