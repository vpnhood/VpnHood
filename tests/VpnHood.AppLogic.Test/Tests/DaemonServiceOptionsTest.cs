using System.CommandLine;
using VpnHood.AppLogic.Test.Daemon;
using VpnHood.AppHosting.Desktop.Daemon.Commands;

namespace VpnHood.AppLogic.Test.Tests;

// The daemon's options for a box with no screen, as a router's init script gives them: each reaches the platform's
// factory as given, on its own, so neither can stand in for the other.
[TestClass]
[DoNotParallelize] // the daemon adds its console to the process's one logger
public class DaemonServiceOptionsTest : TestAppBase
{
    [TestMethod]
    [DataRow(new string[] { }, false, false)]
    [DataRow(new[] { "--remote-access" }, true, false)]
    [DataRow(new[] { "--gateway" }, false, true)]
    [DataRow(new[] { "--remote-access", "--gateway" }, true, true)]
    public async Task The_daemons_options_reach_its_platform_as_given(string[] args, bool isRemoteAccessKept,
        bool isGateway)
    {
        // a factory with no app to give: the daemon ends at once, after handing it the options
        var factory = new TestDaemonHostFactory();
        await DaemonCommand.Create(new TestDesktopPlatform { DaemonHostFactory = factory }).Parse(args)
            .InvokeAsync(new InvocationConfiguration { ProcessTerminationTimeout = null }, TestCt);

        var options = factory.ServiceOptions ?? throw new AssertFailedException("The daemon built no service.");
        Assert.AreEqual(isRemoteAccessKept, options.IsRemoteAccessKept);
        Assert.AreEqual(isGateway, options.IsGateway);
    }
}
