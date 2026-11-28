using VpnHood.AppLogic.Api.Updaters;
// the provider's update types share their names with the contract's, which this file speaks
using ProviderUpdaters = VpnHood.AppLogic.Abstractions.Updaters;

namespace VpnHood.AppLogic.App.Services.Updaters;

/// <summary>
/// Provides what a head reads of the app's updates (<see cref="IAppServices.UpdaterService"/>): the app reads the
/// update feed and asks the channel's updater, and tells the UI when to offer a newer version.
/// </summary>
public interface IAppUpdaterService
{
    /// <summary>
    /// Gets the update's status, made at each read: the version's standing, by the feed's release or the store's offer,
    /// the last recorded check, the feed's release as last read, whether the app prompts, and the updater's own
    /// progress with a newer release.
    /// </summary>
    AppUpdaterStatus Status { get; }

    /// <summary>
    /// Gets the updater of the app's channel, the one the app was built with
    /// (<see cref="AppUpdaterOptions.UpdaterProvider"/>), or <see langword="null"/>; a desktop service's hand-back
    /// installs with it too.
    /// </summary>
    ProviderUpdaters.IAppUpdaterProvider? UpdaterProvider { get; }
}
