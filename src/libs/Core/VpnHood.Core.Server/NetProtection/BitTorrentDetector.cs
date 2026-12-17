using System.Buffers.Binary;

namespace VpnHood.Core.Server.NetProtection;

// Knows BitTorrent by how its messages begin, whatever their ports. Add no check that reads a domain name or a URL, as
// one of a web tracker's requests would: the privacy policy says that the servers never do
internal static class BitTorrentDetector
{
    private const byte UtpStart = 0x41; // its type, a connection's start (4), and uTP's version, 1
    private const int UtpHeaderLength = 20;
    private const int TrackerConnectLength = 16;
    private const int EncryptionKeyLength = 96;
    private const int EncryptionPaddingMaxLength = 512;
    private const int RandomKeyMinValues = 60;

    // a TCP connection between peers: the length of the protocol's name, then the name
    public static ReadOnlySpan<byte> PeerHandshake => "\u0013BitTorrent protocol"u8;

    // a search for peers without a tracker (DHT, BEP 5), whose queries begin with the asker's ID; libtorrent's first ones,
    // by which an app joins the search, have a flag before it
    private static ReadOnlySpan<byte> DhtQuery => "d1:ad2:id20:"u8;
    private static ReadOnlySpan<byte> DhtJoinQuery => "d1:ad2:bsi1e2:id20:"u8;

    // a UDP tracker's connect (BEP 15): the protocol's ID, then the action, 0
    private static ReadOnlySpan<byte> TrackerConnect =>
        [0x00, 0x00, 0x04, 0x17, 0x27, 0x10, 0x19, 0x80, 0x00, 0x00, 0x00, 0x00];

    public static bool MatchesTcp(ReadOnlySpan<byte> payload)
    {
        return payload.StartsWith(PeerHandshake);
    }

    public static bool MatchesUdp(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
            return false;

        // by its first byte, where nearly every other packet ends
        return payload[0] switch {
            (byte)'d' => payload.StartsWith(DhtQuery) || payload.StartsWith(DhtJoinQuery),
            0x00 => payload.Length >= TrackerConnectLength && payload.StartsWith(TrackerConnect),
            UtpStart => IsUtpStart(payload),
            _ => false
        };
    }

    // Whether a connection's first message may be an encrypted peer's (Message Stream Encryption): a random key of 96 bytes,
    // then up to 512 random bytes of padding, and nothing more before the other side's. Another app's encrypted protocol
    // may begin so too
    public static bool MayBeEncryptedPeer(ReadOnlySpan<byte> payload)
    {
        if (payload.Length is < EncryptionKeyLength or > EncryptionKeyLength + EncryptionPaddingMaxLength)
            return false;

        // TLS's hello is half random too
        if (payload[0] == 0x16 && payload[1] == 0x03)
            return false;

        return CountValues(payload[..EncryptionKeyLength]) >= RandomKeyMinValues;
    }

    // How many of the 256 values the bytes have. Of 96 random ones about 80, and fewer than 60 not once in a billion; a
    // text or a message with fields has far fewer
    private static int CountValues(ReadOnlySpan<byte> bytes)
    {
        Span<bool> isSeen = stackalloc bool[256];
        isSeen.Clear();
        foreach (var value in bytes)
            isSeen[value] = true;

        return isSeen.Count(true);
    }

    // A connection's start over uTP (BEP 29), which peers use in place of TCP: the header alone, with no extension, no
    // time difference to tell yet and nothing to acknowledge. Its connection's ID and its time are never 0 but by chance:
    // asking for them spares another protocol's 20 bytes that are mostly zeros, such as a short text or round numbers. Its
    // sequence number is left out: the specification says 1, and the apps send a random one
    private static bool IsUtpStart(ReadOnlySpan<byte> payload)
    {
        return payload.Length == UtpHeaderLength &&
               payload[1] == 0 &&
               BinaryPrimitives.ReadUInt16BigEndian(payload[2..]) != 0 &&
               BinaryPrimitives.ReadUInt32BigEndian(payload[4..]) != 0 &&
               BinaryPrimitives.ReadUInt32BigEndian(payload[8..]) == 0 &&
               BinaryPrimitives.ReadUInt16BigEndian(payload[18..]) == 0;
    }
}
