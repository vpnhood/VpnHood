namespace VpnHood.Core.Client.Devices.Android;

// A process of the app's, told by its whole name: the package's and the suffix its declaration gives. A part of a name
// is no name, as another package's process, or one with a longer suffix, holds it too
internal static class AndroidProcessName
{
    public static bool Is(string processName, string packageName, string processSuffix)
    {
        return string.Equals(processName, packageName + processSuffix, StringComparison.Ordinal);
    }
}
