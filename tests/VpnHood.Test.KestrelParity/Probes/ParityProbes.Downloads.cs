using VpnHood.Test.KestrelParity.Probing;
using VpnHood.Test.KestrelParity.Servers;

namespace VpnHood.Test.KestrelParity.Probes;

internal static partial class ParityProbes
{
    // A downloaded file, its reply whole with its body. One that keeps the connection, as Kestrel keeps it, takes the
    // connection's next request too; one that closes it is the download alone and the connection's end, as a request
    // sent after it races the close, which may take it or reset it on either server
    private static IReadOnlyList<Probe> Downloads() => [
        Sequence("download-keep-alive", tls: true,
            t => [Simple(t, "GET", ParityDownload.Path), Simple(t, "GET", "/")]),
        Tls("download-close", t => Simple(t, "GET", ParityDownload.Path, "Connection: close\r\n")),
        Tls("download-http10", _ => $"GET {ParityDownload.Path} HTTP/1.0\r\n\r\n"),
        Sequence("download-http10-keep-alive", tls: true,
            _ => [$"GET {ParityDownload.Path} HTTP/1.0\r\nConnection: keep-alive\r\n\r\n", Get("x")])
    ];
}
