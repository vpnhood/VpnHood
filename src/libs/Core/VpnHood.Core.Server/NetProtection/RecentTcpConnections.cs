using VpnHood.Net.Packets;

namespace VpnHood.Core.Server.NetProtection;

// The latest TCP connections an app began, as packets, to tell a connection's first data from what follows it, with no
// state to keep for each. A connection is its source port and the sequence number of its first data, one after its SYN's:
// two connections to different destinations may share a source port
internal sealed class RecentTcpConnections
{
    private readonly Lock _addLock = new();
    private ulong[] _connections = []; // replaced where it grows; a check reads it once
    private int _nextIndex;

    // it grows to the capacity where it has less, and then the oldest makes room
    public void Add(TcpPacket synPacket, int capacity)
    {
        var connection = GetConnection(synPacket.SourcePort, unchecked(synPacket.SequenceNumber + 1));
        lock (_addLock) {
            // an unanswered SYN comes again and again, and would push the others out
            var connections = _connections;
            if (connections.AsSpan().Contains(connection))
                return;

            // all it has stays, the oldest first, so that one still makes room first
            if (connections.Length < capacity) {
                var grown = new ulong[capacity];
                connections.AsSpan(_nextIndex).CopyTo(grown);
                connections.AsSpan(0, _nextIndex).CopyTo(grown.AsSpan(connections.Length - _nextIndex));
                _nextIndex = connections.Length;
                connections = grown;
            }

            connections[_nextIndex] = connection;
            _nextIndex = (_nextIndex + 1) % connections.Length;
            Volatile.Write(ref _connections, connections);
        }
    }

    // true for the data sent again too
    public bool IsFirstData(TcpPacket tcpPacket)
    {
        return Volatile.Read(ref _connections).AsSpan()
            .Contains(GetConnection(tcpPacket.SourcePort, tcpPacket.SequenceNumber));
    }

    private static ulong GetConnection(ushort sourcePort, uint firstDataNumber)
    {
        return (ulong)sourcePort << 32 | firstDataNumber;
    }
}
