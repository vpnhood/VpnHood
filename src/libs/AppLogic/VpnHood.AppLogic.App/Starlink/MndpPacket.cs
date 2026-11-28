using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;

namespace VpnHood.AppLogic.App.Starlink;

// An MNDP packet: a header of 4 bytes (2 of header, 2 of sequence), then fields of a type (2 bytes, big-endian), a
// length (2 bytes, big-endian) and the value. The request is the header alone, all zeros.
internal static class MndpPacket
{
    public const int HeaderLength = 4;
    private const int FieldHeaderLength = 4;
    private const ushort MacAddressType = 1;
    private const ushort IdentityType = 5;
    private const ushort VersionType = 7;
    private const ushort BoardType = 12;
    private const ushort InterfaceNameType = 16;
    private const int MacAddressLength = 6;

    // The router a packet describes, or null for one that is no router's answer: the request, ours included, which
    // comes back to us, or a packet with no MAC address, which every router's answer has. A field cut short ends the
    // packet; the fields before it count. Fields not listed here, as the uptime, are skipped.
    public static MndpRouter? Parse(ReadOnlySpan<byte> packet, IPAddress senderAddress)
    {
        if (packet.Length <= HeaderLength)
            return null;

        PhysicalAddress? macAddress = null;
        string? identity = null, version = null, board = null, interfaceName = null;
        var offset = HeaderLength;
        while (offset + FieldHeaderLength <= packet.Length) {
            var type = BinaryPrimitives.ReadUInt16BigEndian(packet[offset..]);
            var length = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 2)..]);
            offset += FieldHeaderLength;
            if (offset + length > packet.Length)
                break;

            var value = packet.Slice(offset, length);
            offset += length;
            switch (type) {
                case MacAddressType when length == MacAddressLength:
                    macAddress = new PhysicalAddress(value.ToArray());
                    break;

                case IdentityType:
                    identity = ReadText(value);
                    break;

                case VersionType:
                    version = ReadText(value);
                    break;

                case BoardType:
                    board = ReadText(value);
                    break;

                case InterfaceNameType:
                    interfaceName = ReadText(value);
                    break;
            }
        }

        if (macAddress == null)
            return null;

        return new MndpRouter {
            MacAddress = macAddress,
            IpAddress = senderAddress.Equals(IPAddress.Any) ? null : senderAddress,
            Identity = identity,
            Board = board,
            Version = version,
            InterfaceName = interfaceName
        };
    }

    // the request: the header, all zeros, to which every router on the link answers
    public static byte[] CreateRequest()
    {
        return new byte[HeaderLength];
    }

    private static string? ReadText(ReadOnlySpan<byte> value)
    {
        var text = Encoding.UTF8.GetString(value).TrimEnd('\0').Trim();
        return text.Length > 0 ? text : null;
    }
}
