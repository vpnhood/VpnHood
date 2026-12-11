using System.Net;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.WebHost;
using VpnHood.AppLogic.Api.WebHost.Listeners;
using VpnHood.AppLogic.App.WebHosting;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.Test.Tests;

// A host's bindings alone, on servers the test makes: what they publish while they change. The host makes its servers
// itself, so a test holds one here.
[TestClass]
public class WebHostBindingsTest : TestAppBase
{
    // A listener replaced, as a dead one is, left the host with no address between closing it and binding its
    // replacement, and a start that read them then said the host could not be bound
    [TestMethod]
    public async Task A_replaced_listener_keeps_its_address_published_until_its_replacement_is_bound()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var createParams = new WebHostCreateParams {
            Api = app.Api,
            WebRoot = TestAppHelper.AssetProvider,
            AppName = "VpnHoodTest",
            LogoAssetPath = "images/logo.png",
            UiTheme = "default",
            WebHostPort = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback).Port,
            IsAlwaysOn = false,
            IsTokenRequired = true
        };

        var access = new WebHostAccess(createParams, isRemote: true, new WebHostFiles(createParams));
        var servers = new TestWebServerFactory();
        var bindings = new WebHostBindings(new Lock(), createParams, isRemote: true, access, servers);
        try {
            bindings.Reconcile([IPAddress.Loopback], [], LogLevel.Warning);
            var urls = bindings.Urls.ToArray();

            // the listener found dead is closed, and its replacement's server is being made
            var heldCreation = servers.HoldNextCreation();
            var replace = Task.Run(() => bindings.Reconcile([IPAddress.Loopback], bindings.Listeners,
                LogLevel.Warning), TestCt);

            await heldCreation.Started.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            CollectionAssert.AreEqual(urls, bindings.Urls.ToArray(), "The host had no address during the rebind.");

            heldCreation.Release();
            Assert.AreEqual(1, await replace.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
            CollectionAssert.AreEqual(urls, bindings.Urls.ToArray());
        }
        finally {
            bindings.CloseAll();
        }
    }
}
