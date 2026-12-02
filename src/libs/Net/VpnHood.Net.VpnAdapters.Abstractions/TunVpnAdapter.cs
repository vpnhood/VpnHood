using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Packets;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Net.PacketTransports;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Net.VpnAdapters.Abstractions;

/// <summary>
/// Provides the start, stop, restart, packet I/O and network-change handling of a VPN adapter over a TUN-like
/// interface; a derived class supplies the platform's steps.
/// </summary>
/// <remarks>
/// <para>
/// A start runs the derived class's steps in order: <see cref="AdapterAdd"/>; <see cref="SetSessionName"/> when a
/// name is given; <see cref="AddAddress"/> per configured IP version; <see cref="SetMetric"/> and <see cref="SetMtu"/>
/// when given; <see cref="SetDnsServers"/>; <see cref="AddRoute"/> per network and IP version; <see cref="AddNat"/>;
/// the app filter; then <see cref="AdapterOpen"/>. A stop runs <see cref="AdapterClose"/> and
/// <see cref="AdapterRemove"/>. A stop or disposal during a start cancels the token the steps get; the base checks it
/// before the routes and before opening, and each step should observe it, as a start may be torn down part-way.
/// An owner's start runs its steps under no lock of the base, a restart under its restart lock.
/// </para>
/// <para>
/// Packets are read on a task of the adapter's own and handed to the transport's receivers; sent packets are
/// written one by one, and one whose write throws is dropped by itself, the rest of its batch still written. Ten
/// exceptions in a row from reading, or ten from writing, stop the adapter: it then restarts itself with
/// <see cref="VpnAdapterSettings.AutoRestart"/>, or raises <see cref="Failed"/>.
/// </para>
/// <para>
/// When the host's network changes, the adapter restarts if <see cref="RestartAfterNetworkAddressChanged"/>
/// says so, or takes the new primary addresses and raises <see cref="PrimaryNetworkChanged"/>; a new temporary
/// IPv6 address on the same network only refreshes the primary addresses.
/// </para>
/// </remarks>
public abstract class TunVpnAdapter : PacketTransport, IVpnAdapter
{
    private readonly int _maxPacketSendDelayMs;
    private const int MaxIoErrorCount = 10;

    // the largest IP packet: the reader's buffer in a run that sets no MTU, whose interface has the system's
    private const int DefaultMtu = 0xFFFF;

    // no run: a run is known by its reader's task id, which is never zero
    private const int NoRunId = 0;
    private readonly bool _autoRestart;
    private int _mtu = DefaultMtu;

    // Errors in a row, one count per direction, each its thread's own: the reader succeeds at every quiet poll,
    // which would otherwise hide a write that always fails, and the reverse.
    private int _readErrorCount;
    private int _writeErrorCount;
    private int _sendBatchRunId; // the run the batch being sent began in, the sender's own
    private readonly bool _autoMetric;
    private readonly NetworkChangeListener _networkChangeListener;
    private HashSet<IPAddress> _lastPrimaryAdapterAddresses = [];

    private static readonly IpNetwork[] WebDeadNetworks =
        [IpNetwork.Parse("203.0.113.1/24"), IpNetwork.Parse("2001:4860:ffff::1234/48")];

    // A start marks the adapter started, and starts its reader, never while a teardown runs, which holds this lock
    // across its awaits; the reader's and the sender's stops on their own errors only try it
    private readonly AsyncLock _stopLock = new();

    // Started is raised under this lock alone, never the restart's or the stop's, so a handler may stop or
    // dispose the adapter; a run's handlers are not called while another run's are, but for a run a handler starts
    private readonly Lock _startedLock = new();
    private volatile bool _isStarting;
    private bool _isStopping;

    // The graceful close's mark, set at its start, so a start is refused from then as by a disposal; and its end, which
    // every DisposeAsync awaits, completed by whichever close disposes the transport (DisposeUnmanaged)
    private bool _isClosing;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private VpnAdapterOptions? _startOptions;

    // The owner wants the adapter started: set by its Start, cleared by its Stop and Dispose. A restart
    // and a retry start nothing without it, and its source cancels the ones under way. The source is
    // replaced per start and never disposed: it has no timer, and a token in flight may still read it.
    private volatile bool _keepStarted;
    private CancellationTokenSource _keepStartedCts = new();

    // The owner's stops so far, counted before a stop takes the keeping. An owner's start reads the count at its
    // beginning and again as it marks the adapter started: a stop that came while the start still waited for what
    // was there to end canceled the keeping before the start's own, and found nothing to stop.
    private int _ownerStopCount;

    // This run was asked to route IPv6 and its interface refused its IPv6 address, on a host with no IPv6 address of
    // its own: it goes on without IPv6 until the host gets one, whose traffic would leave beside the tunnel.
    private volatile bool _isIpV6Unrouted;

    // This run's reader, which a stop may wait for (WaitForReader), and the run it reads for, by its task's
    // id: a stop retires it, so a reader that outlives the stop leaves instead of reading the next run's
    // session. The sender is waited for by the transport's own sending flag (WaitForSender), so nothing
    // is added per batch.
    private volatile Task _readerTask = Task.CompletedTask;
    private volatile int _readerRunId;

    // The teardown under way is the reader's own, made on its thread by its errors or by a subscriber, or the
    // sender's, by its errors: its waits must not wait for that very reader or sender. Told by the stop's caller
    // before any await, as the thread is no longer theirs after one, by the run it reads or sends for, and set under
    // the stop lock for that run's teardown alone: a stop that comes late, after a new run, waits for that run's.
    private volatile bool _isTeardownByReader;
    private volatile bool _isTeardownBySender;

    /// <summary>
    /// Gets the VPN server's address the current run's options name, or <see langword="null"/>.
    /// </summary>
    protected IPAddress? ServerIp => _startOptions?.ServerIp;

    /// <summary>
    /// Gets a value indicating whether the current run's options ask for its DNS servers to be the only ones the
    /// host asks (<see cref="VpnAdapterOptions.UseExclusiveDns"/>).
    /// </summary>
    protected bool UseExclusiveDns => _startOptions?.UseExclusiveDns ?? false;

    /// <summary>
    /// Gets a value indicating whether the current run translates its virtual networks (NAT).
    /// </summary>
    // ReSharper disable once FieldCanBeMadeReadOnly.Local
    protected bool UseNat { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the adapter can include or exclude apps from the tunnel
    /// (<see cref="VpnAdapterOptions.IncludeApps"/>, <see cref="VpnAdapterOptions.ExcludeApps"/>).
    /// </summary>
    public abstract bool IsAppFilterSupported { get; }

    /// <inheritdoc/>
    public abstract bool IsNatSupported(IpVersion ipVersion);

    /// <summary>
    /// Gets a value indicating whether the adapter can keep a socket's traffic out of the tunnel. The default is
    /// <see langword="true"/>.
    /// </summary>
    public virtual bool CanProtectSocket => true;

    /// <summary>
    /// Gets a value indicating whether the adapter keeps a socket out of the tunnel by binding it to the primary
    /// address, rather than by an OS call of its own.
    /// </summary>
    /// <remarks>
    /// When <see langword="true"/>, the routes leave out the probe networks the adapter aims at to find the primary
    /// addresses, and that search runs on an unprotected socket after a network change.
    /// </remarks>
    protected abstract bool IsSocketProtectedByBind { get; }

    /// <summary>
    /// Gets a value indicating whether the system blocks the host's traffic of an IP version the interface has no
    /// address of, rather than let it leave by the host's own network. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// Where it is <see langword="false"/>, a start fails when the interface refuses its IPv6 address while the
    /// options route IPv6 and the host has an IPv6 address of its own (see <see cref="Start"/>).
    /// </remarks>
    protected virtual bool IsIpVersionWithoutAddressBlocked => false;

    /// <summary>
    /// Gets the ID the app filter knows this app by, which it always lets into the tunnel, or
    /// <see langword="null"/> where there is no app filter.
    /// </summary>
    protected abstract string? AppPackageId { get; }

    /// <summary>
    /// Sets the interface's MTU. A start calls it when <see cref="VpnAdapterOptions.Mtu"/> is set.
    /// </summary>
    /// <param name="mtu">The MTU in bytes.</param>
    /// <param name="ipV4"><see langword="true"/> if the interface carries IPv4 in this run.</param>
    /// <param name="ipV6"><see langword="true"/> if the interface carries IPv6 in this run.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task SetMtu(int mtu, bool ipV4, bool ipV6, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the interface's route metric. A start calls it when <see cref="VpnAdapterOptions.Metric"/> is set.
    /// </summary>
    /// <param name="metric">The metric.</param>
    /// <param name="ipV4"><see langword="true"/> if the interface carries IPv4 in this run.</param>
    /// <param name="ipV6"><see langword="true"/> if the interface carries IPv6 in this run.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task SetMetric(int metric, bool ipV4, bool ipV6, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the DNS servers the interface gives the host. A start calls it every time.
    /// </summary>
    /// <param name="dnsServers">The servers, only of the IP versions the interface carries; may be empty.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task SetDnsServers(IReadOnlyList<IPAddress> dnsServers, CancellationToken cancellationToken);

    /// <summary>
    /// Routes a network through the interface. A start calls it once per network, for each IP version the
    /// interface carries.
    /// </summary>
    /// <param name="ipNetwork">The network.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task AddRoute(IpNetwork ipNetwork, CancellationToken cancellationToken);

    /// <summary>
    /// Gives the interface its address in a virtual network. A start calls it once per configured IP version.
    /// </summary>
    /// <param name="ipNetwork">The interface's address with its network.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task AddAddress(IpNetwork ipNetwork, CancellationToken cancellationToken);

    /// <summary>
    /// Translates a virtual network to the host's primary address (NAT). A start calls it with
    /// <see cref="VpnAdapterOptions.UseNat"/>, for each IP version the adapter's NAT translates and the host has
    /// a primary address of.
    /// </summary>
    /// <param name="ipNetwork">The virtual network.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task AddNat(IpNetwork ipNetwork, CancellationToken cancellationToken);

    /// <summary>
    /// Names the session where the OS shows it. A start calls it when <see cref="VpnAdapterOptions.SessionName"/>
    /// is not empty.
    /// </summary>
    /// <param name="sessionName">The name.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task SetSessionName(string sessionName, CancellationToken cancellationToken);

    /// <summary>
    /// Lets only these apps' traffic into the tunnel. A start calls it with
    /// <see cref="VpnAdapterOptions.IncludeApps"/>, where <see cref="IsAppFilterSupported"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="packageIds">The apps' IDs, this app's own included.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task SetAllowedApps(IEnumerable<string> packageIds, CancellationToken cancellationToken);

    /// <summary>
    /// Keeps these apps' traffic out of the tunnel. A start calls it with
    /// <see cref="VpnAdapterOptions.ExcludeApps"/>, where <see cref="IsAppFilterSupported"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="packageIds">The apps' IDs, never this app's own.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task SetDisallowedApps(IEnumerable<string> packageIds, CancellationToken cancellationToken);

    /// <summary>
    /// Makes the interface: the first step of a start.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task AdapterAdd(CancellationToken cancellationToken);

    /// <summary>
    /// Removes the interface and what the start added with it: the last step of a stop, after
    /// <see cref="AdapterClose"/>. When the base calls it, it runs under the base's stop lock and must not wait for
    /// the reader or a sender to take that lock. It may run after a partial start, and after a close that failed.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token to monitor for cancellation requests. The base's stop passes none: a teardown cut short would leave
    /// the interface behind.
    /// </param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task AdapterRemove(CancellationToken cancellationToken);

    /// <summary>
    /// Opens the interface for reading and writing packets: the last step of a start, before the reader starts.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task AdapterOpen(CancellationToken cancellationToken);

    /// <summary>
    /// Closes the interface for reading and writing: the first step of a stop, under the base's stop lock. It may run
    /// after a partial start.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token to monitor for cancellation requests. The base's stop passes none, as for <see cref="AdapterRemove"/>.
    /// </param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    protected abstract Task AdapterClose(CancellationToken cancellationToken);

    /// <summary>
    /// Blocks until the interface may take a packet again, between the retries of a write it refused.
    /// </summary>
    protected abstract void WaitForTunWrite();

    /// <summary>
    /// Blocks until a packet may be ready, after a read found none. It runs on the reader's task.
    /// </summary>
    protected abstract void WaitForTunRead();

    /// <summary>
    /// Gets a value indicating whether the adapter restarts when the host moves to other networks. When
    /// <see langword="false"/>, it takes the new primary addresses and raises <see cref="PrimaryNetworkChanged"/>.
    /// </summary>
    protected abstract bool RestartAfterNetworkAddressChanged { get; }

    /// <summary>
    /// Gets a value indicating whether the adapter checks, at each change of the host's network, that its
    /// interface is still there, and stops when it is not. The check is <see cref="IsAdapterInterfaceEnabled"/>,
    /// which by default looks for the interface by name or address only.
    /// </summary>
    // an interface of the adapter's own, which a user can disable or set down: no I/O error tells of it,
    // only the OS's network events (CheckAdapterInterface)
    protected abstract bool CheckAdapterInterfaceAfterNetworkChanged { get; }

    /// <summary>
    /// Gets the wait before <see cref="VpnAdapterSettings.AutoRestart"/> tries a failed restart again. The
    /// default is 10 seconds.
    /// </summary>
    protected virtual TimeSpan AutoRestartDelay => TimeSpan.FromSeconds(10);

    /// <summary>
    /// Reads one packet from the interface into a buffer, without waiting for one.
    /// </summary>
    /// <remarks>
    /// Only the bytes read are parsed, and a packet whose header claims more is refused: the buffer is rented, so past
    /// them it holds an earlier read's bytes.
    /// </remarks>
    /// <param name="buffer">The buffer, at least the MTU long.</param>
    /// <returns>The number of bytes read, from the buffer's start; 0 if no packet is ready.</returns>
    protected abstract int ReadPacket(byte[] buffer);

    /// <summary>
    /// Writes one packet to the interface, without waiting for room.
    /// </summary>
    /// <remarks>
    /// An exception drops this packet alone, and counts as one of the ten in a row that stop the adapter.
    /// </remarks>
    /// <param name="ipPacket">The packet.</param>
    /// <returns>
    /// <see langword="true"/> if the interface took it; <see langword="false"/> if it cannot take it now, which the
    /// adapter retries with doubling waits (see <see cref="VpnAdapterSettings.MaxPacketSendDelay"/>).
    /// </returns>
    protected abstract bool WritePacket(IpPacket ipPacket);

    /// <inheritdoc/>
    public event EventHandler? Disposed;

    /// <inheritdoc/>
    public event EventHandler<Exception>? Failed;

    /// <inheritdoc/>
    public event EventHandler<VpnAdapterOptions>? Started;

    /// <summary>
    /// Gets the name of the adapter's interface.
    /// </summary>
    public string AdapterName { get; }

    /// <summary>
    /// Gets the host's primary IPv4 address, outside the tunnel, or <see langword="null"/>. A stop clears it; a
    /// start finds it again.
    /// </summary>
    public IPAddress? PrimaryAdapterIpV4 { get; private set; } = DiscoverPrimaryAdapterIp(AddressFamily.InterNetwork);

    /// <summary>
    /// Gets the host's primary IPv6 address, outside the tunnel, or <see langword="null"/>. A stop clears it; a
    /// start finds it again.
    /// </summary>
    public IPAddress? PrimaryAdapterIpV6 { get; private set; } = DiscoverPrimaryAdapterIp(AddressFamily.InterNetworkV6);

    /// <summary>
    /// Gets the interface's IPv4 address with its network in the current run, or <see langword="null"/>.
    /// </summary>
    public IpNetwork? AdapterIpNetworkV4 { get; private set; }

    /// <summary>
    /// Gets the interface's IPv6 address with its network in the current run, or <see langword="null"/>.
    /// </summary>
    public IpNetwork? AdapterIpNetworkV6 { get; private set; }

    /// <summary>
    /// Gets the gateway of the interface's IPv4 network: its first address plus one, or <see langword="null"/>
    /// for a /31 or /32 network or when not started.
    /// </summary>
    public IPAddress? GatewayIpV4 { get; private set; }

    /// <summary>
    /// Gets the gateway of the interface's IPv6 network: its first address plus one, or <see langword="null"/>
    /// for a /128 network, when not started, or in a run whose IPv6 address the interface refused.
    /// </summary>
    public IPAddress? GatewayIpV6 { get; private set; }

    /// <inheritdoc/>
    public virtual bool IsIpVersionSupported(IpVersion ipVersion) => GetPrimaryAdapterAddress(ipVersion) != null;

    /// <inheritdoc/>
    public bool IsStarted { get; private set; }

    /// <inheritdoc/>
    public event EventHandler? PrimaryAdapterIpChanged;

    /// <inheritdoc/>
    public event EventHandler? PrimaryNetworkChanged;

    // ReSharper disable once InconsistentlySynchronizedField
    private bool IsReady => IsStarted && !_isStopping && !IsDisposed && !IsDisposing;

    /// <summary>
    /// Initializes a new instance of the <see cref="TunVpnAdapter"/> class, which starts watching the host's
    /// network changes until it is disposed.
    /// </summary>
    /// <param name="adapterSettings">The adapter's settings.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The settings' blocking timeout is negative or too long, or their queue capacity is not above zero.
    /// </exception>
    // An adapter hands its packets on to no one: its device takes their bytes. So the transport disposes each one
    // once it is written, and the settings have no say in it: a written packet's memory would never be returned.
    protected TunVpnAdapter(VpnAdapterSettings adapterSettings)
        : base(new PacketTransportOptions {
            QueueCapacity = adapterSettings.QueueCapacity,
            Blocking = adapterSettings.Blocking,
            BlockingTimeout = adapterSettings.BlockingTimeout,
            AutoDisposePackets = true
        })
    {
        _maxPacketSendDelayMs = (int)adapterSettings.MaxPacketSendDelay.TotalMilliseconds;
        _autoRestart = adapterSettings.AutoRestart;
        _autoMetric = adapterSettings.AutoMetric;
        AdapterName = adapterSettings.AdapterName;
        _networkChangeListener = new NetworkChangeListener(this);
    }

    /// <inheritdoc/>
    public IPAddress? GetPrimaryAdapterAddress(IpVersion ipVersion)
    {
        return ipVersion == IpVersion.IPv4 ? PrimaryAdapterIpV4 : PrimaryAdapterIpV6;
    }

    /// <summary>
    /// Gets the gateway of the interface's network of an IP version.
    /// </summary>
    /// <param name="ipVersion">The IP version.</param>
    /// <returns><see cref="GatewayIpV4"/> or <see cref="GatewayIpV6"/>, which may be <see langword="null"/>.</returns>
    public IPAddress? GetGatewayIp(IpVersion ipVersion)
    {
        return ipVersion == IpVersion.IPv4 ? GatewayIpV4 : GatewayIpV6;
    }

    /// <summary>
    /// Gets the interface's address with its network of an IP version.
    /// </summary>
    /// <param name="ipVersion">The IP version.</param>
    /// <returns><see cref="AdapterIpNetworkV4"/> or <see cref="AdapterIpNetworkV6"/>, which may be <see langword="null"/>.</returns>
    public IpNetwork? GetIpNetwork(IpVersion ipVersion)
    {
        return ipVersion == IpVersion.IPv4 ? AdapterIpNetworkV4 : AdapterIpNetworkV6;
    }

    /// <summary>
    /// Starts the adapter: makes its interface with its addresses, DNS servers, routes, NAT and app filter, opens
    /// it and starts reading packets.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Await one start before the next. A start on an adapter that is up, or that is restarting, first ends what is
    /// there, as <see cref="Stop()"/> does, but logs a teardown that fails rather than throw it. From here the adapter
    /// keeps itself started until <see cref="Stop()"/>, disposal, or a failure it does not recover from (without
    /// <see cref="VpnAdapterSettings.AutoRestart"/>).
    /// <see cref="IsStarted"/> is <see langword="true"/> from the start's beginning, before the interface exists. A
    /// failed start tries to remove what it added and leaves the adapter stopped, with none of the run's addresses
    /// and gateways; it raises no <see cref="Failed"/>, as the caller has the exception. Once the adapter is up and
    /// before the start completes, it raises <see cref="Started"/> on its own thread.
    /// </para>
    /// <para>
    /// An IPv6 address the interface refuses fails the start where <see cref="VpnAdapterOptions.IncludeNetworks"/>
    /// route IPv6 and the host has an IPv6 address of its own, any but a link-local one: its IPv6 traffic would
    /// leave beside the tunnel. Otherwise the refusal is logged and the run goes on without IPv6: on a host with no
    /// such address, with options that route no IPv6, as a server's, and where the system blocks such traffic
    /// (<see cref="IsIpVersionWithoutAddressBlocked"/>). A run that goes on because the host has no such address
    /// ends when the host gets one, as by a failure of the adapter's own: a restart with
    /// <see cref="VpnAdapterSettings.AutoRestart"/>, or <see cref="Failed"/>.
    /// </para>
    /// </remarks>
    /// <param name="options">The options this run uses, which each restart uses again.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation. It completes when the adapter is up.</returns>
    /// <exception cref="ObjectDisposedException">The adapter is disposed.</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled, or a stop or disposal came during the start.
    /// </exception>
    /// <exception cref="NotSupportedException"><see cref="VpnAdapterOptions.UseNat"/> is set and the adapter's NAT does not translate IPv4.</exception>
    /// <exception cref="InvalidOperationException">
    /// Both <see cref="VpnAdapterOptions.IncludeApps"/> and <see cref="VpnAdapterOptions.ExcludeApps"/> are non-empty
    /// on an adapter with an app filter, or the filter has no <see cref="AppPackageId"/>; or the interface refused
    /// its IPv6 address where the options route IPv6 and the host has an IPv6 address of its own.
    /// </exception>
    /// <exception cref="Exception">A route could not be added; the message names it.</exception>
    // The owner awaits a start before the next: one a stop overtook stops the adapter as it fails, and so a
    // start made meanwhile
    public async Task Start(VpnAdapterOptions options, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(IsDisposed || IsDisposing || Volatile.Read(ref _isClosing), this);

        // before the wait below: a Stop that lands in it ends this start, as one that lands later does
        var ownerStopCount = Volatile.Read(ref _ownerStopCount);
        await StopBeforeStart(cancellationToken).Vhc();

        // a cancellation during that wait: the run that was there is stopped, and nothing is started in its place
        cancellationToken.ThrowIfCancellationRequested();

        // The owner's start: from here the adapter keeps itself started, until the owner's Stop or Dispose. Marked
        // as starting before its keeping is published: a restart that finds the new keeping finds the start under
        // way too, and leaves it alone, where it could start over it with the last run's options
        var keepStartedCts = new CancellationTokenSource();
        int runId;
        _isStarting = true;
        try {
            _keepStarted = true;
            _keepStartedCts = keepStartedCts;

            // a Stop or a Dispose meanwhile ends the start at its next step, rather than letting it add the
            // rest - a tun, routes, DNS - after the stop, until its end finds it stopped
            using var startCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, keepStartedCts.Token);
            runId = await StartCore(options, ownerStopCount, startCts.Token).Vhc();
        }
        catch {
            // the caller has the exception: nothing to keep started, unless a later start has taken over since
            if (_keepStartedCts == keepStartedCts)
                _keepStarted = false;
            throw;
        }
        finally {
            _isStarting = false;
        }

        RaiseStarted(options, runId);

        // an address change or a disable during the start was left to it: see them now
        await CheckPrimaryAdapterAddresses().Vhc();
        await CheckAdapterInterface(cancellationToken).Vhc();
    }

    // What is there ends before the owner's next start, as by its Stop. Left to run, a restart in its pause would
    // start over the owner's new run with the old options, and stop that run if its own start failed; a run that is
    // up would keep its reader and its gateways under the new one. A teardown that fails is logged: the start's own
    // steps clear a leftover.
    private async Task StopBeforeStart(CancellationToken cancellationToken)
    {
        // before the run that is there loses its keeping: a start that is canceled already changes nothing
        cancellationToken.ThrowIfCancellationRequested();
        _keepStarted = false;
        _keepStartedCts.TryCancel();

        // Not cancelable from here: the run has lost its keeping, so it must be stopped. Left up by a canceled wait,
        // it had no one to restart it, or to tell of its failure. The start's own steps see the cancellation next
        using var restartLock = await _restartLock.LockAsync(CancellationToken.None).Vhc();
        await Stop(throwException: false).Vhc();
    }

    // Tells the subscribers of a run that is up, its start's caller holding no lock but this one's own: a handler
    // that stops or disposes the adapter waits for nothing its caller holds. Each handler by itself, and only
    // while the run is the current one: a stop, or a later start, a handler's own included, retires it, and the
    // handlers after that one are not told of a run that is over; the later start announces its own. A failed
    // handler must not fail the start, nor keep the notice from the rest.
    private void RaiseStarted(VpnAdapterOptions options, int runId)
    {
        lock (_startedLock) {
            foreach (var handler in Started?.GetInvocationList() ?? []) {
                if (_readerRunId != runId)
                    return;

                VhInvoker.TryInvoke("raise the adapter's Started event", LogLevel.Error,
                    () => ((EventHandler<VpnAdapterOptions>)handler)(this, options));
            }
        }
    }

    // The start itself, for the owner's Start and for a restart. Returns the run it started, by its reader's id.
    // ownerStopCount is the count of the owner's stops when the caller began: a stop since ends the start.
    private async Task<int> StartCore(VpnAdapterOptions options, int ownerStopCount,
        CancellationToken cancellationToken)
    {
        _startOptions = options;

        if (options.UseNat && !IsNatSupported(IpVersion.IPv4))
            throw new NotSupportedException("NAT is not supported by this adapter.");

        var wasStarted = false; // this start marked the adapter started
        try {
            VhLogger.Instance.LogInformation("Starting the VPN adapter. AdapterName: {AdapterName}", AdapterName);

            // We must set the started at first, to let clean-up be done stop via any exception.
            // We hope client await the start otherwise we need different state for adapters
            _isStarting = true;
            await MarkStarted(ownerStopCount).Vhc();
            wasStarted = true;

            // a new run, not the errors that ended the last one
            _readErrorCount = 0;
            _writeErrorCount = 0;

            // A concurrent Stop() clears the adapter properties when the user disconnects mid-start,
            // so the rest of this method must read these locals, never the properties.
            var adapterIpNetworkV4 = options.VirtualIpNetworkV4;
            var adapterIpNetworkV6 = options.VirtualIpNetworkV6;
            AdapterIpNetworkV4 = adapterIpNetworkV4;
            AdapterIpNetworkV6 = adapterIpNetworkV6;
            UseNat = options.UseNat;
            _mtu = options.Mtu ?? DefaultMtu; // this run's, not the last one's

            // the host's addresses before the primary IPs, so a change between the two is one the start's look at
            // its end sees; after the virtual networks, by which the record leaves our own adapter out
            var hostAddresses = GetPrimaryAdapterAddresses();
            _lastPrimaryAdapterAddresses = hostAddresses;
            var primaryAdapterIpV4 = DiscoverPrimaryAdapterIp(AddressFamily.InterNetwork);
            var primaryAdapterIpV6 = DiscoverPrimaryAdapterIp(AddressFamily.InterNetworkV6);
            PrimaryAdapterIpV4 = primaryAdapterIpV4;
            PrimaryAdapterIpV6 = primaryAdapterIpV6;

            // report the primary adapter IPs
            VhLogger.Instance.LogInformation(
                "TunAdapterInfo. AdapterType: {AdapterType}, UseNat: {UseNat}, MTU: {MTU}, " +
                "PrimaryAdapterIpV4: {PrimaryAdapterIpV4}, PrimaryAdapterIpV6: {PrimaryAdapterIpV6}, " +
                "AdapterIpNetworkV4: {AdapterIpNetworkV4}, AdapterIpNetworkV6: {AdapterIpNetworkV6}",
                VhLogger.FormatType(this), UseNat, _mtu,
                VhLogger.Format(primaryAdapterIpV4), VhLogger.Format(primaryAdapterIpV6),
                adapterIpNetworkV4, adapterIpNetworkV6);

            // create tun adapter
            VhLogger.Instance.LogInformation("Adding TUN adapter...");
            await AdapterAdd(cancellationToken).Vhc();

            // SetSessionName
            if (!string.IsNullOrEmpty(options.SessionName))
                await SetSessionName(options.SessionName, cancellationToken).Vhc();

            // Set adapter IPv4 address
            if (adapterIpNetworkV4 != null) {
                VhLogger.Instance.LogDebug("Adding IPv4 address to adapter ...");
                GatewayIpV4 = BuildGatewayFromFromNetwork(adapterIpNetworkV4);
                await AddAddress(adapterIpNetworkV4, cancellationToken).Vhc();
            }

            // Set adapter IPv6 address
            if (adapterIpNetworkV6 != null) {
                VhLogger.Instance.LogDebug("Adding IPv6 address to adapter ...");
                try {
                    GatewayIpV6 = BuildGatewayFromFromNetwork(adapterIpNetworkV6);
                    await AddAddress(adapterIpNetworkV6, cancellationToken).Vhc();
                }
                // a cancellation is no IPv6 failure: it passes to the start's own catch, which stops the adapter
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    throw;
                }
                catch (Exception ex) {
                    // Without its address the interface takes no IPv6, so the IPv6 routes this run was asked for are
                    // not made, and the host's own IPv6 would leave beside the tunnel while the run shows up: the
                    // start fails. A host with no IPv6 address of its own, as one with IPv6 turned off, has none
                    // to leave; a run asked for no IPv6 routes, as a server's, has none to take; and a system
                    // that blocks an IP version the interface has none of lets none leave: there the run goes on
                    var isIpV6Unrouted = !IsIpVersionWithoutAddressBlocked && options.IncludeNetworks.Any(x => x.IsV6);
                    if (isIpV6Unrouted && HasIpV6OfItsOwn(hostAddresses))
                        throw CreateIpV6UnroutedException(ex);

                    VhLogger.Instance.LogError(ex,
                        "Failed to add IPv6 address to TUN adapter. AdapterIpNetworkV6: {AdapterIpNetworkV6}",
                        adapterIpNetworkV6);
                    _isIpV6Unrouted = isIpV6Unrouted;
                    adapterIpNetworkV6 = null;
                    AdapterIpNetworkV6 = null;
                    GatewayIpV6 = null;
                }
            }

            // set metric
            if (options.Metric != null) {
                VhLogger.Instance.LogDebug("Setting metric...");
                await SetMetric(options.Metric.Value,
                    ipV4: adapterIpNetworkV4 != null,
                    ipV6: adapterIpNetworkV6 != null,
                    cancellationToken).Vhc();
            }

            // set mtu
            if (options.Mtu != null) {
                VhLogger.Instance.LogDebug("Setting MTU...");
                await SetMtu(options.Mtu.Value,
                    ipV4: adapterIpNetworkV4 != null,
                    ipV6: adapterIpNetworkV6 != null,
                    cancellationToken).Vhc();
            }

            // set DNS servers
            VhLogger.Instance.LogDebug("Setting DNS servers...");
            var dnsServers = options.DnsServers;
            if (adapterIpNetworkV4 == null)
                dnsServers = dnsServers.Where(x => !x.IsV4).ToArray();
            if (adapterIpNetworkV6 == null)
                dnsServers = dnsServers.Where(x => !x.IsV6).ToArray();
            await SetDnsServers(dnsServers, cancellationToken).Vhc();

            // exclude dead networks
            var includeNetworks = options.IncludeNetworks.ToArray();
            if (IsSocketProtectedByBind) {
                includeNetworks = includeNetworks
                    .ToIpRanges()
                    .Exclude(WebDeadNetworks.ToIpRanges())
                    .ToIpNetworks()
                    .ToArray();
            }

            // add routes; not after a stop, which a step that ignores the token (WinTun's, Android's) ran past
            cancellationToken.ThrowIfCancellationRequested();
            VhLogger.Instance.LogDebug("Adding routes...");
            if (adapterIpNetworkV4 != null)
                await AddRouteHelper(includeNetworks, AddressFamily.InterNetwork, cancellationToken).Vhc();
            if (adapterIpNetworkV6 != null)
                await AddRouteHelper(includeNetworks, AddressFamily.InterNetworkV6, cancellationToken).Vhc();

            // add NAT, for each IP version the adapter's NAT translates
            if (UseNat) {
                VhLogger.Instance.LogDebug("Adding NAT...");
                if (adapterIpNetworkV4 != null && primaryAdapterIpV4 != null && IsNatSupported(IpVersion.IPv4))
                    await AddNat(adapterIpNetworkV4, cancellationToken).Vhc();

                if (adapterIpNetworkV6 != null && primaryAdapterIpV6 != null && IsNatSupported(IpVersion.IPv6))
                    await AddNat(adapterIpNetworkV6, cancellationToken).Vhc();
            }

            // add app filter
            if (IsAppFilterSupported)
                await SetAppFilters(options.IncludeApps, options.ExcludeApps, cancellationToken).Vhc();

            // open the adapter; not after a stop, as the routes
            cancellationToken.ThrowIfCancellationRequested();
            VhLogger.Instance.LogInformation("Opening TUN adapter...");
            await AdapterOpen(cancellationToken).Vhc();

            // start reading packets; the task is published before it runs, so a stop from here waits
            // for this run's reader, not the last one's (StartReader). On a thread of its own
            // (LongRunning): the reader blocks for as long as the adapter runs, and a pool thread held that long
            // is taken from the async work, which adapters running side by side starved for seconds. On the
            // default scheduler: never on a caller's own scheduler, which the blocking reader would hold
            var readerTask = new Task(RunReader, TaskCreationOptions.DenyChildAttach | TaskCreationOptions.LongRunning);
            await StartReader(readerTask).Vhc();
            VhLogger.Instance.LogInformation("TUN adapter started.");
            return readerTask.Id;
        }
        catch (Exception ex) {
            // when a concurrent Stop() tears the adapter down mid-start, or the start is cancelled (a
            // terminal's Ctrl+C also kills the command it runs), the first step to fail is fallout of
            // that, so report the start as canceled rather than broken
            var isStopped = _isStopping || !IsStarted || cancellationToken.IsCancellationRequested;
            VhLogger.Instance.Log(ex is OperationCanceledException || isStopped ? LogLevel.Trace : LogLevel.Error,
                ex, "Failed to start TUN adapter.");

            // A stop that overtook this start removed only what it found; what the start added since goes
            // here, as no later start may come to clear it (a dispose). No stop of its own after the owner's: a step
            // that runs to its end can hold this start past the owner's next start, whose run that stop would end
            var isStoppedByOwner = Volatile.Read(ref _ownerStopCount) != ownerStopCount;
            if ((isStoppedByOwner || !await Stop(false).Vhc()) && wasStarted)
                await RemoveAfterOvertakingStop().Vhc();

            if (isStopped && ex is not OperationCanceledException)
                throw new OperationCanceledException("The VPN adapter has been stopped while starting.", ex);
            throw;
        }
        finally {
            _isStarting = false;
        }
    }

    // A disposal or a stop that got here first found nothing to stop, so nothing may start after it; a stop that
    // cleared the flag before this start set it may still cancel this start's token, and one that came before the
    // owner's start had made its keeping at all shows by the count alone. No token: the lock is held for a teardown
    // alone, and the look under it says whether this start was stopped
    private async Task MarkStarted(int ownerStopCount)
    {
        using var lockResult = await _stopLock.LockAsync(CancellationToken.None).Vhc();
        ObjectDisposedException.ThrowIf(IsDisposed || IsDisposing || Volatile.Read(ref _isClosing), this);
        if (!_keepStarted || _keepStartedCts.IsCancellationRequested ||
            Volatile.Read(ref _ownerStopCount) != ownerStopCount)
            throw new OperationCanceledException("The VPN adapter has been stopped while starting.");

        IsStarted = true;
    }

    // Under the stop lock, as MarkStarted: a stop that overtook this start has retired its run, and no reader may start
    // after it
    private async Task StartReader(Task readerTask)
    {
        using var lockResult = await _stopLock.LockAsync(CancellationToken.None).Vhc();
        if (!IsStarted)
            throw new OperationCanceledException("The VPN adapter has been stopped while starting.");

        _readerTask = readerTask;
        _readerRunId = readerTask.Id;
        readerTask.Start(TaskScheduler.Default);
    }

    private async Task AddRouteHelper(IEnumerable<IpNetwork> ipNetworks, AddressFamily addressFamily,
        CancellationToken cancellationToken)
    {
        // remove the local networks
        ipNetworks = ipNetworks.Where(x => x.AddressFamily == addressFamily);

        if (_autoMetric) {
            // ReSharper disable once PossibleMultipleEnumeration
            var sortedIpNetworks = ipNetworks.SortAndMerge();

            // ReSharper disable once PossibleMultipleEnumeration
            if (addressFamily.IsV4 && sortedIpNetworks.IsAllV4())
                ipNetworks = VpnAdapterOptions.AllVRoutesIpV4;

            // ReSharper disable once PossibleMultipleEnumeration
            if (addressFamily.IsV6 && sortedIpNetworks.IsAllV6())
                ipNetworks = VpnAdapterOptions.AllVRoutesIpV6;
        }

        // ReSharper disable once PossibleMultipleEnumeration
        foreach (var network in ipNetworks) {
            try {
                await AddRoute(network, cancellationToken).Vhc();
            }
            catch (Exception ex) {
                throw new Exception($"Could not add {network} to route. {ex.Message}");
            }
        }
    }

    [SuppressMessage("ReSharper", "PossibleMultipleEnumeration")]
    private async Task SetAppFilters(IEnumerable<string>? includeApps, IEnumerable<string>? excludeApps, CancellationToken cancellationToken)
    {
        var appPackageId = AppPackageId;

        // validate the app filter
        if (appPackageId == null)
            throw new InvalidOperationException("AppPackageId must be available when AppFilter is supported.");

        if (!VhUtils.IsNullOrEmpty(includeApps) && !VhUtils.IsNullOrEmpty(excludeApps))
            throw new InvalidOperationException("Both include and exclude apps cannot be set at the same time.");

        // make sure current app is in the allowed list
        if (includeApps != null) {
            includeApps = includeApps.Concat([appPackageId]).Distinct();
            await SetAllowedApps(includeApps, cancellationToken).Vhc();
        }

        // make sure current app is not in the disallowed list
        if (excludeApps != null) {
            excludeApps = excludeApps.Where(x => x != appPackageId).Distinct();
            await SetDisallowedApps(excludeApps, cancellationToken).Vhc();
        }
    }

    /// <summary>
    /// Stops the adapter and removes its interface, with its routes and DNS servers. A restart under way ends
    /// first, and a pending retry is dropped, even when the adapter is already stopped.
    /// </summary>
    /// <returns>A task that completes once the adapter is stopped.</returns>
    /// <remarks>
    /// The adapter counts as stopped even when closing or removing the interface fails: the error reaches the caller,
    /// and the next start removes a leftover. A close that fails does not skip the removal. A stop is a close, which
    /// no caller's cancel cuts short, so it takes no token; what it waits for ends by itself.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The adapter is disposed.</exception>
    public Task Stop()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        // Counted first: an owner's start that has not made its keeping yet finds the count moved, where the cancel
        // below reaches only the keeping before it. Then a restart under way starts nothing after its stop, and a
        // pending retry ends
        Interlocked.Increment(ref _ownerStopCount);
        _keepStarted = false;
        _keepStartedCts.TryCancel();

        // whose reader asks is read here, before any await
        return StopAfterRestart(throwException: true, CallerReaderRunId);
    }

    /// <summary>
    /// The graceful close: stops the adapter as <see cref="Stop()"/> does, after any restart under way ends, then disposes
    /// it, which then has no teardown left to wait for. A teardown that fails is logged. A start is refused from its first
    /// step, and a second call, or one while <see cref="IDisposable.Dispose"/> runs, waits for that close's end.
    /// </summary>
    /// <returns>A task that completes once the adapter is stopped and disposed.</returns>
    public async ValueTask DisposeAsync()
    {
        // whose reader asks is read here, before any await
        var readerRunId = CallerReaderRunId;
        if (!IsDisposed && !Interlocked.Exchange(ref _isClosing, true)) {
            _keepStarted = false;
            _keepStartedCts.TryCancel();
            await StopAfterRestart(throwException: false, readerRunId).Vhc();
            Dispose();
        }

        await _closed.Task.Vhc();
    }

    // The owner's stop and the disposal's. A restart runs on a task of its own and would go on making what the stop
    // removes, so the stop waits for it
    private async Task StopAfterRestart(bool throwException, int readerRunId)
    {
        using var restartLock = await _restartLock.LockAsync(CancellationToken.None).Vhc();
        await Stop(throwException, NoRunId, readerRunId).Vhc();
    }

    // The run whose reader this is, which a stop made on its thread must not wait for (see _isTeardownByReader): the
    // reader's task id is its run's (StartReadingPackets), and any other caller's is no run's
    private static int CallerReaderRunId => Task.CurrentId ?? NoRunId;

    // Returns whether this call stopped it: not when it was not started, or another call is stopping it, or the
    // run that is up is not the one the caller names by its reader's id: a look that found its run at fault and
    // stops it later must not stop a run the owner has started since.
    // The call that passes the guard owns the stop: the adapter counts as stopped whatever its teardown
    // did, as the next start removes a leftover, and a stop that went unnoticed would be the worse.
    // readerRunId: the run whose reader's thread the caller is on, read before any await of its, or none.
    private async Task<bool> Stop(bool throwException, int runId = NoRunId, int readerRunId = NoRunId)
    {
        // no token: a teardown is never cut short, and what it waits for ends by itself
        using var lockResult = await _stopLock.LockAsync(CancellationToken.None).Vhc();
        return await StopUnderLock(throwException, runId, readerRunId, isBySender: false).Vhc();
    }

    private async Task<bool> StopUnderLock(bool throwException, int runId, int readerRunId, bool isBySender)
    {
        if (!IsStarted || _isStopping || (runId != NoRunId && _readerRunId != runId))
            return false;

        // the caller's reader is this run's, never a later run's
        var isByReader = readerRunId != NoRunId && readerRunId == _readerRunId;
        VhLogger.Instance.LogInformation("Stopping {AdapterName} adapter.", AdapterName);
        _isStopping = true;
        _readerRunId = NoRunId; // this run's reader leaves, even one that outlives the stop's wait
        try {
            await CloseAndRemoveAdapter(isByReader, isBySender).Vhc();
            VhLogger.Instance.LogInformation("TUN adapter stopped.");
        }
        catch (Exception ex) when (!throwException) {
            VhLogger.Instance.LogError(ex, "Failed to stop the TUN adapter. AdapterName: {AdapterName}",
                AdapterName);
        }
        finally {
            ClearRunState();
            IsStarted = false;
            _isStopping = false;
        }

        return true;
    }

    // Under the stop lock, and not once a new run has started: what is there is then that run's
    private async Task RemoveAfterOvertakingStop()
    {
        // no token, as for a stop
        using var lockResult = await _stopLock.LockAsync(CancellationToken.None).Vhc();
        if (IsStarted)
            return;

        VhLogger.Instance.LogInformation(
            "Removing what the start added after a stop overtook it. AdapterName: {AdapterName}", AdapterName);
        try {
            await CloseAndRemoveAdapter(isByReader: false, isBySender: false).Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex,
                "Could not remove what the start added after a stop overtook it. AdapterName: {AdapterName}",
                AdapterName);
        }
        finally {
            // the start wrote some of it again after the stop had cleared it
            ClearRunState();
        }
    }

    // A run's teardown, under the stop lock. Each step on its own: a close that fails must not leave the interface
    // behind, with its routes and its NAT, as after a dispose no start comes to remove them. The close's error is
    // the teardown's; a removal that fails after it is logged. The steps get no token: one cut short would leave
    // the interface behind.
    private async Task CloseAndRemoveAdapter(bool isByReader, bool isBySender)
    {
        _isTeardownByReader = isByReader;
        _isTeardownBySender = isBySender;
        try {
            ExceptionDispatchInfo? closeError = null;
            try {
                await AdapterClose(CancellationToken.None).Vhc();
            }
            catch (Exception ex) {
                closeError = ExceptionDispatchInfo.Capture(ex);
            }

            try {
                await AdapterRemove(CancellationToken.None).Vhc();
            }
            catch (Exception ex) when (closeError != null) {
                VhLogger.Instance.LogError(ex,
                    "Could not remove the TUN adapter after its close failed. AdapterName: {AdapterName}", AdapterName);
            }

            closeError?.Throw();
        }
        finally {
            _isTeardownByReader = false;
            _isTeardownBySender = false;
        }
    }

    // what a run shows of itself, which a stopped adapter has none of
    private void ClearRunState()
    {
        PrimaryAdapterIpV4 = null;
        PrimaryAdapterIpV6 = null;
        AdapterIpNetworkV4 = null;
        AdapterIpNetworkV6 = null;
        GatewayIpV4 = null;
        GatewayIpV6 = null;
        _isIpV6Unrouted = false;
    }

    /// <summary>
    /// Binds a socket to an address, which is how <see cref="ProtectSocket(Socket)"/> keeps it out of the tunnel.
    /// The default binds it to the address with any port.
    /// </summary>
    /// <param name="socket">The socket, not bound yet.</param>
    /// <param name="address">The host's primary address of the socket's IP version.</param>
    protected virtual void BindSocketToIp(Socket socket, IPAddress address)
    {
        socket.Bind(new IPEndPoint(address, 0));
    }

    /// <summary>
    /// Keeps a socket's traffic out of the tunnel by binding it to the host's primary address of its IP version.
    /// Call it before the socket is bound or connected.
    /// </summary>
    /// <param name="socket">The socket, not bound yet.</param>
    /// <returns>
    /// <see langword="true"/> if the socket is bound; <see langword="false"/> if the host has no primary address of
    /// the socket's IP version.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The adapter is disposed.</exception>
    /// <exception cref="InvalidOperationException">The socket is already bound.</exception>
    /// <exception cref="NotSupportedException">The socket is neither IPv4 nor IPv6.</exception>
    public virtual bool ProtectSocket(Socket socket)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        if (socket.LocalEndPoint != null)
            throw new InvalidOperationException("Could not protect an already bound socket.");

        // get the primary adapter IP
        var primaryAdapterIp = GetPrimaryAdapterAddress(socket.AddressFamily.IpVersion());
        if (primaryAdapterIp == null)   
            return false;

        // bind the socket to the primary adapter IP
        BindSocketToIp(socket, primaryAdapterIp);
        return true;
    }

    /// <summary>
    /// Keeps a socket's traffic to a given address out of the tunnel by binding it to the host's primary address
    /// of its IP version. Call it before the socket is bound or connected.
    /// </summary>
    /// <param name="socket">The socket, not bound yet.</param>
    /// <param name="remoteAddress">The remote address the socket will reach.</param>
    /// <returns>
    /// <see langword="true"/> if the socket is bound; <see langword="false"/> if the host has no primary address of
    /// the socket's IP version, or exactly one of the two addresses is a loopback address, which no bind can
    /// route.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The adapter is disposed.</exception>
    /// <exception cref="InvalidOperationException">The socket is already bound.</exception>
    /// <exception cref="NotSupportedException">The socket is neither IPv4 nor IPv6.</exception>
    public virtual bool ProtectSocket(Socket socket, IPAddress remoteAddress)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        if (socket.LocalEndPoint != null)
            throw new InvalidOperationException("Could not protect an already bound socket.");

        // get the primary adapter IP
        var primaryAdapterIp = GetPrimaryAdapterAddress(socket.AddressFamily.IpVersion());
        if (primaryAdapterIp == null) 
            return false;

        // could not protect loopback addresses or not needed at all, because loopback can not be routed
        if (IPAddress.IsLoopback(primaryAdapterIp) != IPAddress.IsLoopback(remoteAddress)) 
            return false;

        // bind the socket to the primary adapter IP and connect to the remote endpoint
        BindSocketToIp(socket, primaryAdapterIp);
        return true;
    }

    /// <summary>
    /// Gets the DNS servers of the network the tunnel runs over: the host's DNS servers as .NET lists them, less
    /// those the tunnel itself gives.
    /// </summary>
    /// <returns>The DNS servers; none where .NET lists none, which a platform's adapter may answer itself.</returns>
    // The machine's DNS servers as .NET lists them, but this tunnel's own: Linux lists them among systemd-resolved's
    // links. A platform where .NET lists none, Android, has its own.
    public virtual IReadOnlyList<IPAddress> GetPrimaryAdapterDnsServers()
    {
        var tunnelDnsServers = _startOptions?.DnsServers ?? [];
        return DnsUtils.GetNetworkDnsServers()
            .Where(x => !tunnelDnsServers.Contains(x))
            .ToArray();
    }

    /// <inheritdoc/>
    // Looks as an address change's look does: a socket protected by its bind cannot look past its own address
    public void RefreshPrimaryAdapterIps()
    {
        if (!IsReady || _isStarting || _restartLock.IsLocked)
            return;

        DiscoverPrimaryAdapterIps(protect: !IsSocketProtectedByBind);
    }

    private void DiscoverPrimaryAdapterIps(bool protect)
    {
        var primaryAdapterIpV4 = DiscoverPrimaryAdapterIpViaProtect(AddressFamily.InterNetwork, protect);
        var primaryAdapterIpV6 = DiscoverPrimaryAdapterIpViaProtect(AddressFamily.InterNetworkV6, protect);

        // If the primary adapter IPs are changed, update them and notify subscribers
        if (!Equals(primaryAdapterIpV4, PrimaryAdapterIpV4) || !Equals(primaryAdapterIpV6, PrimaryAdapterIpV6)) {
            PrimaryAdapterIpV4 = primaryAdapterIpV4;
            PrimaryAdapterIpV6 = primaryAdapterIpV6;
            PrimaryAdapterIpChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private IPAddress? DiscoverPrimaryAdapterIpViaProtect(AddressFamily addressFamily, bool protect)
    {
        if (!IsInSystem(addressFamily))
            return null;

        using var udpClient = new UdpClient(addressFamily);
        if (protect) {
            try {
                var ipAddress = WebDeadNetworks.First(x => x.AddressFamily == addressFamily).Prefix;
                ProtectSocket(udpClient.Client, ipAddress);
            }
            catch (Exception ex) {
                VhLogger.Instance.LogError(ex, "Failed to protect the socket for discovering primary adapter IP. AddressFamily: {AddressFamily}",
                    addressFamily);
                return null;
            }
        }
        return DiscoverPrimaryAdapterIp(udpClient);
    }

    private static IPAddress? DiscoverPrimaryAdapterIp(AddressFamily addressFamily)
    {
        if (!IsInSystem(addressFamily))
            return null;

        using var udpClient = new UdpClient(addressFamily);
        return DiscoverPrimaryAdapterIp(udpClient);
    }

    // A system without an IP version, as Linux booted with ipv6.disable=1, refuses a socket of it, which failed
    // the adapter's making: it has no address of that version to find
    private static bool IsInSystem(AddressFamily addressFamily)
    {
        return addressFamily == AddressFamily.InterNetworkV6 ? Socket.OSSupportsIPv6 : Socket.OSSupportsIPv4;
    }

    private static IPAddress? DiscoverPrimaryAdapterIp(UdpClient protectedUdpClient)
    {
        var addressFamily = protectedUdpClient.Client.AddressFamily;
        // not matter is it reachable or not, just try to get the primary adapter IP which can route to the internet
        var ipAddress = WebDeadNetworks.First(x => x.AddressFamily == addressFamily).Prefix;
        var remoteEndPoint = new IPEndPoint(ipAddress, 53);

        try {
            // IPv6 needs the addressFamily to be set
            protectedUdpClient.Connect(remoteEndPoint);
            var localEndPoint = protectedUdpClient.Client.GetLocalEndPoint();

            // in IPV6, the local ip may be some random ip for another virtual adapter.
            // valid one should be global unicast and assigned to local interfaces
            if (addressFamily.IsV6 && !IpNetwork.AllGlobalUnicastV6.Contains(localEndPoint.Address))
                throw new Exception("The discovered primary adapter IP is not assigned to any local interface.");

            // log the discovered primary adapter IP
            VhLogger.Instance.LogDebug(
                "Primary adapter IP discovered. PrimaryAdapterIp: {PrimaryAdapterIp}",
                VhLogger.Format(localEndPoint.Address));

            return localEndPoint.Address;
        }
        catch (Exception) {
            VhLogger.Instance.LogDebug("Failed to get primary adapter IP. RemoteEndPoint: {RemoteEndPoint}",
                remoteEndPoint);
            return null;
        }
    }

    private static IPAddress? BuildGatewayFromFromNetwork(IpNetwork ipNetwork)
    {
        // Check for small subnets (IPv4: /31, /32 | IPv6: /128)
        return ipNetwork is { IsV4: true, PrefixLength: >= 31 } or { IsV6: true, PrefixLength: 128 }
            ? null
            : IPAddressUtil.Increment(ipNetwork.FirstIpAddress);
    }

    /// <summary>
    /// Writes a batch of packets to the interface, one after another, with <see cref="SendPacket"/>.
    /// </summary>
    /// <remarks>A packet that is not written is dropped by itself, and the batch goes on with the next.</remarks>
    /// <param name="ipPackets">The packets.</param>
    /// <returns>
    /// A completed task, the writes being synchronous; after the tenth failed write in a row, one that ends with the stop of
    /// the run.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The adapter is not started, or is stopping or disposed, when the batch begins.
    /// </exception>
    protected override ValueTask SendPacketsAsync(IReadOnlyList<IpPacket> ipPackets)
    {
        // nothing of the batch can be written: failed as a whole, the transport counts every packet as dropped
        if (!IsReady)
            throw new InvalidOperationException("TUN adapter is not in ready state.");

        // the run the batch is for: see SendPacket
        _sendBatchRunId = _readerRunId;

        // A tenth failed write in a row ends the run: the batch stops it in a tail of its own, which the transport
        // awaits as the batch, so no packet waits on it
        for (var i = 0; i < ipPackets.Count; i++) {
            if (SendPacketCore(ipPackets[i]) is { } stopError)
                return StopBySender(stopError, ipPackets, i + 1);
        }

        return default;
    }

    // The sender's stop of its run, inside its batch, which the stop must not wait for. The rest of the batch is the
    // run's, which is over: each is dropped.
    private async ValueTask StopBySender(Exception ex, IReadOnlyList<IpPacket> ipPackets, int nextIndex)
    {
        for (var i = nextIndex; i < ipPackets.Count; i++)
            DropPacket(ipPackets[i]);

        if (await StopOnSendErrors(_sendBatchRunId).Vhc())
            OnUnrequestedStop(ex);
    }

    /// <summary>
    /// Writes one packet to the interface, retrying with doubling waits while it cannot take it (see
    /// <see cref="VpnAdapterSettings.MaxPacketSendDelay"/>), after which the packet is dropped with a warning.
    /// </summary>
    /// <remarks>
    /// It does not throw. A packet the interface refuses during a stop or a start is dropped, and so is one whose
    /// write fails, or that finds the adapter stopped, or started again since its batch began. A dropped packet is
    /// counted as dropped, not sent, so call it only from <see cref="SendPacketsAsync"/>. Ten failed writes in a row
    /// stop the adapter, which then restarts itself or raises <see cref="Failed"/>; this call starts that stop and does
    /// not wait for it. A send without a failed write, a drop included, resets the count.
    /// </remarks>
    /// <param name="ipPacket">The packet.</param>
    protected void SendPacket(IpPacket ipPacket)
    {
        // the tenth failed write in a row stops the run, started here and not waited for, as the batch does
        if (SendPacketCore(ipPacket) is { } stopError)
            _ = StopBySender(stopError, [], 0).AsTask();
    }

    // Returns the write error that ends the run, the tenth in a row; null otherwise
    private Exception? SendPacketCore(IpPacket ipPacket)
    {
        // Stopped under its batch, as by the failed writes before it: the packet goes with the run. By the run and
        // not by the state alone: the sender's own stop does not wait for its batch, so a start may have opened the
        // next run by the batch's next packet, which is not that run's
        if (!IsReady || _readerRunId != _sendBatchRunId) {
            DropPacket(ipPacket);
            return null;
        }

        try {
            SendPacketInternal(ipPacket);
            _writeErrorCount = 0;
            return null;
        }
        // The packet's own loss, never the batch's: thrown on, the failure made the transport count the packets
        // written before it as dropped, and left the ones after it untried
        catch (Exception ex) {
            LogPacket(ipPacket, ex, "Could not write a packet to the TUN adapter.");
            DropPacket(ipPacket);

            // too many errors in a row: the adapter is broken, so its batch stops it, and recovers or tells the owner
            _writeErrorCount++;
            return _writeErrorCount >= MaxIoErrorCount ? ex : null;
        }
    }

    // The reader's or the sender's stop on its own I/O errors never waits for the stop lock: a stop that
    // holds it may be waiting for that very reader or batch, and the teardown is that stop's anyway. It stops only
    // the run the errors came from, checked under the lock: a stop and a restart may have replaced it. The
    // errors of no run stop nothing: a start under way has no device yet for the sender to write to, and no run
    // id either, so the sender's errors would end that start.
    private async Task<bool> StopOnReadErrors(int runId)
    {
        // a try that ends at once, before any await: the reader waits for nothing it may hold up
        using var lockResult = await _stopLock.LockAsync(TimeSpan.Zero, CancellationToken.None).Vhc();
        return lockResult.Succeeded && runId != NoRunId && _readerRunId == runId &&
               await StopUnderLock(throwException: false, NoRunId, readerRunId: runId, isBySender: false).Vhc();
    }

    private async Task<bool> StopOnSendErrors(int runId)
    {
        using var lockResult = await _stopLock.LockAsync(TimeSpan.Zero, CancellationToken.None).Vhc();
        return lockResult.Succeeded && runId != NoRunId && _readerRunId == runId &&
               await StopUnderLock(throwException: false, NoRunId, NoRunId, isBySender: true).Vhc();
    }

    private void SendPacketInternal(IpPacket ipPacket)
    {
        // try to send the packet with exponential backoff
        var sent = false;
        var delay = 5;
        while (true) {
            // break if the packet is sent
            if (WritePacket(ipPacket)) {
                sent = true;
                break;
            }

            // a stop: the packet goes with the run, and no wait here holds the stop. A start, a restart's too,
            // opens its device last: a packet before finds none, and would wait out the backoff for nothing
            if (!IsReady || _isStarting) {
                DropPacket(ipPacket);
                return;
            }

            // break if delay exceeds the max delay
            if (delay > _maxPacketSendDelayMs)
                break;

            // wait for the next try
            delay *= 2;
            Thread.Sleep(delay);
            WaitForTunWrite();
        }

        // the retries ran out: the packet is given up, which is a drop, not a packet sent
        if (!sent) {
            VhLogger.Instance.LogWarning("Failed to send packet via TUN adapter. AdapterName: {AdapterName}",
                AdapterName);
            DropPacket(ipPacket);
        }
    }

    // Its task's id is its run's, so a stop made on it does not wait for itself. Never faults: a stop waits for the
    // task.
    private void RunReader()
    {
        try {
            StartReadingPackets();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "The TUN adapter's reader ended by an error.");
        }
    }

    /// <summary>
    /// Waits for this run's reader to end, for an adapter about to free what the reader uses. A stop made on the
    /// reader's own thread, by its read errors or by a subscriber, does not wait for itself.
    /// </summary>
    /// <param name="timeout">The longest wait.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>
    /// A task whose result is <see langword="true"/> if the reader has ended, or the stop is the reader's own;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    protected async Task<bool> WaitForReader(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (_isTeardownByReader)
            return true;

        // the reader never faults (RunReader), so its end is all there is to wait for
        try {
            await _readerTask.WaitAsync(timeout, cancellationToken).Vhc();
            return true;
        }
        catch (TimeoutException) {
            return false;
        }
    }

    /// <summary>
    /// Waits for the batch being sent to end, for an adapter that has cleared the handle its WritePacket
    /// uses: that batch may still hold the handle, a later one finds it cleared. The sender writes its
    /// flag with no fence, so a process-wide barrier before the wait makes a flag set before the clearing
    /// seen here, and one after it makes all the batch did before clearing its flag seen too (ARM64 may
    /// show the clearing first). A stop made by this adapter's sender, on its own errors, does not wait for
    /// itself.
    /// </summary>
    /// <param name="timeout">The longest wait.</param>
    /// <returns><see langword="true"/> if no batch is being sent, or the call is the sender's own; otherwise, <see langword="false"/>.</returns>
    protected bool WaitForSender(TimeSpan timeout)
    {
        if (_isTeardownBySender)
            return true;

        Interlocked.MemoryBarrierProcessWide();
        var stopwatch = Stopwatch.StartNew();
        var spinWait = new SpinWait();
        while (IsSendingBatch) {
            if (stopwatch.Elapsed > timeout)
                return false;

            // never a sleep, a whole timer tick: under traffic, a check may meet one batch after another
            spinWait.SpinOnce(sleep1Threshold: -1);
        }

        Interlocked.MemoryBarrierProcessWide();
        return true;
    }

    /// <summary>
    /// Reads packets from the interface and hands each to the transport's receivers, until a stop retires this
    /// run. It runs on the reader's task; ten read errors in a row stop the adapter.
    /// </summary>
    /// <remarks>A packet whose read ends after the run is retired is dropped, not handed on.</remarks>
    protected virtual void StartReadingPackets()
    {
        // Read packets from TUN adapter while this reader's run is the current one: a stop retires it, so
        // a reader held in a subscriber past its stop's wait leaves instead of joining the next run
        var runId = Task.CurrentId ?? -1;
        while (_readerRunId == runId) {
            try {
                // read next packet; no packet: wait before retrying
                var packet = ReadPacket(_mtu);

                // Retired while it read: a start may have opened the next run since, whose own reader is at work,
                // so what this one took, a packet of that run perhaps, is handed to no one beside it
                if (_readerRunId != runId) {
                    packet?.Dispose();
                    break;
                }

                if (packet == null)
                    WaitForTunRead();

                // a read with no exception, the wait's included, ends the reader's run of errors
                _readErrorCount = 0;
                if (packet == null)
                    continue;

                // process the packet
                OnPacketReceived(packet);
            }
            catch (Exception) when (_readerRunId != runId) {
                break; // normal stop
            }
            catch (Exception ex) {
                VhLogger.Instance.LogError(ex, "Error in reading packets from TUN adapter.");
                _readErrorCount++;
                if (_readErrorCount < MaxIoErrorCount)
                    continue;

                // Too many errors in a row: the adapter is broken, so stop it, and recover or tell the
                // owner. Only here, not after the loop: a reader that ends with its run's stop may end
                // late, after a restart has started another run, which it must leave be. The loop's
                // check ends it: this stop, or another one under way, has retired its run.
                // the reader's loop is sync: its one block, on its stop
                if (StopOnReadErrors(runId).VhWaitSync())
                    OnUnrequestedStop(ex);
            }
        }

        VhLogger.Instance.LogDebug("Finish reading the packets from the TUN adapter.");
    }

    /// <summary>
    /// Reads one packet into an array rented from <see cref="ArrayPool{T}.Shared"/>, with
    /// <see cref="ReadPacket(byte[])"/>.
    /// </summary>
    /// <param name="mtu">The size of the array to rent: the run's MTU.</param>
    /// <returns>The packet, which owns the array, or <see langword="null"/> if none is ready.</returns>
    /// <exception cref="ArgumentException">The bytes read are no valid IP packet.</exception>
    protected virtual IpPacket? ReadPacket(int mtu)
    {
        var rentedArray = ArrayPool<byte>.Shared.Rent(mtu);
        try {
            // the bytes read alone: past them the array holds an earlier read's
            var length = ReadPacket(rentedArray);
            if (length != 0)
                return PacketBuilder.Attach(PacketMemory.FromRentedArray(rentedArray, length));
        }
        catch {
            ArrayPool<byte>.Shared.Return(rentedArray);
            throw;
        }

        // no packet ready
        ArrayPool<byte>.Shared.Return(rentedArray);
        return null;
    }

    // The OS's network events reach the adapter through its listener (NetworkChangeListener), never by a handler of
    // its own on them, which would keep an adapter that was never disposed alive for the process's life
    internal void HandleNetworkAddressChanged()
    {
        _ = CheckInterfaceAndAddresses(CancellationToken.None);
    }

    // One flow, the interface first: its look holds the restart lock across its await, and the addresses' look, which
    // skips a change while that lock is taken, would drop this one. Never throws, as neither does
    private async Task CheckInterfaceAndAddresses(CancellationToken cancellationToken)
    {
        await CheckAdapterInterface(cancellationToken).Vhc();
        await CheckPrimaryAdapterAddresses().Vhc();
    }

    // a link set down on Linux keeps its address, so only this event tells of it
    internal void HandleNetworkAvailabilityChanged()
    {
        _ = CheckAdapterInterface(CancellationToken.None);
    }

    // The OS says its network moved: is our own interface still enabled? A disabled adapter gives no I/O
    // error, its reads just stop, and its routes and DNS servers go with it, so the host's traffic leaves
    // outside the tunnel while the session shows connected: these events are the one signal of it. Under
    // the restart lock, so no restart runs between the look and the stop. An event during a start is
    // dropped here, and the start looks once at its end. Never throws: a cancel ends the look quietly, as the start
    // or the restart that asked for it is ending. It only tries the lock, never waits for it.
    private async Task CheckAdapterInterface(CancellationToken cancellationToken)
    {
        if (!CheckAdapterInterfaceAfterNetworkChanged || !IsStarted || !_keepStarted || _isStarting ||
            IsDisposing || IsDisposed)
            return;

        try {
            using var lockScope = await _restartLock.LockAsync(TimeSpan.Zero, cancellationToken).Vhc();
            if (!lockScope.Succeeded || !IsStarted || !_keepStarted || _isStarting || IsDisposing || IsDisposed)
                return;

            if (await IsAdapterInterfaceEnabled(cancellationToken).Vhc())
                return;

            // the stop is never cut short, as any stop
            VhLogger.Instance.LogWarning("The VPN adapter's interface is gone or disabled.");
            if (await Stop(false).Vhc())
                OnUnrequestedStop(new InvalidOperationException("The VPN adapter's interface is gone or disabled."));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // the start or the restart that asked is ending
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not check the VPN adapter's interface.");
        }
    }

    // Our interface, by our name or our address, still on the IP stack, which a disabled adapter leaves
    // (Windows). Never its operational status: a fresh interface may report Down for a while after its
    // start, and a look then would stop a good start
    /// <summary>
    /// Determines whether the adapter's interface is still on the host's IP stack, found by its name or its
    /// address. Its operational status is not consulted: a fresh interface may report down for a while.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>
    /// A task whose result is <see langword="true"/> if the interface is there; otherwise, <see langword="false"/>.
    /// </returns>
    protected virtual Task<bool> IsAdapterInterfaceEnabled(CancellationToken cancellationToken)
    {
        var adapterAddresses = new[] { AdapterIpNetworkV4?.Prefix, AdapterIpNetworkV6?.Prefix }.OfType<IPAddress>().ToArray();
        var isEnabled = NetworkInterface.GetAllNetworkInterfaces()
            .Any(ni => ni.Name.Equals(AdapterName, StringComparison.OrdinalIgnoreCase) ||
                       ni.GetIPProperties().UnicastAddresses.Any(a => adapterAddresses.Contains(a.Address)));

        return Task.FromResult(isEnabled);
    }

    // Restarts, or rediscovers the primary IPs, where the host's addresses moved since the last look.
    // Never throws: the OS raises it on a thread of its own, and a start that succeeded must not fail by it.
    private async Task CheckPrimaryAdapterAddresses()
    {
        if (_isStarting || _isStopping || _restartLock.IsLocked || IsDisposing || IsDisposed)
            return;

        try {
            // check if primary adapter addresses actually changed
            var currentAddresses = GetPrimaryAdapterAddresses();
            if (currentAddresses.SetEquals(_lastPrimaryAdapterAddresses))
                return;

            // a run that could not take IPv6 ends where the host has some of its own now
            if (await EndRunIfIpV6Unrouted(currentAddresses).Vhc()) {
                _lastPrimaryAdapterAddresses = currentAddresses;
                return;
            }

            var isSameNetworks = IsSameNetworks(currentAddresses, _lastPrimaryAdapterAddresses);

            // a change a restart handles is recorded by its start: recorded here, a restart that a start under way
            // drops would leave that start's look at its end no change to see
            if (currentAddresses.Count == 0 || isSameNetworks || !RestartAfterNetworkAddressChanged)
                _lastPrimaryAdapterAddresses = currentAddresses;

            // no primary network adapter up: nothing to look for. The empty set is recorded, so any address
            // that comes back, the old one included, is a network change
            if (currentAddresses.Count == 0)
                return;

            // new addresses on the same networks: the OS rotated a temporary IPv6 address. The adapter needs its
            // primary IPs again, not a restart, whose teardown would let the host's traffic pass outside the
            // tunnel meanwhile. A socket protected by its bind cannot look past its own address, so the look is
            // unprotected there: the dead networks it aims at stay out of the tunnel's routes
            if (isSameNetworks) {
                VhLogger.Instance.LogInformation("Network addresses changed within the same networks.");
                DiscoverPrimaryAdapterIps(protect: !IsSocketProtectedByBind);
                return;
            }

            // an adapter that needs no restart takes the new network's primary IPs, looking as above, then
            // tells its owner, whose connections from the old networks are dead
            VhLogger.Instance.LogInformation("Network address changed.");
            if (!RestartAfterNetworkAddressChanged) {
                DiscoverPrimaryAdapterIps(protect: !IsSocketProtectedByBind);
                OnPrimaryNetworkChanged();
                return;
            }

            // a restart is for a started adapter: a stopped one waits for its retry, or for its owner.
            // On the pool: the lock is free, so the restart's stop would run here, inside a start's end
            if (IsStarted && _keepStarted) {
                var keepStartedToken = _keepStartedCts.Token; // this run's, not a later one's
                _ = Task.Run(() => RunRestart(keepStartedToken), keepStartedToken);
            }
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not check the primary adapter addresses.");
        }
    }

    /// <summary>
    /// Raises <see cref="PrimaryNetworkChanged"/>.
    /// </summary>
    // protected, so a test adapter raises it: a test never moves the host's network
    protected void OnPrimaryNetworkChanged()
    {
        PrimaryNetworkChanged?.Invoke(this, EventArgs.Empty);
    }

    // The host has an IPv6 address of its own now, which this run could not take into the tunnel: the run ends, as
    // its start had failed on such a host. Left up, it showed connected while the host's IPv6 left beside the
    // tunnel. Returns whether it ended the run. By the host's addresses, never by its routes: a route that comes
    // back raises no event, and a translated network (NPTv6) gives the host no global address.
    private async Task<bool> EndRunIfIpV6Unrouted(IEnumerable<IPAddress> hostAddresses)
    {
        // the run first, then its mark: the stop below ends this run alone, never one the owner has started since
        var runId = _readerRunId;
        if (runId == NoRunId || !_isIpV6Unrouted || !HasIpV6OfItsOwn(hostAddresses))
            return false;

        var ex = CreateIpV6UnroutedException(innerException: null);
        VhLogger.Instance.LogError(ex, "The host has IPv6 now, which the VPN adapter does not route. Stopping it.");
        if (!await Stop(throwException: false, runId).Vhc())
            return false;

        OnUnrequestedStop(ex);
        return true;
    }

    // any but a link's own address (fe80::/10), which reaches nothing beyond its link
    private static bool HasIpV6OfItsOwn(IEnumerable<IPAddress> hostAddresses)
    {
        return hostAddresses.Any(x => x.IsV6 && !x.IsIPv6LinkLocal);
    }

    private static InvalidOperationException CreateIpV6UnroutedException(Exception? innerException)
    {
        return new InvalidOperationException(
            "Could not keep IPv6 inside the VPN: the VPN's interface refused its IPv6 address, and this device has " +
            "IPv6 of its own, which would go outside the VPN. To connect, turn IPv6 off on this device's network, or " +
            "turn it on for the VPN's interface.", innerException);
    }

    // The same networks: each IPv4 address, and each IPv6 one by its /64, as the OS rotates its temporary IPv6
    // addresses within their prefix (RFC 8981), daily on Windows
    internal static bool IsSameNetworks(IEnumerable<IPAddress> addresses, IEnumerable<IPAddress> otherAddresses)
    {
        return GetNetworks(addresses).SetEquals(GetNetworks(otherAddresses));
    }

    private static HashSet<IpNetwork> GetNetworks(IEnumerable<IPAddress> addresses)
    {
        return addresses
            .Select(address => new IpNetwork(address, address.IsV6 ? 64 : 32))
            .ToHashSet();
    }

    private static bool IsPrimaryAdapter(NetworkInterface networkInterface)
    {
        return networkInterface.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
               networkInterface.NetworkInterfaceType != NetworkInterfaceType.Tunnel &&
               !networkInterface.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase);
    }

    // The host's addresses, less our own adapter's: Windows and Linux name it after us, but Android's
    // tun0 and iOS's utunN are known by their address alone. By the address, not the network: a client's
    // virtual network is the server's whole pool, which a LAN may share. internal virtual, so a test's adapter
    // names the host's addresses itself: a test never moves the host's network.
    internal virtual HashSet<IPAddress> GetPrimaryAdapterAddresses()
    {
        var adapterAddresses = new[] { AdapterIpNetworkV4?.Prefix, AdapterIpNetworkV6?.Prefix }.OfType<IPAddress>().ToArray();
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(IsPrimaryAdapter)
            .Where(ni => ni.OperationalStatus == OperationalStatus.Up)
            .Where(ni => !ni.Name.Equals(AdapterName, StringComparison.OrdinalIgnoreCase))
            .Select(ni => ni.GetIPProperties().UnicastAddresses.Select(a => a.Address).ToArray())
            .Where(addresses => !addresses.Any(adapterAddresses.Contains))
            .SelectMany(addresses => addresses)
            .ToHashSet();
    }

    private readonly AsyncLock _restartLock = new();

    /// <summary>
    /// Stops the adapter and starts it again with its last start's options, after two seconds.
    /// </summary>
    /// <remarks>
    /// A restart already under way, an owner's start under way, the owner's stop or a disposal makes it return
    /// without restarting; the stop or disposal is checked again after the two seconds. A failed start leaves the adapter stopped, and the adapter answers that itself: it retries with
    /// <see cref="VpnAdapterSettings.AutoRestart"/>, else raises <see cref="Failed"/>.
    /// </remarks>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <exception cref="InvalidOperationException">The adapter has never been started.</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled, or the owner stopped the adapter or started it again meanwhile.
    /// </exception>
    public async Task Restart(CancellationToken cancellationToken)
    {
        // The keeping first, then the options: an owner's start that comes between the two reads replaces the keeping
        // this restart has, which the look under the lock finds out, where its own options with the new start's
        // keeping would start over that start's run
        var keepStartedCts = _keepStartedCts;
        var startOptions = _startOptions ?? throw new InvalidOperationException("The adapter has not been started.");

        // the owner's stop ends this restart too, whatever token the caller passed; only that stop
        // makes a stopped adapter nobody's concern
        var keepStartedToken = keepStartedCts.Token;
        if (!_keepStarted || keepStartedToken.IsCancellationRequested)
            return; // the owner stopped it: nothing to restart

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, keepStartedToken);
        var runId = await RestartUnderLock(startOptions, keepStartedCts, cancellationTokenSource.Token).Vhc();

        // outside the restart lock: a handler that stops or disposes the adapter waits for that lock
        if (runId != NoRunId)
            RaiseStarted(startOptions, runId);

        // an address change or a disable during the restart was left to it: see them now, outside the lock
        await CheckPrimaryAdapterAddresses().Vhc();
        await CheckAdapterInterface(cancellationToken).Vhc();
    }

    // Returns the run it started, or NoRunId when it started none.
    private async Task<int> RestartUnderLock(VpnAdapterOptions startOptions, CancellationTokenSource keepStartedCts,
        CancellationToken cancellationToken)
    {
        var keepStartedToken = keepStartedCts.Token;
        using var lockScope = await _restartLock.LockAsync(TimeSpan.Zero, cancellationToken).Vhc();
        if (!lockScope.Succeeded)
            return NoRunId; // already in progress

        // A stop or a disposal clears the keep flag, waits for this lock and then stops the adapter, so a
        // restart that sees the stop begun starts nothing; one already starting runs to its end, for that stop.
        // An owner's start under way is left alone: it looks at the addresses itself at its end. So is the run of
        // an owner's start that has come and gone since this restart read its keeping and its options: the
        // restart is for the run before it.
        if (!_keepStarted || _isStarting || IsDisposing || IsDisposed ||
            _keepStartedCts != keepStartedCts || !ReferenceEquals(_startOptions, startOptions))
            return NoRunId;

        VhLogger.Instance.LogInformation("Restarting VPN Adapter");
        try {
            // stop the adapter first, make sure ip discovery use correct routes
            await Stop(throwException: true).Vhc();
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).Vhc();
            if (!_keepStarted || IsDisposing || IsDisposed)
                return NoRunId;

            // start the adapter with the same options; the start reads the primary IPs itself, with the adapter off.
            // The owner's stops as they are now: one that came before canceled this restart's keeping, seen above
            return await StartCore(startOptions, Volatile.Read(ref _ownerStopCount), cancellationToken).Vhc();
        }
        // this restart's own failure, not the owner's stop ending it: the adapter answers it
        catch (Exception ex) when (!keepStartedToken.IsCancellationRequested) {
            OnUnrequestedStop(ex);
            throw;
        }
    }

    /// <summary>
    /// Gets the number that names the run that is up, or 0 when none is: before a start has brought the adapter up,
    /// and from its stop on. Each run has its own.
    /// </summary>
    /// <remarks>
    /// A platform's adapter reads it before it looks at what the run's options asked for, and hands it to
    /// <see cref="StopOnFailure"/> when the look fails.
    /// </remarks>
    protected int RunId => _readerRunId;

    /// <summary>
    /// Stops a run for a failure of the adapter's own that it cannot go on with, as its I/O errors do: the adapter
    /// then starts itself again with <see cref="VpnAdapterSettings.AutoRestart"/>, or raises <see cref="Failed"/>.
    /// </summary>
    /// <param name="ex">The failure, which <see cref="Failed"/> hands its subscribers.</param>
    /// <param name="runId">The run the failure was found in, by its <see cref="RunId"/>.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <remarks>
    /// It does nothing when that run is no longer the one that is up, as when the owner has stopped the adapter, or
    /// started it again, since the failure was found; nor for 0, or when another call is stopping the run. A teardown
    /// that fails is logged. Never call it from the reader's or the sender's thread, whose stop must not wait for
    /// itself.
    /// </remarks>
    // For what goes wrong after the start, with no caller to throw to: a platform's adapter that finds, on a change of
    // the host's network, that it can no longer keep what the run's options asked for
    protected async Task StopOnFailure(Exception ex, int runId)
    {
        if (runId != NoRunId && await Stop(throwException: false, runId).Vhc())
            OnUnrequestedStop(ex);
    }

    // The adapter stopped on its own: by I/O errors, or by a restart whose start failed. With AutoRestart
    // it starts itself again after the delay, as long as its owner keeps it started; else the owner hears
    // Failed and must act, as nothing else starts it again.
    private void OnUnrequestedStop(Exception ex)
    {
        // still up: a caller's own cancellation ended its restart before the stop
        if (IsStarted || !_keepStarted || IsDisposing || IsDisposed)
            return;

        if (_autoRestart) {
            VhLogger.Instance.LogWarning(ex, "The VPN adapter is down. Restarting it in {Delay} seconds...",
                AutoRestartDelay.TotalSeconds);
            _ = RetryRestart(_keepStartedCts.Token);
            return;
        }

        // on a task of its own: a subscriber ends its session and disposes this adapter, which must not
        // run on the adapter's I/O thread, nor under the restart lock
        VhLogger.Instance.LogError(ex, "The VPN adapter is down and stays down.");
        var failed = Failed; // this run's subscribers, not a later one's
        var keepStartedCts = _keepStartedCts; // this run's owner: its stop or disposal cancels it, its next start replaces it
        Task.Run(() => RaiseFailed(failed, ex, keepStartedCts));
    }

    // The task runs later than the failure: an owner that has stopped or disposed the adapter since must not hear
    // of it after its own stop, and one that has started it again has another run, whatever its state by now. Nor
    // one whose start has failed since: its caller has that start's exception, and nothing is kept started.
    private void RaiseFailed(EventHandler<Exception>? failed, Exception ex, CancellationTokenSource keepStartedCts)
    {
        if (keepStartedCts.IsCancellationRequested || keepStartedCts != _keepStartedCts || !_keepStarted || IsStarted ||
            IsDisposing || IsDisposed)
            return;

        VhInvoker.TryInvoke("raise the adapter's Failed event", LogLevel.Error, () => failed?.Invoke(this, ex));
    }

    // A restart on a task of its own. Its failure is logged and answered by Restart.
    private async Task RunRestart(CancellationToken cancellationToken)
    {
        try {
            await Restart(cancellationToken).Vhc();
        }
        catch (Exception) {
            // logged and answered by Restart
        }
    }

    // The retry of a failed restart, unless something started the adapter meanwhile
    private async Task RetryRestart(CancellationToken cancellationToken)
    {
        try {
            await Task.Delay(AutoRestartDelay, cancellationToken).Vhc();
        }
        catch (OperationCanceledException) {
            return; // the owner's stop
        }

        if (!IsStarted)
            await RunRestart(cancellationToken).Vhc();
    }

    /// <summary>
    /// Stops the adapter, after any restart under way ends, before the transport is disposed.
    /// </summary>
    protected sealed override void PreDispose()
    {
        _keepStarted = false;
        _keepStartedCts.TryCancel();

        // Sync by Dispose's contract (the owner's exception to rule 13, 2026-11-30): its one block, on the pool, as no
        // caller's synchronization context is needed; after DisposeAsync it finds the adapter stopped. A teardown that
        // fails is logged
        var readerRunId = CallerReaderRunId;
        Task.Run(() => StopAfterRestart(throwException: false, readerRunId)).VhWaitSync();
        base.PreDispose();
    }

    /// <inheritdoc/>
    /// <remarks>It ends the wait of a <see cref="DisposeAsync"/> that found another close under way, last, after a platform's
    /// own release.</remarks>
    protected override void DisposeUnmanaged()
    {
        base.DisposeUnmanaged();
        _closed.TrySetResult();
    }

    /// <summary>
    /// Stops watching the host's network changes, raises <see cref="Disposed"/>, then disposes the transport.
    /// </summary>
    protected override void DisposeManaged()
    {
        _networkChangeListener.Dispose();

        // notify the subscribers that the adapter is disposed; a failed handler must not stop the release
        VhInvoker.TryInvoke("raise the adapter's Disposed event", LogLevel.Error,
            () => Disposed?.Invoke(this, EventArgs.Empty));
        Disposed = null;

        base.DisposeManaged();
    }
}