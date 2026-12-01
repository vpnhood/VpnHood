using VpnHood.AppHosting.Avalonia.Desktop;

namespace VpnHood.AppUi.Test.Tests;

// What counts as a proxy Windows has for its apps, by the person's Internet settings: a server turned on, or a setup
// script's address; not a server turned off, nor one with no address, nor nothing set, as Windows' own detection alone
// reads
[TestClass]
public class WindowsSystemProxyTest
{
    [TestMethod]
    [DataRow(1, "proxy.example:8080", null, true)]
    [DataRow(0, "proxy.example:8080", null, false)]
    [DataRow(1, "", null, false)]
    [DataRow(null, null, "http://proxy.example/proxy.pac", true)]
    [DataRow(null, null, null, false)]
    public void A_proxy_is_a_server_turned_on_or_a_setup_script(int? proxyEnable, string? proxyServer,
        string? autoConfigUrl, bool isSet)
    {
        Assert.AreEqual(isSet, WindowsSystemProxy.IsSet(proxyEnable, proxyServer, autoConfigUrl));
    }
}
