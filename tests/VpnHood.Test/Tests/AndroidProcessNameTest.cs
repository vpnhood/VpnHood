using VpnHood.Core.Client.Devices.Android;

namespace VpnHood.Test.Tests;

// An Android process of the app's was told by a part of its name, which another package's process, or a suffix that
// only begins with the declared one, holds too: it is told by its whole name
[TestClass]
public class AndroidProcessNameTest
{
    private const string PackageName = "com.vpnhood.client.android";
    private const string VpnServiceSuffix = ":vpnhood_process";
    private const string TileSuffix = ":vpnhood_tile";

    [TestMethod]
    [DataRow(PackageName + VpnServiceSuffix, VpnServiceSuffix, true)]
    [DataRow(PackageName + TileSuffix, TileSuffix, true)]
    [DataRow(PackageName, VpnServiceSuffix, false)] // the app's own
    [DataRow(PackageName + TileSuffix, VpnServiceSuffix, false)] // the other service's
    [DataRow("com.example.fork" + VpnServiceSuffix, VpnServiceSuffix, false)] // another package's
    [DataRow(PackageName + VpnServiceSuffix + "2", VpnServiceSuffix, false)] // a longer suffix
    [DataRow(PackageName + ".debug" + VpnServiceSuffix, VpnServiceSuffix, false)] // a longer package
    public void Process_matches_only_package_and_exact_suffix(string processName, string suffix, bool expected)
    {
        Assert.AreEqual(expected, AndroidProcessName.Is(processName, PackageName, suffix));
    }
}
