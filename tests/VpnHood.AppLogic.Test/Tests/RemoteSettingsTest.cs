using System.Net;
using VpnHood.AppLogic.Api.WebHost.Helpers;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Test;
using WatsonWebserver.Core;
using WatsonWebserver.Lite;
using HttpMethod = WatsonWebserver.Core.HttpMethod;

namespace VpnHood.AppLogic.Test.Tests;

// The remote settings and the promotion's image, as the app fetches them at its start from a web server the test holds
[TestClass]
public class RemoteSettingsTest : TestAppBase
{
    // The start's fetch had no token, so it outlived the app's close: it could still write the remote settings, and
    // make the promotions' folder again, after a caller had removed the app's storage. The graceful close waits for its
    // end; the quick one ends it and returns
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task The_starts_fetch_ends_with_the_apps_close(bool isGraceful)
    {
        var endPoint = TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answerGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var webServer = new WebserverLite(new WebserverSettings(endPoint.Address.ToString(), endPoint.Port),
            x => x.SendPlainText("", 404));
        webServer.AddRouteMapper(allowAnyOrigin: true).AddStatic(HttpMethod.GET, "/settings", async ctx => {
            asked.TrySetResult();
            await answerGate.Task;
            await ctx.SendPlainText("{}");
        });
        _ = webServer.StartAsync(TestCt);

        // the app's close comes while the answer is held
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.RemoteSettingsUrl = new Uri($"http://{endPoint}/settings");
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        try {
            await asked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            if (isGraceful)
                await app.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            else
                // ReSharper disable once DisposeOnUsingVariable
                app.Dispose();
        }
        finally {
            answerGate.TrySetResult();
        }

        await Task.Delay(TimeSpan.FromSeconds(1), TestCt);
        Assert.IsFalse(File.Exists(Path.Combine(appOptions.StorageFolderPath, "remote_settings.json")),
            "The fetch wrote the remote settings after the app's close.");
    }
}
