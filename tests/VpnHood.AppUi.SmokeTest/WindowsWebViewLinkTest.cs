using VpnHood.AppHosting.WebView.Windows;

namespace VpnHood.AppUi.SmokeTest;

// The links the web view's page opens in a new window (WindowsWebView.ToShellLink): a mail's was dropped with every
// scheme but http and https, so the page's support link did nothing.
[TestClass]
public class WindowsWebViewLinkTest
{
    [TestMethod]
    public void A_mail_link_goes_to_the_shell_whole()
    {
        const string mailLink = "mailto:support@vpnhood.com?subject=VpnHood%20report&body=Line%201%2C%20line%202";
        Assert.AreEqual(mailLink, WindowsWebView.ToShellLink(mailLink)?.AbsoluteUri);
    }

    [TestMethod]
    public void Web_links_go_to_the_shell_and_others_are_dropped()
    {
        Assert.AreEqual("https://www.vpnhood.com/",
            WindowsWebView.ToShellLink("https://www.vpnhood.com/")?.AbsoluteUri);

        Assert.AreEqual("http://192.168.1.2/", WindowsWebView.ToShellLink("http://192.168.1.2/")?.AbsoluteUri);
        Assert.IsNull(WindowsWebView.ToShellLink(@"file:///C:/Windows/System32/calc.exe"));
        Assert.IsNull(WindowsWebView.ToShellLink("ms-settings:network"));
        Assert.IsNull(WindowsWebView.ToShellLink("not a link"));
    }
}
