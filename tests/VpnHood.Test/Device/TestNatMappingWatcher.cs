using System.Collections.Concurrent;
using VpnHood.Core.Server.NatMappings;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.Test.Device;

// a NAT whose mappings and failures the test makes, on the watcher's own base, so its filter, stop and retry run as
// they do on a server
internal sealed class TestNatMappingWatcher(IReadOnlyList<IpNetwork> sourceNetworks)
    : NatMappingWatcher(sourceNetworks)
{
    private readonly BlockingCollection<object> _items = new();
    private int _watchCount;
    private int _dispatchCount;

    public int WatchCount => Volatile.Read(ref _watchCount);
    public int DispatchCount => Volatile.Read(ref _dispatchCount);

    // while set, a mapping read but not told yet waits for it, as a run's may when a stop comes; Held says one does
    public SemaphoreSlim? Hold { get; set; }
    public ManualResetEventSlim Held { get; } = new();

    public void Add(NatMapping mapping) => _items.Add(mapping);
    public void Fail(Exception exception) => _items.Add(exception);

    protected override void Watch(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _watchCount);
        OnWatchStarted();
        foreach (var item in _items.GetConsumingEnumerable(cancellationToken)) {
            if (item is Exception exception)
                throw exception;

            // no token: the held mapping goes on after its run's stop
            if (Hold is { } hold) {
                Held.Set();
                hold.Wait(TimeSpan.FromSeconds(30));
            }

            OnMappingAdded((NatMapping)item, cancellationToken);
            Interlocked.Increment(ref _dispatchCount);
        }
    }
}
