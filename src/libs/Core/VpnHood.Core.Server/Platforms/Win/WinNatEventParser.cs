using System.Buffers.Binary;
using VpnHood.Core.Server.NatMappings;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.Core.Server.Platforms.Win;

// Reads WinNAT's event of a session it made (Microsoft-Windows-WinNat, event 1001): the internal addresses' length, the
// internal source and destination, the external addresses' length, the external source and destination, then the
// protocol, each number in the host's byte order. An address is a SOCKADDR, its port and address in the network's
// order. A later version adds fields after these, so they are read and the rest is left.
internal static class WinNatEventParser
{
    private const ushort AfInet = 2; // AF_INET
    private const ushort AfInet6 = 23; // AF_INET6 on Windows

    /// <summary>
    /// Reads the TCP or UDP connection that WinNAT's event of a new session tells.
    /// </summary>
    /// <param name="data">The event's data.</param>
    /// <param name="createdTime">The event's time.</param>
    /// <returns>The mapping, of any source; <see langword="null"/> for another protocol.</returns>
    /// <exception cref="InvalidDataException">The data is not as WinNAT's event has it.</exception>
    public static NatMapping? Parse(ReadOnlySpan<byte> data, DateTime createdTime)
    {
        var offset = 0;
        var internalLength = ReadLength(data, ref offset);
        var source = ReadEndPoint(data, ref offset, internalLength);
        ReadEndPoint(data, ref offset, internalLength);
        var externalLength = ReadLength(data, ref offset);
        var mapped = ReadEndPoint(data, ref offset, externalLength);
        var destination = ReadEndPoint(data, ref offset, externalLength);
        var protocol = (IpProtocol)ReadLength(data, ref offset);
        if (protocol is not (IpProtocol.Tcp or IpProtocol.Udp))
            return null;

        return new NatMapping(
            Protocol: protocol,
            SourceEndPoint: source,
            MappedEndPoint: mapped,
            DestinationEndPoint: destination,
            CreatedTime: createdTime);
    }

    private static int ReadLength(ReadOnlySpan<byte> data, ref int offset)
    {
        var value = BinaryPrimitives.ReadInt32LittleEndian(GetField(data, offset, 4));
        offset += 4;
        return value;
    }

    private static IpEndPointValue ReadEndPoint(ReadOnlySpan<byte> data, ref int offset, int length)
    {
        var address = GetField(data, offset, length);
        offset += length;
        var family = BinaryPrimitives.ReadUInt16LittleEndian(GetField(address, 0, 2));
        var port = BinaryPrimitives.ReadUInt16BigEndian(GetField(address, 2, 2));
        return family switch {
            AfInet => new IpEndPointValue(new IpAddressValue(GetField(address, 4, 4)), port),
            AfInet6 => new IpEndPointValue(new IpAddressValue(GetField(address, 8, 16)), port),
            _ => throw new InvalidDataException($"WinNAT's session event has an address of family {family}.")
        };
    }

    private static ReadOnlySpan<byte> GetField(ReadOnlySpan<byte> data, int offset, int length)
    {
        if (length < 0 || offset + length > data.Length)
            throw new InvalidDataException("WinNAT's session event is shorter than its fields.");

        return data.Slice(offset, length);
    }
}
