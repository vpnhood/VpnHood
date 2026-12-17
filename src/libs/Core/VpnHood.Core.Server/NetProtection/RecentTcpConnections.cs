using VpnHood.Net.Packets;

namespace VpnHood.Core.Server.NetProtection;

// The latest TCP connections an app began, as packets, to tell a connection's first data from what follows it, with no
// state to keep for each. A connection is its source port and the sequence number of its first data, one after its SYN's:
// two connections to different destinations may share a source port
internal sealed class RecentTcpConnections
{
    // 8 KB. With eight torrent apps at once, at most 262 others began between a connection's start and its first data
    private readonly ulong[] _connections = new ulong[1024];
    private int _addedCount;

    public void Add(TcpPacket synPacket)
    {
        // an unanswered SYN comes again and again, and would push the others out
        var connection = GetConnection(synPacket.SourcePort, unchecked(synPacket.SequenceNumber + 1));
        if (_connections.AsSpan().Contains(connection))
            return;

        var index = unchecked((uint)Interlocked.Increment(ref _addedCount)) % _connections.Length;
        Volatile.Write(ref _connections[index], connection);
    }

    // true for the data sent again too
    public bool IsFirstData(TcpPacket tcpPacket)
    {
        return _connections.AsSpan().Contains(GetConnection(tcpPacket.SourcePort, tcpPacket.SequenceNumber));
    }

    private static ulong GetConnection(ushort sourcePort, uint firstDataNumber)
    {
        return (ulong)sourcePort << 32 | firstDataNumber;
    }
}
