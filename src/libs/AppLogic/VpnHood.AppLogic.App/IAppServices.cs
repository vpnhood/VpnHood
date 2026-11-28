using VpnHood.AppLogic.Abstractions;
using VpnHood.AppLogic.Abstractions.Device;
using VpnHood.AppLogic.App.Services.Updaters;

namespace VpnHood.AppLogic.App;

/// <summary>
/// Provides what a head reads of the app's services (<see cref="VpnHoodApp.Services"/>): the updates' service and the
/// providers the app works through, which the app makes and sets once, at its start.
/// </summary>
/// <remarks>
/// The app's own working services (the account, the proxies, the splits, the trackers) are its own business, reached
/// through its API.
/// </remarks>
public interface IAppServices
{
    /// <summary>
    /// Gets the updates' service, or <see langword="null"/> for an app that looks for none
    /// (<see cref="AppOptions.UpdaterOptions"/>).
    /// </summary>
    IAppUpdaterService? UpdaterService { get; }

    /// <summary>
    /// Gets what the app asks of the device's own UI: the head's (<see cref="AppOptions.DeviceUiProvider"/>), or a
    /// <see cref="NullDeviceUiProvider"/>, which supports none of it but takes a web browser as present.
    /// </summary>
    IDeviceUiProvider DeviceUiProvider { get; }

    /// <summary>
    /// Gets how the app reads and sets its language: the head's (<see cref="AppOptions.CultureProvider"/>), or the
    /// app's own, which keeps it in the settings.
    /// </summary>
    IAppCultureProvider CultureProvider { get; }

    /// <summary>
    /// Gets the store's in-app review (<see cref="AppOptions.UserReviewProvider"/>), or <see langword="null"/>.
    /// </summary>
    IAppUserReviewProvider? UserReviewProvider { get; }
}
