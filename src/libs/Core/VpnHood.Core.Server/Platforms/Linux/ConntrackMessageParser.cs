using System.Buffers.Binary;
using System.Runtime.InteropServices;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Core.Server.NatMappings;

namespace VpnHood.Core.Server.Platforms.Linux;

// Reads conntrack's netlink messages of new connections: a netlink header, nfgenmsg, then attributes, each a length, a
// type and a payload, aligned to 4 bytes; the two tuples nest theirs. Lengths and types are in the host's byte order,
// addresses and ports in the network's.
internal static class ConntrackMessageParser
{
    // conntrack's message of a new connection: IPCTNL_MSG_CT_NEW (0) of the subsystem NFNL_SUBSYS_CTNETLINK (1)
    private const ushort ConntrackNewMessageType = 1 << 8;
    private const int NetlinkHeaderSize = 16;
    private const int NetfilterHeaderSize = 4;
    private const ushort AttributeTypeMask = 0x3FFF; // drops NLA_F_NESTED and NLA_F_NET_BYTEORDER
    private const ushort TupleOriginal = 1; // CTA_TUPLE_ORIG
    private const ushort TupleReply = 2; // CTA_TUPLE_REPLY
    private const ushort TupleIp = 1; // CTA_TUPLE_IP
    private const ushort TupleProto = 2; // CTA_TUPLE_PROTO
    private const ushort IpV4Source = 1; // CTA_IP_V4_SRC
    private const ushort IpV4Destination = 2; // CTA_IP_V4_DST
    private const ushort IpV6Source = 3; // CTA_IP_V6_SRC
    private const ushort IpV6Destination = 4; // CTA_IP_V6_DST
    private const ushort ProtoNumber = 1; // CTA_PROTO_NUM
    private const ushort ProtoSourcePort = 2; // CTA_PROTO_SRC_PORT
    private const ushort ProtoDestinationPort = 3; // CTA_PROTO_DST_PORT

    /// <summary>
    /// Reads the TCP and UDP connections that conntrack's messages of new connections tell, in their order.
    /// </summary>
    /// <param name="data">One read of the netlink socket: one or more messages.</param>
    /// <param name="createdTime">The time the mappings are given, as the messages carry none.</param>
    /// <returns>The mappings, of any source; other messages and protocols are skipped, and a cut message ends the read.</returns>
    public static List<NatMapping> Parse(ReadOnlySpan<byte> data, DateTime createdTime)
    {
        var mappings = new List<NatMapping>();
        while (data.Length >= NetlinkHeaderSize) {
            var length = (int)MemoryMarshal.Read<uint>(data);
            if (length < NetlinkHeaderSize || length > data.Length)
                break;

            var type = MemoryMarshal.Read<ushort>(data[4..]);
            if (type == ConntrackNewMessageType && length >= NetlinkHeaderSize + NetfilterHeaderSize &&
                TryParseMapping(data[(NetlinkHeaderSize + NetfilterHeaderSize)..length], createdTime, out var mapping))
                mappings.Add(mapping);

            var next = Align(length);
            if (next >= data.Length)
                break;

            data = data[next..];
        }

        return mappings;
    }

    private static bool TryParseMapping(ReadOnlySpan<byte> attributes, DateTime createdTime, out NatMapping mapping)
    {
        mapping = default;
        if (!TryFindAttribute(attributes, TupleOriginal, out var original) ||
            !TryFindAttribute(attributes, TupleReply, out var reply) ||
            !TryParseTuple(original, out var originalTuple) ||
            !TryParseTuple(reply, out var replyTuple))
            return false;

        if (originalTuple.Protocol is not (IpProtocol.Tcp or IpProtocol.Udp))
            return false;

        // the reply comes from where the connection really went, should a host's rule have redirected it, back to the
        // source the NAT gave it
        mapping = new NatMapping(
            Protocol: originalTuple.Protocol,
            SourceEndPoint: originalTuple.Source,
            MappedEndPoint: replyTuple.Destination,
            DestinationEndPoint: replyTuple.Source,
            CreatedTime: createdTime);
        return true;
    }

    private static bool TryParseTuple(ReadOnlySpan<byte> tuple, out ConntrackTuple result)
    {
        result = default;
        if (!TryFindAttribute(tuple, TupleIp, out var ip) || !TryFindAttribute(tuple, TupleProto, out var proto) ||
            !TryParseAddresses(ip, out var source, out var destination))
            return false;

        if (!TryFindAttribute(proto, ProtoNumber, out var number) || number.Length < 1 ||
            !TryFindAttribute(proto, ProtoSourcePort, out var sourcePort) || sourcePort.Length < 2 ||
            !TryFindAttribute(proto, ProtoDestinationPort, out var destinationPort) || destinationPort.Length < 2)
            return false;

        result = new ConntrackTuple(
            Protocol: (IpProtocol)number[0],
            Source: new IpEndPointValue(source, BinaryPrimitives.ReadUInt16BigEndian(sourcePort)),
            Destination: new IpEndPointValue(destination, BinaryPrimitives.ReadUInt16BigEndian(destinationPort)));
        return true;
    }

    private static bool TryParseAddresses(ReadOnlySpan<byte> ip, out IpAddressValue source,
        out IpAddressValue destination)
    {
        if (TryFindAttribute(ip, IpV4Source, out var v4Source) && v4Source.Length == 4 &&
            TryFindAttribute(ip, IpV4Destination, out var v4Destination) && v4Destination.Length == 4) {
            source = new IpAddressValue(v4Source);
            destination = new IpAddressValue(v4Destination);
            return true;
        }

        if (TryFindAttribute(ip, IpV6Source, out var v6Source) && v6Source.Length == 16 &&
            TryFindAttribute(ip, IpV6Destination, out var v6Destination) && v6Destination.Length == 16) {
            source = new IpAddressValue(v6Source);
            destination = new IpAddressValue(v6Destination);
            return true;
        }

        source = default;
        destination = default;
        return false;
    }

    // the payload of the first attribute of the type among those that follow one another in the data
    private static bool TryFindAttribute(ReadOnlySpan<byte> data, ushort type, out ReadOnlySpan<byte> payload)
    {
        while (data.Length >= 4) {
            var length = MemoryMarshal.Read<ushort>(data);
            if (length < 4 || length > data.Length)
                break;

            if ((MemoryMarshal.Read<ushort>(data[2..]) & AttributeTypeMask) == type) {
                payload = data[4..length];
                return true;
            }

            var next = Align(length);
            if (next >= data.Length)
                break;

            data = data[next..];
        }

        payload = default;
        return false;
    }

    private static int Align(int length) => (length + 3) & ~3;
}
