using VpnHood.Core.Client.Devices.Abstractions;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.App.InstalledApps;

// Every caller shares one build, the app's page and a paired browser's alike, until the app returns
// to the foreground, the only moment the user could have installed or removed an app; a build that
// failed is tried again. A caller's cancel ends only its own wait.
internal sealed class InstalledAppsCache(IDevice device)
{
    // The build serves every caller, so no caller's cancel ends it: a limit of its own ends only one that hangs, as the
    // first build of a device with many apps loads every icon
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(5);
    private readonly Lock _lock = new();
    private Task<IReadOnlyList<DeviceAppInfo>>? _build;

    public Task<IReadOnlyList<DeviceAppInfo>> Get(CancellationToken cancellationToken)
    {
        return GetBuild().WaitAsync(cancellationToken);
    }

    // The platform's resume hook calls it, so it stays cheap and never blocks. A build under way still serves its own
    // callers; the next caller gets a new one
    public void Invalidate()
    {
        lock (_lock)
            _build = null;
    }

    private Task<IReadOnlyList<DeviceAppInfo>> GetBuild()
    {
        lock (_lock) {
            // the build outlives its first caller: it serves every caller after it
            if (_build is not { IsFaulted: false, IsCanceled: false })
                _build = Build();
            return _build;
        }
    }

    private async Task<IReadOnlyList<DeviceAppInfo>> Build()
    {
        using var timeoutCts = new CancellationTokenSource(BuildTimeout);
        return await device.GetInstalledApps(timeoutCts.Token).Vhc();
    }
}
