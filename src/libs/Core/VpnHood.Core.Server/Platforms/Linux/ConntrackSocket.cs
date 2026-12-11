using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using VpnHood.Net.Toolkit.Exceptions;

namespace VpnHood.Core.Server.Platforms.Linux;

// A netlink socket that receives conntrack's events of new connections. It needs root. Netlink drops every event once
// the socket's queue overflows, until the queue is read empty, so the queue is large and the reader keeps up.
[SuppressMessage("ReSharper", "IdentifierTypo")]
[SuppressMessage("ReSharper", "InconsistentNaming")]
internal sealed class ConntrackSocket : IDisposable
{
    private const int AfNetlink = 16; // AF_NETLINK
    private const int SockRaw = 3; // SOCK_RAW
    private const int SockCloexec = 0x80000; // SOCK_CLOEXEC
    private const int NetlinkNetfilter = 12; // NETLINK_NETFILTER, conntrack's netlink protocol among netfilter's
    private const uint NfNetlinkConntrackNew = 1; // NF_NETLINK_CONNTRACK_NEW, the group of new connections
    private const int SolSocket = 1; // SOL_SOCKET
    private const int SoRcvbuf = 8; // SO_RCVBUF, up to rmem_max
    private const int SoRcvbufforce = 33; // SO_RCVBUFFORCE, past rmem_max, with CAP_NET_ADMIN
    private const short Pollin = 1; // POLLIN
    private const int Eintr = 4; // EINTR
    private const int Eagain = 11; // EAGAIN
    private const int Enobufs = 105; // ENOBUFS: the queue overflowed and events were lost
    private const ushort NetlinkError = 2; // NLMSG_ERROR, the kernel's answer to a request
    private const ushort ConntrackGetStats = 1 << 8 | 5; // IPCTNL_MSG_CT_GET_STATS of NFNL_SUBSYS_CTNETLINK
    private const ushort RequestWithAck = 1 | 4; // NLM_F_REQUEST | NLM_F_ACK
    private const int ReceiveBufferSize = 8 * 1024 * 1024;
    private const int ProbeTimeout = 5000;
    private const string EventsSettingPath = "/proc/sys/net/netfilter/nf_conntrack_events";

    private readonly int _socket;
    private int _disposed;

    private ConntrackSocket(int fd)
    {
        _socket = fd;
    }

    /// <summary>Opens the socket, after checking that the kernel sends conntrack's events.</summary>
    /// <exception cref="InvalidOperationException">The kernel's conntrack events are off.</exception>
    /// <exception cref="PInvokeException">The socket could not be opened, or conntrack's netlink module is missing.</exception>
    public static ConntrackSocket Open()
    {
        if (File.Exists(EventsSettingPath) && File.ReadAllText(EventsSettingPath).Trim() == "0")
            throw new InvalidOperationException(
                "The kernel sends no conntrack events: net.netfilter.nf_conntrack_events is 0.");

        // a listener's bind succeeds without conntrack's netlink module, which it only asks for without waiting, and
        // then hears nothing; a request waits for the module, and fails where there is none
        Probe();

        var fd = OpenNetlinkSocket();
        try {
            // a burst must not overflow the default queue, about 200 KB, before the thread reads it
            var size = BitConverter.GetBytes(ReceiveBufferSize);
            if (setsockopt(fd, SolSocket, SoRcvbufforce, size, sizeof(int)) != 0)
                setsockopt(fd, SolSocket, SoRcvbuf, size, sizeof(int));

            var address = new SockaddrNl { Family = AfNetlink, Groups = NfNetlinkConntrackNew };
            if (bind(fd, ref address, (uint)Marshal.SizeOf<SockaddrNl>()) != 0)
                throw new PInvokeException("Could not listen to conntrack's new connections.");

            return new ConntrackSocket(fd);
        }
        catch {
            close(fd);
            throw;
        }
    }

    /// <summary>Reads what came, or waits for it up to the timeout.</summary>
    /// <returns>The length read; 0 when nothing came, or when what came was lost, which <paramref name="isLost"/> tells.</returns>
    /// <exception cref="PInvokeException">The socket failed.</exception>
    public int Receive(byte[] buffer, int timeout, out bool isLost)
    {
        isLost = false;
        var pollFds = new[] { new StructPollfd { Fd = _socket, Events = Pollin } };
        var ready = poll(pollFds, 1, timeout);
        if (ready == 0)
            return 0;

        if (ready > 0) {
            var length = (int)read(_socket, buffer, (nuint)buffer.Length);
            if (length >= 0)
                return length;
        }

        var errorCode = Marshal.GetLastWin32Error();
        switch (errorCode) {
            case Eintr or Eagain:
                return 0;

            case Enobufs:
                isLost = true;
                return 0;

            default:
                throw new PInvokeException("Could not read conntrack's new connections.", errorCode);
        }
    }

    // asks conntrack for its statistics on a socket of its own, so no event comes between the answers
    private static void Probe()
    {
        var fd = OpenNetlinkSocket();
        try {
            // nlmsghdr (length, type, flags, sequence, port) in the host's byte order, then nfgenmsg (family, version,
            // resource id), all zero
            var request = new byte[20];
            BinaryPrimitives.WriteUInt32LittleEndian(request, (uint)request.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(4), ConntrackGetStats);
            BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(6), RequestWithAck);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(8), 1);
            if (write(fd, request, (nuint)request.Length) < 0)
                throw new PInvokeException("Could not ask conntrack's netlink module for its statistics.");

            var errorCode = ReadAcknowledgement(fd);
            if (errorCode != 0)
                throw new PInvokeException(
                    "Conntrack's netlink module, nf_conntrack_netlink, is missing or refused, so no NAT mapping can be seen.",
                    errorCode);
        }
        finally {
            close(fd);
        }
    }

    // the error code the kernel's acknowledgement gives: 0 for success
    private static int ReadAcknowledgement(int fd)
    {
        var buffer = new byte[16 * 1024];
        var pollFds = new[] { new StructPollfd { Fd = fd, Events = Pollin } };
        var deadline = Environment.TickCount64 + ProbeTimeout;
        while (Environment.TickCount64 < deadline) {
            var ready = poll(pollFds, 1, (int)Math.Max(1, deadline - Environment.TickCount64));
            if (ready < 0 && Marshal.GetLastWin32Error() == Eintr)
                continue;

            if (ready <= 0)
                break;

            var length = (int)read(fd, buffer, (nuint)buffer.Length);
            if (length < 0)
                throw new PInvokeException("Could not read conntrack's answer.");

            // the statistics come first; the acknowledgement is an error message whose code is 0
            for (var offset = 0; offset + 20 <= length;) {
                var messageLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset));
                if (messageLength < 16 || offset + messageLength > length)
                    break;

                if (BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset + 4)) == NetlinkError)
                    return -BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset + 16));

                offset += (messageLength + 3) & ~3;
            }
        }

        throw new TimeoutException("Conntrack's netlink module did not answer.");
    }

    private static int OpenNetlinkSocket()
    {
        var fd = socket(AfNetlink, SockRaw | SockCloexec, NetlinkNetfilter);
        return fd >= 0 ? fd : throw new PInvokeException("Could not open a netlink socket to conntrack.");
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int socket(int domain, int type, int protocol);

    [DllImport("libc", SetLastError = true)]
    private static extern int bind(int sockfd, ref SockaddrNl addr, uint addrlen);

    [DllImport("libc", SetLastError = true)]
    private static extern int setsockopt(int sockfd, int level, int optname, byte[] optval, uint optlen);

    [DllImport("libc", SetLastError = true)]
    private static extern int poll([In] [Out] StructPollfd[] fds, nuint nfds, int timeout);

    [DllImport("libc", SetLastError = true)]
    private static extern nint read(int fd, [In] [Out] byte[] buffer, nuint count);

    [DllImport("libc", SetLastError = true)]
    private static extern nint write(int fd, byte[] buffer, nuint count);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            close(_socket);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SockaddrNl
    {
        public ushort Family;
        public ushort Pad;
        public uint Pid;
        public uint Groups;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StructPollfd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }
}
