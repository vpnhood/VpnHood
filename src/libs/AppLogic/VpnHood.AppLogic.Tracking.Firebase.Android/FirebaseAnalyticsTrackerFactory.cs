using Ga4.Trackers;
using VpnHood.Core.Client.VpnServices.Abstractions.Tracking;

namespace VpnHood.AppLogic.Tracking.Firebase.Android;

/// <summary>Makes the app's <see cref="FirebaseAnalyticsTracker" />, for the app and its VPN service.</summary>
public class FirebaseAnalyticsTrackerFactory : ITrackerFactory
{
    /// <inheritdoc/>
    /// <remarks>
    /// It gives the process's one instance, set to the switch it is made with: in the VPN service's own process
    /// (a Release build's) nothing else sets it.
    /// </remarks>
    public ITracker CreateTracker(TrackerCreateParams createParams)
    {
        var tracker = FirebaseAnalyticsTracker.IsInit
            ? FirebaseAnalyticsTracker.Instance
            : new FirebaseAnalyticsTracker();
        tracker.IsEnabled = createParams.IsEnabled;
        return tracker;
    }
}
