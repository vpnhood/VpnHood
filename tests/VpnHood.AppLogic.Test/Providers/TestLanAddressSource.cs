using System.Net;
using VpnHood.AppLogic.Api.WebHost.Listeners;

namespace VpnHood.AppLogic.Test.Providers;

// The device's LAN as a test gives it: the addresses it has now, a read that fails, or a read held for the test's word
internal class TestLanAddressSource : ILanAddressSource
{
    private int _readCount;
    private TestHeldLanRead? _heldRead;

    public IReadOnlyList<IPAddress> Addresses { get; set; } = [];
    public Exception? Failure { get; set; }
    public int ReadCount => Volatile.Read(ref _readCount);

    // the next read, whoever makes it, waits for the test's word
    public TestHeldLanRead HoldNextRead()
    {
        var heldRead = new TestHeldLanRead();
        Volatile.Write(ref _heldRead, heldRead);
        return heldRead;
    }

    public Task<IReadOnlyList<IPAddress>> ReadLanAddresses()
    {
        Interlocked.Increment(ref _readCount);
        var heldRead = Interlocked.Exchange(ref _heldRead, null);
        if (heldRead != null)
            return heldRead.Read();

        return Failure != null
            ? Task.FromException<IReadOnlyList<IPAddress>>(Failure)
            : Task.FromResult(Addresses);
    }
}
