using Ga4.Trackers;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Trackers;
using VpnHood.Core.Filtering.Abstractions;
using VpnHood.Net.Packets;
using VpnHood.Core.Server.Access;
using VpnHood.Core.Server.Access.Configurations;
using VpnHood.Core.Server.NatMappings;
using VpnHood.Core.Server.Access.Managers;
using VpnHood.Core.Server.Access.Messaging;
using VpnHood.Core.Server.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Jobs;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Sockets;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Channels;
using VpnHood.Core.Tunneling.Messaging;
using VpnHood.Core.Tunneling.ProbeResistance;
using VpnHood.Core.Tunneling.Utils;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Core.Common.Configuration;

namespace VpnHood.Core.Server;

/// <summary>
/// Represents a server's sessions: it makes them for the clients, keeps their usage, and syncs it with the access
/// manager.
/// </summary>
public class SessionManager : IAsyncDisposable, IDisposable, ISessionResponseHandler
{
    private bool _disposing; // a close has begun, either one; under the registration lock
    private bool _disposed; // the release has run
    private readonly AsyncLock _disposeLock = new();

    // the quick close cancels the graceful one's last sync. It has no timer, so it needs no disposal, and a graceful
    // close under way may still link to it
    private readonly CancellationTokenSource _closeCancellationTokenSource = new();
    private readonly IAccessManager _accessManager;
    private readonly ISocketFactory _socketFactory;
    private readonly IVpnAdapter? _vpnAdapter;
    private readonly NatMappingWatcher? _natMappingWatcher;
    private readonly Lock _natMappingWatchLock = new();
    private readonly TimeSpan _deadSessionTimeout;
    private readonly Job _heartbeatJob;
    private readonly SessionLocalService _sessionLocalService;
    private readonly SessionUsageReporter _usageReporter;
    private readonly VirtualIpManager _virtualIpManager;

    // a session's making and listing, and a configuration's policy with its apply to the listed sessions, one at a
    // time: no session is made with a policy and listed after the next one has reached the listed ones
    private readonly Lock _registrationLock = new();
    private SessionPolicy _policy;
    private byte[] _serverSecret;
    private bool _sessionsRecovered;

    private SessionPolicy Policy => Volatile.Read(ref _policy);
    internal NetFilter NetFilter => Policy.NetFilter;
    internal Version ServerVersion { get; }
    internal ConcurrentDictionary<ulong, Session> Sessions { get; } = new();
    internal TrackingOptions TrackingOptions => Policy.TrackingOptions;
    internal SessionOptions SessionOptions => Policy.SessionOptions;
    internal ITracker? Tracker { get; }
    // Whether TCP packets of the version have a way out now: the adapter carries the version and its NAT
    // translates it. WinNAT translates no IPv6; an adapter on a host whose address of the version is not
    // up yet, or one down after a failed restart, carries none.
    internal bool IsVpnAdapterSupported(IpVersion ipVersion) =>
        _vpnAdapter != null && _vpnAdapter.IsNatSupported(ipVersion) && _vpnAdapter.IsIpVersionSupported(ipVersion);

    internal bool HasVpnAdapter => _vpnAdapter != null;

    internal IpNetwork VirtualIpNetworkV4 => _virtualIpManager.IpNetworkV4;
    internal IpNetwork VirtualIpNetworkV6 => _virtualIpManager.IpNetworkV6;

    internal RequestProof RequestProof { get; private set; }

    internal byte[] ServerSecret {
        get => _serverSecret;
        set {
            // Derive once when configuration changes, rather than on each incoming TCP stream.
            var proof = new RequestProof(value);
            _serverSecret = value;
            RequestProof = proof;
        }
    }

    internal SessionManager(
        IAccessManager accessManager,
        ISocketFactory socketFactory,
        ITracker? tracker,
        IVpnAdapter? vpnAdapter,
        NatMappingWatcher? natMappingWatcher,
        NetFilter netFilter,
        Version serverVersion,
        string storagePath,
        SessionManagerOptions options)
    {
        _accessManager = accessManager ?? throw new ArgumentNullException(nameof(accessManager));
        _socketFactory = socketFactory ?? throw new ArgumentNullException(nameof(socketFactory));
        _vpnAdapter = vpnAdapter;
        _natMappingWatcher = natMappingWatcher;
        _serverSecret = VhUtils.GenerateKey(128);
        RequestProof = new RequestProof(_serverSecret);
        _deadSessionTimeout = options.DeadSessionTimeout;
        _sessionLocalService = new SessionLocalService(Path.Combine(storagePath, "sessions"), Sessions);
        _usageReporter = new SessionUsageReporter(_accessManager, this, options.StatusTimeout);
        _virtualIpManager = new VirtualIpManager(options.VirtualIpNetworkV4, options.VirtualIpNetworkV6,
            Path.Combine(storagePath, "last-virtual-ips.json"));

        Tracker = tracker;
        _policy = new SessionPolicy(netFilter, new SessionOptions(), new TrackingOptions());
        ServerVersion = serverVersion;
        if (_vpnAdapter != null)
            _vpnAdapter.PacketReceived += VpnAdapter_PacketReceived;

        if (_natMappingWatcher != null)
            _natMappingWatcher.MappingAdded += NatMappingWatcher_MappingAdded;

        _heartbeatJob = new Job(SendHeartbeat, options.HeartbeatInterval, "Heartbeat");
    }

    private async Task<Session> CreateSessionInternal(
        SessionResponseEx sessionResponseEx,
        IPEndPointPair ipEndPointPair,
        string requestId,
        bool isRecovery,
        CancellationToken cancellationToken)
    {
        // a recovered session is made from its local record; a new one gets new virtual IPs
        var localData = isRecovery
            ? await GetLocalData(sessionResponseEx, cancellationToken).Vhc()
            : null;

        var virtualIps = localData?.VirtualIps ?? await _virtualIpManager.Allocate(cancellationToken).Vhc();

        // add to sessions
        if (TryAddSession(sessionResponseEx, virtualIps, localData, out var session)) {
            await _sessionLocalService.Update(session, cancellationToken).Vhc();
            return session;
        }

        // a recovery goes on with the session another recovery listed meanwhile; a new session's ID is never listed
        if (isRecovery)
            return session;

        throw new ServerSessionException(ipEndPointPair.RemoteEndPoint, session, SessionErrorCode.SessionError,
            requestId, "Could not add session to collection.");
    }

    // A configuration's policy, for the sessions made from now on and the listed ones, which take it before this
    // returns. It takes no token: a publication stopped half-way would leave some sessions on the old policy
    internal void Configure(SessionPolicy policy)
    {
        var blockedChannels = new List<IStreamForwardingChannel>();
        try {
            lock (_registrationLock) {
                Volatile.Write(ref _policy, policy);
                foreach (var session in Sessions.Values)
                    session.ApplyPolicy(policy, blockedChannels);
            }
        }
        finally {
            // out of the lock, which every session's making waits for, and on a throw too: a channel its session gave
            // up is in no record a retry could find. Asked for, not waited for: a channel's copy ends at its close
            foreach (var channel in blockedChannels)
                _ = channel.TryDisposeAsync();
        }

        // the NAT watch follows the policy's TrackLocalPort
        UpdateNatMappingWatch();
    }

    // Made with the policy in force, given its virtual IPs and listed, under the registration lock: a configuration
    // either finds it listed or is the one it is made with, and a close either finds it listed or has it refused.
    // False, with none made, where its ID is listed with a session that needs no recovery, which it gives: one another
    // recovery made meanwhile, or a closed one
    private bool TryAddSession(SessionResponseEx sessionResponseEx, VirtualIpBundle virtualIps,
        SessionLocalData? localData, out Session session)
    {
        var extraData = sessionResponseEx.ExtraData != null
            ? JsonUtils.Deserialize<SessionExtraData>(sessionResponseEx.ExtraData)
            : new SessionExtraData();

        lock (_registrationLock) {
            // the close's loop may have passed: a session listed now would never be closed
            ObjectDisposedException.ThrowIf(_disposing, this);

            var listedSession = GetSessionById(sessionResponseEx.SessionId);
            if (!NeedsRecovery(listedSession)) {
                session = listedSession;
                return false;
            }

            session = new Session(
                accessManager: _accessManager,
                vpnAdapter: _vpnAdapter,
                socketFactory: _socketFactory,
                sessionResponseEx: sessionResponseEx,
                policy: _policy,
                extraData: extraData,
                virtualIps: virtualIps,
                allowTcpPacket: localData?.AllowTcpPacket,
                allowTcpForwarding: localData?.AllowTcpForwarding,
                startPadding: localData?.StartPadding);

            // it holds its virtual IPs from here until DisposeSession; one that cannot have them is not left half-built
            try {
                _virtualIpManager.Add(virtualIps, session);
            }
            catch {
                DisposeSession(session);
                throw;
            }

            // in place of one an idle removal has disposed but not yet taken off the list
            Sessions[session.SessionId] = session;
            return true;
        }
    }

    // not in memory, or disposed though still open: an idle removal has stopped it, and its client may come back
    private static bool NeedsRecovery([NotNullWhen(false)] Session? session)
    {
        return session is null or { IsDisposed: true, Response.ErrorCode: SessionErrorCode.Ok };
    }

    // A recovered session's local record, which gives it its virtual IPs, its protocol and its hello's terms: no IP
    // goes to two sessions, its UDP does not count on the access manager to keep the protocol, and its client goes on
    // as its hello told it
    private async Task<SessionLocalData> GetLocalData(SessionResponseEx sessionResponseEx,
        CancellationToken cancellationToken)
    {
        var localData = await _sessionLocalService.Get(sessionResponseEx.SessionId, cancellationToken).Vhc();
        sessionResponseEx.ProtocolVersion = localData.ProtocolVersion;
        return localData;
    }

    internal async Task<SessionResponseEx> CreateSession(HelloRequest helloRequest, IPEndPointPair ipEndPointPair,
        int protocolVersion, IPAddress clientIp, CancellationToken cancellationToken)
    {
        // validate the token
        VhLogger.Instance.LogDebug("Validating the request by the access server. TokenId: {TokenId}",
            VhLogger.FormatId(helloRequest.TokenId));

        var extraData = JsonSerializer.Serialize(new SessionExtraData {
            Mtu = helloRequest.Mtu
        });

        var sessionResponseEx = await _accessManager.Session_Create(new SessionRequestEx {
            HostEndPoint = ipEndPointPair.LocalEndPoint,
            RemoteEndPoint = ipEndPointPair.RemoteEndPoint,
            ClientIp = clientIp,
            ExtraData = extraData,
            ClientInfo = helloRequest.ClientInfo,
            EncryptedClientId = helloRequest.EncryptedClientId,
            TokenId = helloRequest.TokenId,
            ServerLocation = helloRequest.ServerLocation,
            PlanId = helloRequest.PlanId,
            AllowRedirect = helloRequest.AllowRedirect,
            IsIpV6Supported = helloRequest.IsIpV6Supported,
            AccessCode = helloRequest.AccessCode,
            ProtocolVersion = protocolVersion,
            UserReview = helloRequest.UserReview,
            AllowAnonymousTracker = helloRequest.AllowAnonymousTracker
        }, cancellationToken).Vhc();

        // Access Error should not pass to the client in create session
        if (sessionResponseEx.ErrorCode is SessionErrorCode.AccessError)
            throw new ServerUnauthorizedAccessException(sessionResponseEx.ErrorMessage ?? "Access Error.",
                ipEndPointPair, helloRequest);

        if (sessionResponseEx.ErrorCode != SessionErrorCode.Ok)
            throw new ServerSessionException(ipEndPointPair.RemoteEndPoint, sessionResponseEx, helloRequest);

        // create the session and add it to list
        var session = await CreateSessionInternal(sessionResponseEx, ipEndPointPair,
            helloRequest.RequestId, isRecovery: false, cancellationToken).Vhc();

        // Anonymous Report to GA
        _ = TryTrackNewSession(helloRequest.ClientInfo, CancellationToken.None);

        VhLogger.Instance.LogInformation(GeneralEventId.Session,
            "New session has been created. SessionId: {SessionId}", VhLogger.FormatSessionId(session.SessionId));
        Report();

        return sessionResponseEx;
    }

    /// <summary>
    /// Logs the sessions' counts: the active, idle and closed ones and all of them, with their TCP channels and UDP
    /// connections.
    /// </summary>
    public void Report()
    {
        // each session counted once, from one look: a closed one, by its disposal or its answer's error, stays a while
        // before it goes, neither active nor idle
        var minSessionActivityTime = FastDateTime.UtcNow - SessionOptions.TimeoutValue;
        var sessions = Sessions.Values.ToArray();
        var activeCount = 0;
        var idleCount = 0;
        var closedCount = 0;
        foreach (var session in sessions) {
            if (session.IsDisposed || session.Response.ErrorCode != SessionErrorCode.Ok)
                closedCount++;
            else if (session.LastActivityTime < minSessionActivityTime)
                idleCount++;
            else
                activeCount++;
        }

        VhLogger.Instance.LogInformation(
            "Sessions Status. " +
            "ActiveSessions: {ActiveSessions}, IdleSessions: {idleCount}, ClosedSessions: {ClosedSessions}, TotalSessions: {TotalSessions}, " +
            "TotalTcpChannels: {TotalTcpChannels}, TotalUdpChannels: {TotalUdpChannels}",
            activeCount, idleCount, closedCount, sessions.Length,
            sessions.Sum(x => x.TcpChannelCount), sessions.Sum(x => x.UdpConnectionCount));
    }

    private Task<bool> TryTrackNewSession(ClientInfo clientInfo, CancellationToken cancellationToken)
    {
        if (Tracker == null)
            return Task.FromResult(false);

        // track new session
        var serverVersion = ServerVersion.ToString(3);
        return Tracker.TryTrack([
            new TrackEvent {
                EventName = TrackEventNames.PageView,
                Parameters = new Dictionary<string, object?> {
                    { "client_version", clientInfo.ClientVersion },
                    { "server_version", serverVersion },
                    { TrackParameterNames.PageTitle, $"server_version/{serverVersion}" },
                    { TrackParameterNames.PageLocation, $"server_version/{serverVersion}" }
                }
            }
        ], cancellationToken);
    }

    // the sessions the server had before its restart, once: a later call does nothing, but after a run a cancel
    // ended, which it goes on with. A failure, as the access manager's, is logged and not thrown, so the server's
    // configuration goes on: a server with no old sessions works, and a client's next request recovers its own
    internal async Task RecoverSessions(CancellationToken cancellationToken)
    {
        if (_sessionsRecovered)
            return;

        try {
            VhLogger.Instance.LogInformation("Recovering the old sessions...");
            var responseExs = await _accessManager.Session_GetAll(cancellationToken).Vhc();
            foreach (var responseEx in responseExs) {
                // recovered by a run that a cancel ended; one an idle removal has stopped since is recovered again
                if (!NeedsRecovery(GetSessionById(responseEx.SessionId)))
                    continue;

                // one the access manager has ended, as its answer, which carries the session's identity, says
                if (responseEx.ErrorCode != SessionErrorCode.Ok) {
                    VhLogger.Instance.LogDebug("Skipping a session the access manager ended. SessionId: {SessionId}",
                        VhLogger.FormatSessionId(responseEx.SessionId));
                    continue;
                }

                // a closed session's record is gone for good, though the access manager may still list it for a while
                if (await _sessionLocalService.Find(responseEx.SessionId, cancellationToken).Vhc() == null) {
                    VhLogger.Instance.LogDebug("Skipping a closed session. SessionId: {SessionId}",
                        VhLogger.FormatSessionId(responseEx.SessionId));
                    continue;
                }

                try {
                    // the check above again, under the registration lock: a request may have recovered it meanwhile.
                    // Its record takes the terms it was made with, as a request's recovery writes them: one from before
                    // they were kept has none, and the next restart, under another configuration, would choose again
                    var localData = await GetLocalData(responseEx, cancellationToken).Vhc();
                    if (TryAddSession(responseEx, localData.VirtualIps, localData, out var session))
                        await _sessionLocalService.Update(session, cancellationToken).Vhc();
                    else
                        VhLogger.Instance.LogDebug("Skipping a session recovered meanwhile. SessionId: {SessionId}",
                            VhLogger.FormatSessionId(responseEx.SessionId));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    throw;
                }
                catch (Exception ex) {
                    VhLogger.Instance.LogError(ex, "Could not add a session. SessionId: {SessionId}",
                        VhLogger.FormatSessionId(responseEx.SessionId));
                }
            }

            VhLogger.Instance.LogInformation("The old sessions have been recovered. SessionCount: {SessionCount}",
                Sessions.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not recover old sessions.");
        }

        _sessionsRecovered = true;
    }

    private async Task<Session> RecoverSession(RequestBase sessionRequest, IPEndPointPair ipEndPointPair, CancellationToken cancellationToken)
    {
        using var recoverLock =
            await AsyncLock.LockAsync($"Recover_session_{sessionRequest.SessionId}", cancellationToken).Vhc();
        var session = GetSessionById(sessionRequest.SessionId);
        if (!NeedsRecovery(session))
            return session; // a request before this one has recovered it

        // Get session from the access server
        VhLogger.Instance.LogDebug(GeneralEventId.Request,
            "Trying to recover a session from the access server. SessionId: {SessionId}",
            VhLogger.FormatSessionId(sessionRequest.SessionId));

        try {
            // check if the session exists in the local storage
            if (await _sessionLocalService.Find(sessionRequest.SessionId, cancellationToken).Vhc() == null)
                throw new ServerSessionException(ipEndPointPair.RemoteEndPoint, new SessionResponse {
                    ErrorCode = SessionErrorCode.AccessError,
                    ErrorMessage = "Invalid SessionId."
                }, sessionRequest);

            // get the session from the access server
            var sessionResponse = await _accessManager.Session_Get(sessionRequest.SessionId,
                    ipEndPointPair.LocalEndPoint, ipEndPointPair.RemoteEndPoint.Address, cancellationToken)
                .Vhc();

            // The access manager ended it, whoever asks, and its answer may carry no key: the record goes, and the
            // next request fails early with no look-up. An extension's refused ad ends nothing
            if (sessionResponse.ErrorCode is not (SessionErrorCode.Ok or SessionErrorCode.RewardedAdRejected))
                await _sessionLocalService.Remove(sessionRequest.SessionId, cancellationToken).Vhc();

            // Check session key for recovery
            if (!sessionRequest.SessionKey.Span.SequenceEqual(sessionResponse.SessionKey))
                throw new ServerSessionException(ipEndPointPair.RemoteEndPoint, new SessionResponse {
                    ErrorCode = SessionErrorCode.AccessError,
                    ErrorMessage = "Invalid SessionKey."
                }, sessionRequest);

            // session is authorized, so we can pass the error to client
            if (sessionResponse.ErrorCode != SessionErrorCode.Ok)
                throw new ServerSessionException(ipEndPointPair.RemoteEndPoint, sessionResponse, sessionRequest);

            // create the session
            session = await CreateSessionInternal(sessionResponse, ipEndPointPair, "recovery", isRecovery: true,
                cancellationToken).Vhc();
            VhLogger.Instance.LogInformation(GeneralEventId.Session,
                "Session has been recovered. SessionId: {SessionId}",
                VhLogger.FormatSessionId(sessionRequest.SessionId));

            return session;
        }
        // a cancellation, such as a stop's, keeps the record, so the session can recover after a restart
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        // so does any other failure: a wrong key shows nothing of the session, which anyone who knows its ID could
        // otherwise end, and an access manager that could not answer may answer the next request
        catch (Exception ex) {
            VhLogger.Instance.LogInformation(GeneralEventId.Session, ex,
                "Could not recover a session. SessionId: {SessionId}",
                VhLogger.FormatSessionId(sessionRequest.SessionId));

            throw;
        }
    }

    internal async Task<Session> GetSession(RequestBase requestBase, IPEndPointPair ipEndPointPair,
        CancellationToken cancellationToken)
    {
        //get session
        var session = GetSessionById(requestBase.SessionId);
        if (session != null && !requestBase.SessionKey.Span.SequenceEqual(session.SessionKey))
            throw new ServerUnauthorizedAccessException("Invalid session key.", ipEndPointPair, session);

        // try to restore session if not found, or if an idle removal has just stopped it: it is still open
        if (NeedsRecovery(session))
            session = await RecoverSession(requestBase, ipEndPointPair, cancellationToken).Vhc();

        if (session.Response.ErrorCode != SessionErrorCode.Ok)
            throw new ServerSessionException(ipEndPointPair.RemoteEndPoint, session, session.Response,
                requestBase.RequestId);

        // unexpected close (disposed without error code)
        if (session.IsDisposed)
            throw new ServerSessionException(ipEndPointPair.RemoteEndPoint, session,
                new SessionResponse {
                    ErrorCode = SessionErrorCode.SessionClosed,
                    ErrorMessage = session.Response.ErrorMessage,
                    AccessUsage = session.Response.AccessUsage,
                    SuppressedBy = session.Response.SuppressedBy,
                    RedirectServerTokens = session.Response.RedirectServerTokens,
#pragma warning disable CS0618 // Type or member is obsolete
                    RedirectHostEndPoint = session.Response.RedirectHostEndPoint,
                    RedirectHostEndPoints = session.Response.RedirectHostEndPoints,
#pragma warning restore CS0618 // Type or member is obsolete
                },
                requestBase.RequestId);

        return session;
    }

    private async ValueTask SendHeartbeat(CancellationToken cancellationToken)
    {
        if (Tracker == null)
            return;

        await Tracker.Track(new TrackEvent {
            EventName = "heartbeat",
            Parameters = new Dictionary<string, object?> {
                { "session_count", Sessions.Count(x => !x.Value.IsDisposed) }
            }
        }, cancellationToken).Vhc();
    }

    private Session[] GetIdleSessions()
    {
        var minSessionActivityTime = FastDateTime.UtcNow - SessionOptions.TimeoutValue;
        return Sessions
            .Values
            .Where(x =>
                x is { IsDisposed: false, Response.ErrorCode: SessionErrorCode.Ok } && // a closed one goes through disposal
                x.LastActivityTime < minSessionActivityTime)
            .ToArray(); // make sure make a copy to avoid modification in the loop
    }

    private Session[] GetClosedSessions()
    {
        return Sessions
            .Values
            .Where(x =>
                x is { IsDisposed: false } &&
                x.Response.ErrorCode != SessionErrorCode.Ok)
            .ToArray();
    }

    private Session[] GetDeadSessions()
    {
        var utcNow = DateTime.UtcNow;
        return Sessions
            .Values
            .Where(x => x.IsDisposed && utcNow - x.DisposedTime > _deadSessionTimeout)
            .ToArray(); // make sure make a copy to avoid modification in the loop
    }

    // remove sessions from memory that are idle but not disposed yet
    private async Task RemoveIdleSessions(CancellationToken cancellationToken)
    {
        var idleSessions = GetIdleSessions();
        if (idleSessions.Length == 0)
            return;

        VhLogger.Instance.LogDebug(GeneralEventId.Session, "Removing {IdleSessions} idle sessions...",
            idleSessions.Length);
        await RemoveSessions(idleSessions, cancellationToken).Vhc();
    }

    // these are the sessions the access manager closed in a reply: their close is not reported back, only their
    // last bytes, as each entry costs the access manager a lookup and a usage row
    private void DisposeClosedSessions()
    {
        var closedSessions = GetClosedSessions();
        if (closedSessions.Length == 0)
            return;

        VhLogger.Instance.LogDebug(GeneralEventId.Session, "Disposing {ClosedSessions} closed sessions...",
            closedSessions.Length);
        foreach (var closedSession in closedSessions)
            DisposeSession(closedSession);
    }

    private void DisposeExpiredSessions()
    {
        var utcNow = DateTime.UtcNow;
        var expiredSessions = Sessions.Values
            .Where(x => !x.IsDisposed && x.Response.AccessUsage?.ExpirationTime < utcNow)
            .ToArray();

        if (expiredSessions.Length == 0)
            return;

        VhLogger.Instance.LogDebug(GeneralEventId.Session, "Disposing {ExpiredSessions} expired sessions...",
            expiredSessions.Length);
        foreach (var session in expiredSessions) {
            if (session.TryExpire(utcNow))
                DisposeSession(session, SessionErrorCode.SessionExpired);
        }
    }

    // the one way a session is stopped. Its virtual IPs go back first, so its recovery can take them as soon as it is
    // seen disposed; its last bytes go to the reporter, along with the close if the server made one. A forwarding copy
    // still under way may deliver a last chunk it can no longer count: that chunk goes unbilled
    internal void DisposeSession(Session session, SessionErrorCode closeCode = SessionErrorCode.Ok)
    {
        _virtualIpManager.Release(session.VirtualIps, session);
        session.Dispose();
        _usageReporter.Add(session.SessionId, session.TakeUnreportedTraffic(), closeCode);
    }

    // a closed session stays listed for the dead-session timeout after it is disposed, so its client gets its real
    // error rather than a failed recovery; then it goes
    private async Task RemoveDisposedSessions(CancellationToken cancellationToken)
    {
        var deadSessions = GetDeadSessions();
        if (deadSessions.Length == 0)
            return;

        VhLogger.Instance.LogDebug(GeneralEventId.Session, "Removing {DeadSessions} disposed sessions...",
            deadSessions.Length);
        await RemoveSessions(deadSessions, cancellationToken).Vhc();
    }

    internal async Task RemoveSessions(Session[] sessions, CancellationToken cancellationToken)
    {
        foreach (var session in sessions)
            await RemoveSession(session, cancellationToken).Vhc();
    }

    internal async Task RemoveSession(Session session, CancellationToken cancellationToken)
    {
        DisposeSession(session); // its virtual IPs go back with it

        // only the cleanup that removes this very session goes on: one whose session a recovery has replaced would
        // rewrite or delete the record of the session that holds the id now
        if (!Sessions.TryRemove(KeyValuePair.Create(session.SessionId, session)))
            return;

        // an open session stays recoverable for when its client comes back; a closed one is gone for good
        if (session.Response.ErrorCode == SessionErrorCode.Ok)
            await _sessionLocalService.Update(session, cancellationToken).Vhc(); // let update the last state
        else
            await _sessionLocalService.Remove(session.SessionId, cancellationToken).Vhc();
    }

    internal Session? GetSessionById(ulong sessionId)
    {
        Sessions.TryGetValue(sessionId, out var session);
        return session;
    }

    // the status upload carries the due sessions' usage, along with the closes failed requests left in the reporter
    internal Task<ServerCommand> SendStatus(ServerStatus status, CancellationToken cancellationToken)
    {
        CollectSessionUsages(force: false);
        return _usageReporter.SendStatus(status, cancellationToken);
    }

    private void CollectSessionUsages(bool force)
    {
        // a session's bytes are due a sync interval after its last report, active or not: the access manager times
        // out a live session it hears nothing of. A full cache is due at once, and all bytes are when forced
        var minReportTime = FastDateTime.UtcNow - SessionOptions.SyncIntervalValue;
        foreach (var session in Sessions.Values) {
            var total = session.UnreportedTraffic.Total;
            if ((total > 0 && (force || session.LastReportTime < minReportTime)) ||
                total >= SessionOptions.SyncCacheSizeValue)
                _usageReporter.Add(session.SessionId, session.TakeUnreportedTraffic());
        }
    }

    Task ISessionResponseHandler.ApplySessionResponses(Dictionary<ulong, SessionResponse> sessionResponses,
        long requestTimestamp, CancellationToken cancellationToken)
    {
        // update sessions from the result of access manager; a closed session keeps its code, a stale reply is skipped
        foreach (var responsePair in sessionResponses) {
            if (!Sessions.TryGetValue(responsePair.Key, out var session) ||
                !session.ApplyResponse(responsePair.Value, requestTimestamp))
                continue;

            // log for debugging
            if (responsePair.Value.ErrorCode != SessionErrorCode.Ok)
                VhLogger.Instance.LogDebug(GeneralEventId.Session,
                    "Set Access Manager error response to a session. SessionId: {SessionId}, ErrorCode: {ErrorCode}",
                    responsePair.Key, responsePair.Value.ErrorCode);
        }

        return Cleanup(cancellationToken);
    }

    private async Task Cleanup(CancellationToken cancellationToken)
    {
        DisposeExpiredSessions(); // first: an expired session that is idle too goes with its close
        await RemoveIdleSessions(cancellationToken).Vhc(); // remove idle sessions
        DisposeClosedSessions(); // dispose closed sessions
        await RemoveDisposedSessions(cancellationToken).Vhc(); // remove dead sessions
    }

    internal Task<int> Sync(CancellationToken cancellationToken)
    {
        return Sync(false, cancellationToken);
    }

    internal async Task<int> Sync(bool force, CancellationToken cancellationToken)
    {
        CollectSessionUsages(force);
        var sessionResponses = await _usageReporter.SendUsages(force, cancellationToken).Vhc();
        if (sessionResponses != null)
            return sessionResponses.Count;

        await Cleanup(cancellationToken).Vhc(); // nothing to send; the sessions are cleaned up all the same
        return 0;
    }

    internal async Task CloseSession(ulong sessionId, CancellationToken cancellationToken)
    {
        var session = GetSessionById(sessionId)
                      ?? throw new KeyNotFoundException($"Could not find Session. SessionId: {sessionId}");

        // a closed session is not recovered after a restart
        await _sessionLocalService.Remove(session.SessionId, cancellationToken).Vhc();
        if (!session.TryClose(SessionErrorCode.SessionClosed))
            return;

        // immediately close the session from the access server, to prevent get SuppressByYourself error
        DisposeSession(session, SessionErrorCode.SessionClosed);
        await Sync(cancellationToken).Vhc();
    }

    private void VpnAdapter_PacketReceived(object? sender, IpPacket ipPacket)
    {
        // ReSharper disable once ForCanBeConvertedToForeach
        var session = GetSessionByVirtualIp(ipPacket.DestinationAddressValue);
        if (session == null)
            throw new Exception("SessionManager could not find the session for the packet.");

        session.Adapter_PacketReceived(this, ipPacket);
    }

    // The watch looks at each new connection the adapter's NAT makes, so it runs only while the track log takes the
    // port. Under a lock, as a close stops it for good: a configure at the same time must not start it again
    private void UpdateNatMappingWatch()
    {
        if (_natMappingWatcher == null)
            return;

        lock (_natMappingWatchLock) {
            if (TrackingOptions.TrackLocalPortValue && !_disposing)
                _natMappingWatcher.Start();
            else
                _natMappingWatcher.Stop();
        }
    }

    private void NatMappingWatcher_MappingAdded(object? sender, NatMapping mapping)
    {
        if (!TrackingOptions.TrackLocalPortValue)
            return;

        // the session that holds the virtual IP now is the one that made the connection a moment ago, as a released IP
        // rests an hour before it goes to another session (VirtualIpManager)
        GetSessionByVirtualIp(mapping.SourceEndPoint.AddressValue)?.LogNatMapping(mapping);
    }

    /// <summary>Gets the session that holds a virtual IP.</summary>
    /// <param name="virtualIpAddress">The virtual IP, as a packet from the internet names its destination.</param>
    /// <returns>The session, or <see langword="null"/> when no session holds the IP.</returns>
    internal Session? GetSessionByVirtualIp(IpAddressValue virtualIpAddress)
    {
        return _virtualIpManager.FindSession(virtualIpAddress);
    }

    // Under the registration lock, so a session's making either lists it before a close's loop or finds the close begun
    // and lists none. False where a close has begun already
    private bool TryBeginClose()
    {
        lock (_registrationLock) {
            if (_disposing)
                return false;

            _disposing = true;
            return true;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The graceful close: the sessions stop but stay open with the access manager, so they recover after a restart; it
    /// tries a last sync of their usage, which is asked to stop after 7 seconds, logging a failure and going on; then
    /// the rest is released as <see cref="Dispose"/> does. A call waits for an earlier graceful close, and after a
    /// quick close it cleans up nothing more.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        // a second close waits for the first one's end. One after a quick close returns, unlike the server's and the
        // client's: that close leaves nothing running, and the steps below must not run after it
        using var lockResult = await _disposeLock.LockAsync(CancellationToken.None).Vhc();
        if (!TryBeginClose())
            return;

        // stop the sessions first, so the last sync carries all their bytes; they stay open, with code Ok, so
        // they recover after a restart
        foreach (var session in Sessions.Values)
            DisposeSession(session);

        // the last sync, within its limit, which the quick close cuts short
        try {
            using var cancellationTokenSource =
                CancellationTokenSource.CreateLinkedTokenSource(_closeCancellationTokenSource.Token);
            cancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(7));
            await Sync(force: true, cancellationTokenSource.Token).Vhc();
        }
        catch (OperationCanceledException) when (_disposed) {
            VhLogger.Instance.LogWarning("The quick close cut the last sync of the sessions short.");
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not sync sessions in disposing.");
            // Dispose should not throw any error
        }

        // the rest is local, as in the quick close
        Dispose();
    }

    /// <inheritdoc/>
    /// <remarks>The quick close: the sessions close at once, and a last sync under way is asked to stop.</remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        TryBeginClose(); // the graceful close may have begun it
        _heartbeatJob.Dispose();
        _sessionLocalService.Dispose();

        // Unsubscribe from VpnAdapter events to prevent memory leak
        if (_vpnAdapter != null)
            _vpnAdapter.PacketReceived -= VpnAdapter_PacketReceived;

        // stopped, not disposed: its owner disposes it
        if (_natMappingWatcher != null) {
            _natMappingWatcher.MappingAdded -= NatMappingWatcher_MappingAdded;
            lock (_natMappingWatchLock)
                _natMappingWatcher.Stop();
        }

        // dispose all sessions
        VhLogger.Instance.LogDebug("Disposing all sessions...");
        foreach (var session in Sessions.Values)
            session.Dispose();

        // last: a graceful close it cuts short may end inside this call, and its caller takes the above as done
        _closeCancellationTokenSource.TryCancel();
    }
}
