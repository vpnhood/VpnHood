using VpnHood.Core.Tunneling.Exceptions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Streams;

namespace VpnHood.Core.Server.NetProtection;

// A forwarded connection's stream to its destination, whose write fails where the app's first bytes are BitTorrent's, so
// its channel ends. The bytes are judged as they pass and none is held back or waited for: with SSH, SMTP or FTP the
// destination speaks first. It owns the stream under it: left open, that one's read would keep the channel from ending
internal sealed class BitTorrentBlockingStream(
    Stream sourceStream,
    BitTorrentBlocker bitTorrentBlocker,
    IpEndPointValue destinationEndPoint)
    : StreamDecoratorAsync(sourceStream, leaveOpen: false)
{
    private int _matchedLength; // how much of the handshake the app has sent; -1 once its bytes are judged no more

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_matchedLength >= 0)
            Verify(buffer.Span);

        return base.WriteAsync(buffer, cancellationToken);
    }

    // throws where the bytes are BitTorrent's
    private void Verify(ReadOnlySpan<byte> bytes)
    {
        // turned off meanwhile, the block leaves this connection alone, like those open already
        if (!bitTorrentBlocker.IsEnabled) {
            _matchedLength = -1;
            return;
        }

        var isFirst = _matchedLength == 0;
        if (CompletesHandshake(bytes)) {
            bitTorrentBlocker.ReportSign(IpProtocol.Tcp, destinationEndPoint);
            throw CreateException();
        }

        // an encrypted peer's first message comes whole in the first write, as its app waits for the other side's after it
        if (isFirst && !bitTorrentBlocker.VerifyFirstBytes(bytes, destinationEndPoint))
            throw CreateException();
    }

    private NetFilterException CreateException()
    {
        return new NetFilterException(
            $"BitTorrent is blocked on this server. Destination: {VhLogger.Format(destinationEndPoint)}");
    }

    // goes on from where the last write ended, as the handshake may come in pieces
    private bool CompletesHandshake(ReadOnlySpan<byte> bytes)
    {
        var rest = BitTorrentDetector.PeerHandshake[_matchedLength..];
        var length = Math.Min(rest.Length, bytes.Length);
        _matchedLength = bytes[..length].SequenceEqual(rest[..length]) ? _matchedLength + length : -1;
        return _matchedLength == BitTorrentDetector.PeerHandshake.Length;
    }
}
