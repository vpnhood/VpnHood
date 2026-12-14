using VpnHood.Test.KestrelParity.Probing;
using VpnHood.Test.KestrelParity.Servers;

namespace VpnHood.Test.KestrelParity.Probes;

internal static partial class ParityProbes
{
    // Our server runs its speed test, which answers only a request that names its key: one that names another, a part
    // of it, its address in another case or none at all must meet the 401 Kestrel gives any path, the connection too
    private static IReadOnlyList<Probe> SpeedTests() => [
        Sequence("speedtest-no-key", tls: true,
            t => [Simple(t, "GET", "/speedtest/"), Simple(t, "GET", "/speedtest")]),
        Sequence("speedtest-wrong-key", tls: true,
            t => [Simple(t, "GET", $"/speedtest/{ParitySpeedTest.WrongKey}/"), Simple(t, "GET", "/")]),
        Tls("speedtest-key-prefix", t => Simple(t, "GET", $"/speedtest/{ParitySpeedTest.Key[..^1]}/ping")),
        Tls("speedtest-key-case",
            t => Simple(t, "GET", $"/speedtest/{ParitySpeedTest.Key.ToUpperInvariant()}/download?bytes=1")),
        Tls("speedtest-wrong-key-upload",
            t => Simple(t, "POST", $"/speedtest/{ParitySpeedTest.WrongKey}/upload", "Content-Length: 3\r\n") + "abc"),
        Tls("speedtest-wrong-key-expect", t => Simple(t, "POST", $"/speedtest/{ParitySpeedTest.WrongKey}/upload",
            "Content-Length: 3\r\nExpect: 100-continue\r\n"))
    ];
}
