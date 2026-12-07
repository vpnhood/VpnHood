using VpnHood.AppHosting.Desktop.Daemon.Commands;
using VpnHood.AppLogic.App.WebHosting;
using VpnHood.AppLogic.Test.Daemon;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
public class RemoteAccessCommandTest
{
    public required TestContext TestContext { get; set; }
    private CancellationToken TestCt => TestContext.CancellationToken;

    [TestMethod]
    [DataRow(true, 0, true, 0)]
    [DataRow(false, 0, true, 0)]
    [DataRow(true, 1, true, 1)]
    [DataRow(true, 0, false, 1)]
    public async Task ResetPassword(bool isRunning, int stopExitCode, bool isAdministrator, int expectedExitCode)
    {
        var paths = new TestDesktopPaths("remote-reset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(paths.StoragePath);
        var passwordPath = RemoteAccessPassword.GetPath(paths.StoragePath);
        try {
            await File.WriteAllTextAsync(passwordPath, "existing password file", TestCt);
            await File.WriteAllTextAsync(passwordPath + ".new", "unfinished change", TestCt);
            var fileExistedAtStart = false;
            var instance = new TestInstanceController {
                Running = isRunning,
                StopExitCode = stopExitCode,
                OnStart = () => fileExistedAtStart = File.Exists(passwordPath)
            };
            var platform = new TestDesktopPlatform {
                Paths = paths,
                Instance = instance,
                IsUserAdministrator = isAdministrator
            };

            var command = RemoteAccessCommand.Create(platform);
            var result = await command.Parse(["reset-password"]).InvokeAsync(cancellationToken: TestCt);

            Assert.AreEqual(expectedExitCode, result);
            Assert.AreEqual(expectedExitCode != 0, File.Exists(passwordPath));
            Assert.AreEqual(expectedExitCode != 0, File.Exists(passwordPath + ".new"));
            Assert.AreEqual(isRunning, instance.Running);

            // started again only where it ran and its stop worked: a stop that failed left it running
            Assert.AreEqual(isRunning && stopExitCode == 0 && isAdministrator ? 1 : 0, instance.StartCount);
            if (isRunning && expectedExitCode == 0)
                Assert.IsFalse(fileExistedAtStart);
        }
        finally {
            Directory.Delete(paths.StoragePath, recursive: true);
        }
    }

    [TestMethod]
    public async Task Reset_refuses_a_daemon_running_outside_the_service_manager()
    {
        var paths = new TestDesktopPaths("remote-reset-" + Guid.NewGuid().ToString("N"));
        var platform = new TestDesktopPlatform { Paths = paths, Instance = new TestInstanceController { Running = false } };
        var passwordPath = RemoteAccessPassword.GetPath(paths.StoragePath);
        try {
            using var serviceLock = platform.TakeServiceLock();
            await File.WriteAllTextAsync(passwordPath, "existing password file", TestCt);
            var result = await RemoteAccessCommand.Create(platform).Parse(["reset-password"])
                .InvokeAsync(cancellationToken: TestCt);
            Assert.AreEqual(1, result);
            Assert.IsTrue(File.Exists(passwordPath));
        }
        finally {
            Directory.Delete(paths.StoragePath, recursive: true);
        }
    }

    [TestMethod]
    public async Task Reset_leaves_a_stopped_service_alone_during_gateway_maintenance()
    {
        var paths = new TestDesktopPaths("remote-reset-" + Guid.NewGuid().ToString("N"));
        var platform = new TestDesktopPlatform { Paths = paths, Instance = new TestInstanceController { Running = false } };
        var passwordPath = RemoteAccessPassword.GetPath(paths.StoragePath);
        Directory.CreateDirectory(paths.StoragePath);
        try {
            using var maintenance = File.Open(Path.Combine(paths.StoragePath, "service-maintenance.lock"),
                FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            await File.WriteAllTextAsync(passwordPath, "existing password file", TestCt);
            var result = await RemoteAccessCommand.Create(platform).Parse(["reset-password"])
                .InvokeAsync(cancellationToken: TestCt);
            Assert.AreEqual(1, result);
            Assert.IsTrue(File.Exists(passwordPath));
        }
        finally {
            Directory.Delete(paths.StoragePath, recursive: true);
        }
    }

    // The service manager says stopped while the old process still holds the service's lock: the reset waits for the
    // lock, the password untouched, and goes on once the process lets go. Released only after a refused try, so the
    // wait is what the test sees
    [TestMethod]
    public async Task Reset_waits_for_the_daemon_to_release_its_lock_after_the_manager_reports_stopped()
    {
        var paths = new TestDesktopPaths("remote-reset-" + Guid.NewGuid().ToString("N"));
        var instance = new TestInstanceController { Running = true };
        var platform = new TestDesktopPlatform { Paths = paths, Instance = instance };
        var passwordPath = RemoteAccessPassword.GetPath(paths.StoragePath);
        try {
            using var serviceLock = platform.TakeServiceLock();
            await File.WriteAllTextAsync(passwordPath, "existing password file", TestCt);
            var reset = RemoteAccessCommand.Create(platform).Parse(["reset-password"])
                .InvokeAsync(cancellationToken: TestCt);
            await platform.ServiceLockRefused.Task.WaitAsync(TimeSpan.FromSeconds(5), TestCt);
            Assert.IsFalse(reset.IsCompleted);
            Assert.IsTrue(File.Exists(passwordPath), "The password went while the old process held the lock.");
            serviceLock.Dispose();
            Assert.AreEqual(0, await reset.WaitAsync(TimeSpan.FromSeconds(5), TestCt));
            Assert.IsFalse(File.Exists(passwordPath));
            Assert.IsTrue(instance.Running);
        }
        finally {
            Directory.Delete(paths.StoragePath, recursive: true);
        }
    }

    // The service manager stops answering once the password is gone: the stop was confirmed, so the start is issued
    // without asking it first, and the reset says it could not see the start, the password cleared all the same
    [TestMethod]
    public async Task Reset_restarts_a_stopped_service_when_its_state_cannot_be_read()
    {
        var paths = new TestDesktopPaths("remote-reset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(paths.StoragePath);
        var passwordPath = RemoteAccessPassword.GetPath(paths.StoragePath);
        try {
            await File.WriteAllTextAsync(passwordPath, "existing password file", TestCt);
            var instance = new TestInstanceController { Running = true, IsRunningFails = () => !File.Exists(passwordPath) };
            var platform = new TestDesktopPlatform { Paths = paths, Instance = instance };

            var result = await RemoteAccessCommand.Create(platform).Parse(["reset-password"])
                .InvokeAsync(cancellationToken: TestCt);

            Assert.AreEqual(1, result, "A start the manager could not confirm was reported as done.");
            Assert.IsFalse(File.Exists(passwordPath));
            Assert.AreEqual(1, instance.StartCount, "The confirmed stop's service was not started again.");
        }
        finally {
            Directory.Delete(paths.StoragePath, recursive: true);
        }
    }

    // A service that never ran has no storage, so no password: nothing to clear, nothing stopped or started, and no
    // folder made for it
    [TestMethod]
    public async Task Reset_with_no_storage_changes_nothing()
    {
        var paths = new TestDesktopPaths("remote-reset-" + Guid.NewGuid().ToString("N"));
        var instance = new TestInstanceController { Running = true };
        var platform = new TestDesktopPlatform { Paths = paths, Instance = instance };
        Assert.IsFalse(Directory.Exists(paths.StoragePath));

        var result = await RemoteAccessCommand.Create(platform).Parse(["reset-password"])
            .InvokeAsync(cancellationToken: TestCt);

        Assert.AreEqual(0, result);
        Assert.IsFalse(Directory.Exists(paths.StoragePath), "The reset made the service's storage.");
        Assert.AreEqual(0, instance.StopCount);
        Assert.AreEqual(0, instance.StartCount);
    }
}
