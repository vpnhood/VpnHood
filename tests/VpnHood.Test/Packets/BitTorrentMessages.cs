using System.Security.Cryptography;

namespace VpnHood.Test.Packets;

// What a torrent app sends first, written from the specifications and a capture of real apps, not from the server's own
// patterns
public static class BitTorrentMessages
{
    // BEP 3: 19, the protocol's name, 8 reserved bytes, the torrent's hash and the peer's ID
    public static ReadOnlyMemory<byte> PeerHandshake { get; } = (byte[]) [
        19, .. "BitTorrent protocol"u8, .. new byte[8], .. "mnopqrstuvwxyz123456"u8, .. "-LT2090-abcdefghijkl"u8
    ];

    // BEP 5's own example of a query
    public static ReadOnlyMemory<byte> DhtPing { get; } =
        "d1:ad2:id20:abcdefghij0123456789e1:q4:ping1:t2:aa1:y1:qe"u8.ToArray();

    // qBittorrent's first queries, which libtorrent marks so
    public static ReadOnlyMemory<byte> DhtJoinPing { get; } =
        "d1:ad2:bsi1e2:id20:abcdefghij0123456789e1:q4:ping1:t2:aa1:y1:qe"u8.ToArray();

    // BEP 15: the protocol's ID, the action 0 and the transaction's ID
    public static ReadOnlyMemory<byte> TrackerConnect { get; } =
        Convert.FromHexString("0000041727101980" + "00000000" + "A1B2C3D4");

    // BEP 29: the type 4 and the version 1, no extension, the connection's ID, the time, no difference yet, the window, a
    // sequence number as the apps choose it, at random, and nothing to acknowledge
    public static ReadOnlyMemory<byte> UtpStart { get; } =
        Convert.FromHexString("41" + "00" + "3039" + "01020304" + "00000000" + "00100000" + "7A31" + "0000");

    // Message Stream Encryption: a random key of 96 bytes, then up to 512 random bytes of padding. Never TLS's first byte:
    // with TLS's second one after it, as one key in 65,536 has both, the server takes it for TLS
    public static ReadOnlyMemory<byte> CreateEncryptedStart(int paddingLength = 100)
    {
        var message = RandomNumberGenerator.GetBytes(96 + paddingLength);
        message[0] |= 0x80;
        return message;
    }
}
