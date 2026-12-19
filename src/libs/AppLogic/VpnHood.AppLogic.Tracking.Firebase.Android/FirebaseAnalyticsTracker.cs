using Firebase;
using Firebase.Analytics;
using Firebase.Crashlytics;
using Ga4.Trackers;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.Tracking.Firebase.Android;

/// <summary>
/// Sends the app's usage events to Firebase Analytics, and owns its crash reports to Firebase Crashlytics.
/// </summary>
/// <remarks>
/// This one instance owns everything the app sends to Firebase: analytics events and crash reports. Both follow the
/// person's consent through <see cref="IsEnabled" />: the app has a single "Share anonymous usage data" switch, and
/// nothing here may outlive it. The app brings its own google-services.json.
/// </remarks>
public class FirebaseAnalyticsTracker : Singleton<FirebaseAnalyticsTracker>, ITracker
{
    // One start at a time, to its end: the VPN service's process starts it on a background thread, and the service's
    // tracker would otherwise find it registered but half made, and apply the person's switch to nothing
    private static readonly Lock InitLock = new();
    private readonly FirebaseAnalytics? _analytics;

    /// <summary>
    /// Starts Firebase for the process, as early as the app can: in its Application's OnCreate, before the app starts.
    /// Once it has started, another call does nothing.
    /// </summary>
    /// <remarks>
    /// In the VPN service's own process, call it on a background thread: Android waits there for the service to come
    /// up, and Firebase's start on the main thread would come first.
    /// </remarks>
    public static void Init()
    {
        GetOrInit();
    }

    internal static FirebaseAnalyticsTracker GetOrInit()
    {
        lock (InitLock)
            return IsInit ? Instance : new FirebaseAnalyticsTracker();
    }

    /// <summary>Starts Firebase and its analytics; a failure is logged, and the tracker then sends nothing.</summary>
    public FirebaseAnalyticsTracker()
    {
        try {
            FirebaseApp.InitializeApp(Application.Context);
            _analytics = FirebaseAnalytics.GetInstance(Application.Context);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not initialize Firebase Analytics.");
        }

        // Nothing is forced on here. Firebase auto-inits from a ContentProvider before Application.OnCreate
        // and starts from its own persisted state, which is what IsEnabled last wrote: a user who opted out
        // stays opted out from the very first instruction of the next launch, and a fresh installation starts
        // off, from the manifest (Properties/AssemblyInfo.cs), until the switch is applied.
    }

    /// <summary>Whether the person shares usage data: Firebase's analytics and its crash reports follow it.</summary>
    /// <remarks>
    /// Both SDKs follow the person's consent (the app and its VPN service apply the usage-data switch here), and it is
    /// applied to the SDKs themselves rather than only to the Track calls: Firebase collects
    /// first_open/session_start/screen_view and crash reports on its own, which no amount of not-calling-LogEvent
    /// would suppress. Firebase persists both values for the next launches; the manifest keeps a fresh install off
    /// until the setting has been read. Turned off, the crash reports not sent yet are deleted.
    /// </remarks>
    public bool IsEnabled {
        get;
        set {
            field = value;
            try {
                _analytics?.SetAnalyticsCollectionEnabled(value);
            }
            catch (Exception ex) {
                VhLogger.Instance.LogError(ex, "Could not change the Firebase Analytics collection state.");
            }

            try {
                var crashlytics = FirebaseCrashlytics.Instance;
                crashlytics.SetCrashlyticsCollectionEnabled(value ? Java.Lang.Boolean.True : Java.Lang.Boolean.False);

                // Turned off, Crashlytics stops only from the next start and keeps its reports on the
                // device: they are deleted here and at each start while off (the factory sets this each
                // time), so none is sent later.
                if (!value)
                    crashlytics.DeleteUnsentReports();
            }
            catch (Exception ex) {
                VhLogger.Instance.LogError(ex, "Could not change the Firebase Crashlytics collection state.");
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>Each event goes to Firebase Analytics as an event of its name, its parameters as strings.</remarks>
    public Task Track(IEnumerable<TrackEvent> trackEvents, CancellationToken cancellationToken)
    {
        foreach (var trackEvent in trackEvents)
            TrackInternal(trackEvent);

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>The event goes to Firebase Analytics as an event of its name, its parameters as strings.</remarks>
    public Task Track(TrackEvent trackEvent, CancellationToken cancellationToken)
    {
        TrackInternal(trackEvent);
        return Task.CompletedTask;
    }

    private void TrackInternal(TrackEvent trackEvent)
    {
        if (!IsEnabled || _analytics == null)
            return;

        var bundle = new Bundle();
        foreach (var parameter in trackEvent.Parameters)
            bundle.PutString(parameter.Key, parameter.Value?.ToString());

        _analytics.LogEvent(trackEvent.EventName, bundle);
    }
}