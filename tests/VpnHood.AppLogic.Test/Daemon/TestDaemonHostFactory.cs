using VpnHood.AppHosting.Desktop.Daemon.Platform;
using VpnHood.AppHosting.Desktop.Platform;

namespace VpnHood.AppLogic.Test.Daemon;

// A platform's app: the daemon's, as the test builds it, which a connection never builds. It keeps the options the
// daemon's command line gave, for a test to read.
internal sealed class TestDaemonHostFactory(IAppDaemonHost? service = null) : IAppDaemonHostFactory
{
    public DaemonServiceOptions? ServiceOptions { get; private set; }

    public IAppDaemonHost CreateService(DaemonServiceOptions options)
    {
        ServiceOptions = options;
        return service ?? throw new NotSupportedException();
    }

    public IAppDaemonHost CreateDev(string storagePath) => throw new NotSupportedException();
}
