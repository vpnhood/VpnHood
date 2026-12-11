using VpnHood.AppLogic.App.InstalledApps;
using VpnHood.Core.Client.Devices.Abstractions;
using VpnHood.Test.Device;

namespace VpnHood.AppLogic.Test.Tests;

// The device's installed apps, one build for every caller until the app comes back to the front, where the person may
// have installed or removed one.
[TestClass]
public class InstalledAppsCacheTest : TestAppBase
{
    [TestMethod]
    public async Task Callers_at_once_share_one_build_and_a_cancel_ends_only_its_own_wait()
    {
        var builds = new HeldBuilds();
        using var device = CreateDevice(builds);
        var cache = new InstalledAppsCache(device);

        using var canceledCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var first = cache.Get(TestCt);
        var canceled = cache.Get(canceledCts.Token);
        await canceledCts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => canceled);

        IReadOnlyList<DeviceAppInfo> apps = [CreateAppInfo("com.example.one")];
        builds.End(0, apps);
        Assert.AreSame(apps, await first);
        Assert.AreSame(apps, await cache.Get(TestCt));
        Assert.AreEqual(1, builds.Count);
    }

    [TestMethod]
    public async Task A_build_that_failed_or_ran_out_of_time_is_tried_again()
    {
        var builds = new HeldBuilds();
        using var device = CreateDevice(builds);
        var cache = new InstalledAppsCache(device);

        var failed = cache.Get(TestCt);
        builds.Fail(0, new IOException("Test: the device could not list its apps."));
        await Assert.ThrowsAsync<IOException>(() => failed);

        var timedOut = cache.Get(TestCt);
        builds.Fail(1, new OperationCanceledException("Test: the build's own time ran out."));
        await Assert.ThrowsAsync<OperationCanceledException>(() => timedOut);

        IReadOnlyList<DeviceAppInfo> apps = [CreateAppInfo("com.example.one")];
        var retried = cache.Get(TestCt);
        builds.End(2, apps);
        Assert.AreSame(apps, await retried);
        Assert.AreEqual(3, builds.Count);
    }

    [TestMethod]
    public async Task A_resume_during_a_build_gives_the_next_caller_a_new_one_whichever_ends_last()
    {
        var builds = new HeldBuilds();
        using var device = CreateDevice(builds);
        var cache = new InstalledAppsCache(device);

        var beforeResume = cache.Get(TestCt);
        cache.Invalidate();
        var afterResume = cache.Get(TestCt);
        Assert.AreEqual(2, builds.Count);

        // the newer build ends first, the older one last: each serves its own callers, and the cache keeps the newer
        IReadOnlyList<DeviceAppInfo> olderApps = [CreateAppInfo("com.example.removed")];
        IReadOnlyList<DeviceAppInfo> newerApps = [CreateAppInfo("com.example.installed")];
        builds.End(1, newerApps);
        builds.End(0, olderApps);
        Assert.AreSame(olderApps, await beforeResume);
        Assert.AreSame(newerApps, await afterResume);
        Assert.AreSame(newerApps, await cache.Get(TestCt));
        Assert.AreEqual(2, builds.Count);
    }

    private TestDevice CreateDevice(HeldBuilds builds)
    {
        return new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) { InstalledAppsHandler = builds.Start };
    }

    private static DeviceAppInfo CreateAppInfo(string appId)
    {
        return new DeviceAppInfo { AppId = appId, AppName = appId, IconPng = "" };
    }

    // the device's builds, each held until the test ends it
    private sealed class HeldBuilds
    {
        private readonly List<TaskCompletionSource<IReadOnlyList<DeviceAppInfo>>> _builds = [];

        public int Count {
            get {
                lock (_builds)
                    return _builds.Count;
            }
        }

        public Task<IReadOnlyList<DeviceAppInfo>> Start(CancellationToken cancellationToken)
        {
            var build = new TaskCompletionSource<IReadOnlyList<DeviceAppInfo>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            lock (_builds)
                _builds.Add(build);

            return build.Task;
        }

        public void End(int index, IReadOnlyList<DeviceAppInfo> apps) => Get(index).SetResult(apps);
        public void Fail(int index, Exception exception) => Get(index).SetException(exception);

        private TaskCompletionSource<IReadOnlyList<DeviceAppInfo>> Get(int index)
        {
            lock (_builds)
                return _builds[index];
        }
    }
}
