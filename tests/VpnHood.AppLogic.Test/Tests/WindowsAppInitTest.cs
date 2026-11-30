using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.WindowsTun;
using VpnHood.Test.Device;

namespace VpnHood.AppLogic.Test.Tests;

// A start of the Windows app that fails lets go of what it took, so the head's next try in the process starts: the
// single-instance lock, and the registration, which would hand that try a wrapper with no app in it.
[TestClass]
[DoNotParallelize] // the process's one Windows app (VpnHoodWindowsApp.Instance)
public class WindowsAppInitTest : TestAppBase
{
    private VpnHoodWindowsAppPaths CreatePaths()
    {
        var root = Path.Combine(TestAppHelper.WorkingPath, "windows-app-" + Guid.CreateVersion7());
        return new VpnHoodWindowsAppPaths {
            StoragePath = Path.Combine(root, "storage"),
            LockFolderPath = Path.Combine(root, "lock")
        };
    }

    private static AppInitParams CreateInitParams(Func<AppOptionsContext, AppOptions> appOptionsFactory)
    {
        return new AppInitParams {
            AppId = "com.vpnhood.test.windows-app",
            AppName = "VpnHoodTest",
            AppVersion = new Version(1, 0),
            AppOptionsFactory = appOptionsFactory
        };
    }

    // the app owns the device only once it is made: a start that failed leaves it to the caller
    private TestDevice CreateDevice() => new(TestAppHelper, _ => new TestNullVpnAdapter());

    // the start that failed kept the lock, so the next one in the process met it as another instance of the app
    [TestMethod]
    public async Task A_start_whose_options_failed_lets_go_of_the_lock()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows only: the Windows app.");

        var paths = CreatePaths();
        using (var device = CreateDevice())
            Assert.ThrowsExactly<InvalidOperationException>(() => VpnHoodWindowsApp.Init(
                CreateInitParams(_ => throw new InvalidOperationException("The head's options failed.")), paths, device));

        await using var app = VpnHoodWindowsApp.Init(CreateInitParams(_ => TestAppHelper.CreateAppOptions()), paths,
            CreateDevice());
        Assert.AreSame(app, VpnHoodWindowsApp.Instance);
    }

    // the wrapper registered as it was made, before its app, so a start whose app failed left it registered, and the
    // next try in the process was handed it, with no app in it
    [TestMethod]
    public async Task A_start_whose_app_failed_leaves_nothing_registered()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows only: the Windows app.");

        var paths = CreatePaths();
        var badOptions = TestAppHelper.CreateAppOptions();
        badOptions.AccessKeys = ["not an access key"];
        using (var device = CreateDevice())
            Assert.Throws<Exception>(() => VpnHoodWindowsApp.Init(CreateInitParams(_ => badOptions), paths, device));
        Assert.IsFalse(VpnHoodWindowsApp.IsInit, "A start whose app failed left its wrapper registered.");

        await using var app = VpnHoodWindowsApp.Init(CreateInitParams(_ => TestAppHelper.CreateAppOptions()), paths,
            CreateDevice());
        Assert.AreSame(app, VpnHoodWindowsApp.Instance);
    }
}
