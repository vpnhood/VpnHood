using VpnHood.AppLogic.Api.WebHost.Listeners;
using WatsonWebserver.Core;
using WatsonWebserver.Lite;

namespace VpnHood.AppLogic.Test.Providers;

// The servers a host's listeners bind, answering every request plainly, the next of which a test can hold before it is
// made
internal class TestWebServerFactory : IWebServerFactory
{
    private TestHeldServerCreation? _heldCreation;

    public TestHeldServerCreation HoldNextCreation()
    {
        var heldCreation = new TestHeldServerCreation();
        Volatile.Write(ref _heldCreation, heldCreation);
        return heldCreation;
    }

    public WebserverLite CreateWebServer(string host, int port)
    {
        Interlocked.Exchange(ref _heldCreation, null)?.Wait();
        return new WebserverLite(new WebserverSettings(host, port), Answer);
    }

    private static async Task Answer(HttpContextBase context)
    {
        await context.Response.Send(context.Token);
    }
}
