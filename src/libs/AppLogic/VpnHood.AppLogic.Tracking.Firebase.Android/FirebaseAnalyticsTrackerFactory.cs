using Ga4.Trackers;
using VpnHood.Core.Client.VpnServices.Abstractions.Tracking;

namespace VpnHood.AppLogic.Tracking.Firebase.Android;

/// <summary>
/// Makes trackers that send the app's usage events to Firebase Analytics and its crashes to Firebase Crashlytics.
/// </summary>
/// <remarks>
/// An app lists it in its options' tracker factories and brings its own google-services.json; it starts nothing itself.
/// Firebase starts with the app's own process, before the app, and in the VPN service's as the service makes its
/// tracker, at its connect. No other process of the package has it.
/// </remarks>
public class FirebaseAnalyticsTrackerFactory : ITrackerFactory
{
    /// <inheritdoc/>
    /// <remarks>
    /// Firebase keeps the switch the tracker is made with for the next starts. In the app's own process, the native
    /// crashes since the last start, which Crashlytics cannot catch, are reported too, on a background thread.
    /// </remarks>
    public ITracker CreateTracker(TrackerCreateParams createParams)
    {
        var tracker = new FirebaseAnalyticsTracker { IsEnabled = createParams.IsEnabled };
        _ = Task.Run(() => NativeCrashReporter.Report(tracker));
        return tracker;
    }
}
