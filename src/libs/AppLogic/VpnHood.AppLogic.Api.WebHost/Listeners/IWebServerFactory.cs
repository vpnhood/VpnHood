using WatsonWebserver.Lite;

namespace VpnHood.AppLogic.Api.WebHost.Listeners;

// The server a listener binds, with the host's routes on it
internal interface IWebServerFactory
{
    WebserverLite CreateWebServer(string host, int port);
}
