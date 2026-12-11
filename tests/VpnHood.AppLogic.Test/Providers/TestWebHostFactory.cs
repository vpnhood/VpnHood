using VpnHood.AppLogic.Api.WebHost;
using VpnHood.AppLogic.Api.WebHost.Listeners;
using VpnHood.AppLogic.App.WebHosting;

namespace VpnHood.AppLogic.Test.Providers;

// The app's web hosts as VpnHoodAppWebHostFactory makes them, on the LAN a test gives, their watchdog ticking as the
// test says
internal class TestWebHostFactory(ILanAddressSource lanSource, TimeSpan watchdogInterval) : IAppWebHostFactory
{
    public IAppWebHost CreateLocal(WebHostCreateParams createParams)
    {
        return new VpnHoodAppWebHost(createParams, isRemote: false, lanSource, watchdogInterval);
    }

    public IAppWebHost CreateRemote(WebHostCreateParams createParams)
    {
        return new VpnHoodAppWebHost(createParams, isRemote: true, lanSource, watchdogInterval);
    }
}
