using VpnHood.AppLogic.App;
using VpnHood.AppHosting.Desktop.Daemon.Updaters;

namespace VpnHood.AppHosting.Desktop.Linux;

/// <summary>Creates the updater of the app's Linux install.</summary>
public static class LinuxAppUpdaterFactory
{
    /// <summary>
    /// Creates the updater of the install that holds the app's storage folder: on OpenWrt the router's package's
    /// (<see cref="OpenWrtAppUpdaterProvider"/>), elsewhere the installer's (<see cref="LinuxAppUpdaterProvider"/>).
    /// </summary>
    /// <param name="context">The app's options context, with its storage folder and version.</param>
    /// <returns>The updater, or <see langword="null"/> outside an install, as in a debugger's run.</returns>
    /// <exception cref="System.IO.InvalidDataException">The <c>UpdateInfoUrl</c> property in the install's
    /// <c>publish.json</c> is null.</exception>
    /// <exception cref="InvalidOperationException">The entry assembly has no name, so the install has none.</exception>
    public static DesktopAppUpdaterProvider? TryCreate(AppOptionsContext context)
    {
        return ProcdInstanceController.IsProcdSystem
            ? OpenWrtAppUpdaterProvider.TryCreate(context)
            : LinuxAppUpdaterProvider.TryCreate(context);
    }
}
