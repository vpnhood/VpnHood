using Android;

// In SDK-style projects such as this one, several assembly attributes that were historically
// defined in this file are now automatically added during build and populated with
// values defined in project properties. For details of which attributes are included
// and how to customise this process see: https://aka.ms/assembly-info-properties

[assembly: UsesPermission(Name = Manifest.Permission.Internet)]
[assembly: UsesPermission(Name = Manifest.Permission.QueryAllPackages)] // to exclude/include apps
[assembly: UsesPermission(Name = Manifest.Permission.PostNotifications)] // notification
[assembly: UsesPermission(Name = Manifest.Permission.ForegroundService)] // required for VPN
[assembly: UsesPermission(Name = Manifest.Permission.ForegroundServiceSystemExempted)] // required for VPN
[assembly: UsesPermission(Name = Manifest.Permission.StartForegroundServicesFromBackground)] // required for VPN
[assembly: UsesPermission(Name = Manifest.Permission.AccessNetworkState)] // for finding network to exclude VPN for own process
// Android 17's Nearby devices: the app's own traffic to and from the local network - a phone that pairs, a server or a
// proxy on it - for an app that targets 37
[assembly: UsesPermission(Name = Manifest.Permission.AccessLocalNetwork)]

// a TV's launcher lists the app, and a TV, which has no touchscreen, may install it. Low-RAM TVs too (owner,
// 2026-11-04): idle at the home on the Android TV emulator, 9.1.868 took about 250 MB (CLIENT) and 243 MB
// (CONNECT), under Google's 280 MB for a 1 GB TV, and no GC setting moved that by more than 4 MB.
[assembly: UsesFeature("android.software.leanback", Required = false)]
[assembly: UsesFeature("android.hardware.touchscreen", Required = false)]