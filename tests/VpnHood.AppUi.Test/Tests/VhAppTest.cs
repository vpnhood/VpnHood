using VpnHood.AppUi.Common;
using VpnHood.AppUi.Test.Providers;

namespace VpnHood.AppUi.Test.Tests;

// The UI's hold of the app's API, which a head may give again
[TestClass]
public class VhAppTest : UiTestBase
{
    // The configure of the app first given ended after the UI was given another app's API, and took that app for
    // configured: it never got the UI's languages and words
    [TestMethod]
    public async Task An_older_apps_configure_leaves_the_newer_app_unconfigured()
    {
        var app = CreateApp();
        await Strings.InitAsync(app.UiAssetProvider ?? throw new InvalidOperationException("The app has no UI assets."),
            TestCt);
        var heldAppApi = HeldConfigureAppApi.Create(app.Api.App);
        await VhApp.Init(HeldConfigureAppApi.CreateApi(app.Api, heldAppApi), TestCt);

        var configure = VhApp.Configure(["en"], TestCt);
        try {
            await heldAppApi.ConfigureHeld.WaitAsync(TestCt);
            await VhApp.Init(app.Api, TestCt);
        }
        finally {
            heldAppApi.ConfigureGate.TrySetResult();
        }

        await configure;
        Assert.IsFalse(VhApp.IsConfigured, "The older app's configure took the newer app for configured.");
    }
}
