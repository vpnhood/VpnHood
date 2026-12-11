using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.Api.WebHost.Listeners;

// Armed at the host's first start and never disarmed: a host that was stopped wants nothing, so a tick does nothing.
internal class WebHostWatchdog : IDisposable
{
    // one tick at a time: the timer's next one is let go while one reads a slow LAN, which a later one would pass; an
    // explicit tick waits for its turn
    private readonly AsyncLock _tickGate = new();
    private readonly IWebHostWatchdogTarget _target;
    private readonly Timer _timer;

    // a failure, as a LAN read that keeps failing, is said once until a tick works; only a tick, in the gate, uses it
    private bool _isFailing;

    public WebHostWatchdog(IWebHostWatchdogTarget target, TimeSpan interval)
    {
        _target = target;
        _timer = new Timer(OnTimer, null, interval, interval);
    }

    private void OnTimer(object? state)
    {
        _ = TryTick(CancellationToken.None);
    }

    public async Task TryTick(CancellationToken cancellationToken)
    {
        using var gate = await _tickGate.LockAsync(TimeSpan.Zero, cancellationToken).Vhc();
        if (gate.Succeeded)
            await Check(cancellationToken).Vhc();
    }

    public async Task Tick(CancellationToken cancellationToken)
    {
        using var gate = await _tickGate.LockAsync(cancellationToken).Vhc();
        await Check(cancellationToken).Vhc();
    }

    private async Task Check(CancellationToken cancellationToken)
    {
        try {
            await _target.CheckListeners(cancellationToken).Vhc();
            _isFailing = false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.Log(_isFailing ? LogLevel.Debug : LogLevel.Error, ex, "The web host's watchdog failed.");
            _isFailing = true;
        }
    }

    // The timer alone, which waits for nothing: a tick under way finds its host disposed when it comes back, and the
    // gate stays for it and for a tick that waits.
    public void Dispose()
    {
        _timer.Dispose();
    }
}
