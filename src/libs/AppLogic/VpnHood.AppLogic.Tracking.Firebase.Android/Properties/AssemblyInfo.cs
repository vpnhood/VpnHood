// Firebase's manifest flags, for every app that takes this package: the build writes them into the app's manifest.

// Firebase starts before the app has read the person's choice, so a fresh install starts off and
// sends nothing until the usage-data switch turns it on (FirebaseAnalyticsTracker.IsEnabled), which
// Firebase keeps for the next start: where the law wants a yes first, nothing goes before the person
// ticks it.
[assembly: MetaData("firebase_crashlytics_collection_enabled", Value = "false")]
#if DEBUG
// A Debug build of this package, as an app's project reference makes it, runs Firebase as Release does but
// sends nothing. This holds from a fresh install. Where a Release build ran before, Crashlytics' saved choice
// outweighs its flag until the app turns the tracker off (CONNECT's App.OnCreate), which applies from the next
// start. The published package is a Release build: an app's Debug build turns the tracker off itself.
[assembly: MetaData("firebase_analytics_collection_deactivated", Value = "true")]
#else
[assembly: MetaData("firebase_analytics_collection_enabled", Value = "false")]
#endif
