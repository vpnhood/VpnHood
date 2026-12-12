using VpnHood.AppLogic.App.Android;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.AppLogic.App;

// ReSharper disable once CheckNamespace
namespace VpnHood.AppHosting.Maui;

internal class VpnHoodAppMauiAndroid : Singleton<VpnHoodAppMauiAndroid>, IVpnHoodAppMaui
{
    private readonly VpnHoodAndroidApp _androidApp;
    private bool _disposed;

    // the platform's host this one started, which it disposes; registered once it holds it, so no other thread finds it
    // half made
    private VpnHoodAppMauiAndroid(VpnHoodAndroidApp androidApp) : base(register: false)
    {
        _androidApp = androidApp;
        Register();
    }

    // The platform starts the app - only in the app's own process, with its own defaults - as it does under any other
    // UI. Its host is this one's to dispose, so one a head started itself fails the start rather than being taken over
    public static VpnHoodAppMauiAndroid Init(AppInitParams initParams)
    {
        if (VpnHoodAndroidApp.IsInit)
            throw new InvalidOperationException("The app has started already, outside the MAUI host.");

        var androidApp = VpnHoodAndroidApp.Init(() => initParams);

        // a host that fails, as one whose registration loses to another's, ends the platform's host it started
        try {
            return new VpnHoodAppMauiAndroid(androidApp);
        }
        catch {
            androidApp.Dispose();
            throw;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // the one Init gave, not VpnHoodAndroidApp.Instance, which may be a newer start's
        if (disposing)
            _androidApp.Dispose();

        base.Dispose(disposing);
    }
}
