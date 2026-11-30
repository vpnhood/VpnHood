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

    // The platform starts the app - only in the app's own process, with its own defaults - as it
    // does under any other UI.
    public static VpnHoodAppMauiAndroid Init(AppInitParams initParams)
    {
        return new VpnHoodAppMauiAndroid(VpnHoodAndroidApp.Init(() => initParams));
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
