using System.Runtime.Versioning;
using Android.Window;

namespace VpnHood.AppHosting.Avalonia.Android;

// Takes Android 12's launch screen away at once, in place of its animation
[SupportedOSPlatform("android31.0")]
internal sealed class LaunchScreenRemover : Java.Lang.Object, ISplashScreenOnExitAnimationListener
{
    public void OnSplashScreenExit(SplashScreenView view)
    {
        view.Remove();
    }
}
