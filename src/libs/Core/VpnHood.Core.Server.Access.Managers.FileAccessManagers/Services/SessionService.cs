using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Core.Server.Access.Managers.FileAccessManagers.Dtos;
using VpnHood.Core.Server.Access.Messaging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Jobs;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Server.Access.Managers.FileAccessManagers.Services;

/// <summary>
/// Provides a file access manager's sessions, each in a file of its own, which outlive a restart of the server.
/// </summary>
public class SessionService : IDisposable
{
    internal bool IsUnitTest { get; }
    private const string SessionFileExtension = "session";

    // a save records a change already made, so no caller's cancel cuts it; this ends only one that would hang
    private static readonly TimeSpan SaveTimeout = TimeSpan.FromSeconds(10);
    private readonly TimeSpan _sessionPermanentlyTimeout = TimeSpan.FromHours(48);
    private readonly TimeSpan _sessionTemporaryTimeout = TimeSpan.FromHours(20);
    private readonly TimeSpan _adRequiredTimeout = TimeSpan.FromMinutes(4);
    private readonly TimeSpan _trialTimeout = TimeSpan.FromMinutes(10);
    private long _lastSessionId;
    private readonly string _sessionsFolderPath;
    private readonly ConcurrentDictionary<ulong, bool> _updatedSessionIds = new();
    // held across a session file's write, so an async lock, as are the admissions' below
    private readonly AsyncLock _fileLock = new();

    // A key's admissions, one at a time: a session's suppressions, its count of the key's clients and its own addition
    // are one step, or two opens at once each count the key without the other and both pass its client limit. A fixed
    // set of locks, a key's by its hash, as one per key would grow with every key the manager has seen
    private readonly AsyncLock[] _admissionLocks = Enumerable.Range(0, 64).Select(_ => new AsyncLock()).ToArray();

    private readonly Job _cleanupSessionsJob;
    internal ConcurrentDictionary<ulong, Session> Sessions { get; }


    // the previous sessions are read here, as a constructor can't wait on their files
    internal static async Task<SessionService> Create(string sessionsFolderPath, bool isUnitTest,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(sessionsFolderPath);
        var sessions = await LoadAllSessions(sessionsFolderPath, cancellationToken).Vhc();
        return new SessionService(sessionsFolderPath, sessions, isUnitTest);
    }

    private SessionService(string sessionsFolderPath, ConcurrentDictionary<ulong, Session> sessions, bool isUnitTest)
    {
        IsUnitTest = isUnitTest;
        _sessionsFolderPath = sessionsFolderPath;
        Sessions = sessions;
        if (Sessions.Any())
            _lastSessionId = Sessions.Max(x => (long)x.Key);

        _cleanupSessionsJob = new Job(Cleanup, name: nameof(SessionService));
    }

    private static async Task<ConcurrentDictionary<ulong, Session>> LoadAllSessions(string sessionsFolderPath,
        CancellationToken cancellationToken)
    {
        // read all session from files
        var sessions = new ConcurrentDictionary<ulong, Session>();
        foreach (var filePath in Directory.GetFiles(sessionsFolderPath, $"*.{SessionFileExtension}")) {
            // a file that can't be loaded goes; a cancel goes out rather than taking a file for a bad one
            var session = await JsonUtils.TryDeserializeFileAsync<Session>(filePath, cancellationToken).Vhc();
            if (session == null) {
                VhUtils.TryDeleteFile(filePath);
                continue;
            }

            sessions.TryAdd(session.SessionId, session);
        }

        return sessions;
    }

    private string GetSessionFilePath(ulong sessionId)
    {
        return Path.Combine(_sessionsFolderPath, $"{sessionId}.{SessionFileExtension}");
    }

    // the file follows the session (its creation, its end, its use), so a restart loads it as it was: loaded as live,
    // an ended session suppressed its client's live one at the server's recovery. One write at a time, as two calls
    // may change a session at once; a session the cleanup has removed is not written back. The write replaces the file
    // whole, so a crash leaves the one before it. It records a change made in memory, which nothing writes again, so
    // a caller's cancel never cuts it: a deadline of its own (SaveTimeout)
    private async Task Save(Session session)
    {
        using var timeoutCts = new CancellationTokenSource(SaveTimeout);
        using var lockResult = await _fileLock.LockAsync(timeoutCts.Token).Vhc();
        await WriteSessionFile(session, timeoutCts.Token).Vhc();
    }

    // under the file lock
    private async Task WriteSessionFile(Session session, CancellationToken cancellationToken)
    {
        if (Sessions.ContainsKey(session.SessionId))
            await FileUtils.WriteAllTextAtomicAsync(GetSessionFilePath(session.SessionId),
                JsonSerializer.Serialize(session), cancellationToken).Vhc();
    }

    private async ValueTask Cleanup(CancellationToken cancellationToken)
    {
        foreach (var session in Sessions.Values.Where(IsTimedOut))
            await RemoveIfTimedOut(session, cancellationToken).Vhc();
    }

    // checked again under the file lock: a use may have just moved its time
    private async Task RemoveIfTimedOut(Session session, CancellationToken cancellationToken)
    {
        using var lockResult = await _fileLock.LockAsync(cancellationToken).Vhc();
        if (!IsTimedOut(session))
            return;

        Sessions.TryRemove(session.SessionId, out _);
        VhUtils.TryDeleteFile(GetSessionFilePath(session.SessionId));
    }

    // a live session times out 48 hours after its last use, an ended one 20 hours after
    private bool IsTimedOut(Session session)
    {
        var timeout = session.IsAlive ? _sessionPermanentlyTimeout : _sessionTemporaryTimeout;
        return session.LastUsedTime < DateTime.UtcNow - timeout;
    }

    // saved so a restart keeps it; under the file lock, so the cleanup either sees the use or has removed the session
    internal async Task UpdateLastUsedTime(ulong sessionId, CancellationToken cancellationToken)
    {
        using var lockResult = await _fileLock.LockAsync(cancellationToken).Vhc();
        if (!Sessions.TryGetValue(sessionId, out var session))
            return;

        // the change is made: its save, as Save's, by a deadline of its own
        session.UpdateLastUsedTime();
        using var timeoutCts = new CancellationTokenSource(SaveTimeout);
        await WriteSessionFile(session, timeoutCts.Token).Vhc();
    }

    internal string? FindTokenIdFromSessionId(ulong sessionId)
    {
        return Sessions.TryGetValue(sessionId, out var session) ? session.TokenId : null;
    }

    internal async Task<SessionResponseEx> CreateSession(SessionRequestEx sessionRequestEx,
        AccessTokenData accessTokenData, CancellationToken cancellationToken)
    {
        // the increment's own value: a read of the field after it may see another create's
        var sessionId = (ulong)Interlocked.Increment(ref _lastSessionId);

        // create a new session
        var session = new Session {
            SessionId = sessionId,
            TokenId = accessTokenData.AccessToken.TokenId,
            ClientInfo = sessionRequestEx.ClientInfo,
            CreatedTime = FastDateTime.UtcNow,
            SessionKey = VhUtils.GenerateKey(),
            ErrorCode = SessionErrorCode.Ok,
            HostEndPoint = sessionRequestEx.HostEndPoint,
            ClientIp = sessionRequestEx.ClientIp,
            ExtraData = sessionRequestEx.ExtraData,
            ProtocolVersion = sessionRequestEx.ProtocolVersion
        };

        // process plan id
        if (!IsUnitTest && sessionRequestEx.PlanId != ConnectPlanId.Normal) {
            return new SessionResponseEx {
                ErrorCode = SessionErrorCode.PlanRejected,
                ErrorMessage = "PlanId is not supported."
            };
        }

        // outside the unit-test mode only the normal plan comes this far, whose ad is the key's
        var adRequirement = ProcessPlanId(session, accessTokenData, sessionRequestEx.PlanId);
        session.IsRewardedAdPending = adRequirement == AdRequirement.Rewarded;

        // create the response, and add the session, as one admission of the key
        using var admissionLock = await GetAdmissionLock(session.TokenId).LockAsync(cancellationToken).Vhc();
        var responseEx = await BuildSessionResponse(session, accessTokenData, isValidAd: null).Vhc();

        // add session creation data: the access's terms, a failed one's too, but the ad only for a session made
        responseEx.AccessInfo = BuildAccessInfo(accessTokenData);
        if (responseEx.ErrorCode != SessionErrorCode.Ok)
            return responseEx;

        responseEx.AdRequirement = adRequirement;

        // add the new session to collection
        if (!Sessions.TryAdd(session.SessionId, session))
            throw new InvalidOperationException(
                $"A session of this ID exists already. SessionId: {session.SessionId}");

        // a session whose file could not be written is no admission: the client hears of the failure, and the key's
        // limit counts it no more
        try {
            await Save(session).Vhc();
        }
        catch {
            Sessions.TryRemove(session.SessionId, out _);
            throw;
        }

        responseEx.SessionId = session.SessionId;
        return responseEx;
    }

    private AdRequirement ProcessPlanId(Session session, AccessTokenData accessTokenData, ConnectPlanId planId)
    {
        switch (planId) {
            // PremiumByRewardedAd and NormalByRewardedAd are just used for test purpose in File Access Manager.
            // Both require a rewarded ad; the normal/premium distinction is enforced by the real access manager.
            case ConnectPlanId.PremiumByRewardedAd:
            case ConnectPlanId.NormalByRewardedAd:
                session.ExpirationTime = DateTime.UtcNow + _adRequiredTimeout;
                return AdRequirement.Rewarded;

            // ad is just used for test purpose in File Access Manager
            case ConnectPlanId.PremiumByTrial:
                session.ExpirationTime = DateTime.UtcNow + _trialTimeout;
                return AdRequirement.None;

            case ConnectPlanId.Normal:
            default:
                return accessTokenData.AccessToken.AdRequirement;
        }
    }

    internal async Task<SessionResponseEx> GetSessionResponse(ulong sessionId, AccessTokenData accessTokenData,
        IPEndPoint? hostEndPoint, bool? isValidAd, CancellationToken cancellationToken)
    {
        // check existence
        if (!Sessions.TryGetValue(sessionId, out var session))
            return new SessionResponseEx {
                ErrorCode = SessionErrorCode.AccessError,
                ErrorMessage = "Session does not exist."
            };

        if (hostEndPoint != null)
            session.HostEndPoint = hostEndPoint;

        // create response, with its suppressions and count of the key's clients, in the key's turn
        using var admissionLock = await GetAdmissionLock(session.TokenId).LockAsync(cancellationToken).Vhc();
        var ret = await BuildSessionResponse(session, accessTokenData, isValidAd).Vhc();

        // the key's limits too: a restarted server takes a session's from its recovery's look-ups
        ret.AccessInfo = BuildAccessInfo(accessTokenData);

        // an error's answer with the session's ID and key too, as the server checks a session it recovers by its key
        // before it passes the error on: without them the client read "Invalid SessionKey" for an expired access or
        // a used-up quota
        ret.SessionId = session.SessionId;
        ret.SessionKey = session.SessionKey;

        // an error ends the session, but an extension's refused ad, after which it goes on with the time it has
        if (session.EndTime == null &&
            ret.ErrorCode is not (SessionErrorCode.Ok or SessionErrorCode.RewardedAdRejected)) {
            session.ErrorCode = ret.ErrorCode;
            session.EndTime = DateTime.UtcNow;
            await Save(session).Vhc();
        }

        // a valid ad cleared the session's timeout, which a restart would otherwise bring back
        if (isValidAd == true)
            await Save(session).Vhc();

        return ret;
    }

    private static AccessInfo BuildAccessInfo(AccessTokenData accessTokenData)
    {
        return new AccessInfo {
            ExpirationTime = accessTokenData.AccessToken.ExpirationTime,
            LastUsedTime = accessTokenData.Usage.LastUsedTime,
            CreatedTime = accessTokenData.Usage.CreatedTime,
            IsPremium = true, // token is always premium in File Access Manager
            MaxDeviceCount = accessTokenData.AccessToken.MaxClientCount,
            MaxSpeedMbps = accessTokenData.AccessToken.MaxSpeedMbps,
            MaxTotalTraffic = accessTokenData.AccessToken.MaxTraffic,
            DevicesSummary = null // not supported
        };
    }

    internal ulong[] ResetUpdatedSessions()
    {
        lock (_updatedSessionIds) {
            var sessionIds = _updatedSessionIds.Select(x => x.Key).ToArray();
            _updatedSessionIds.Clear();
            return sessionIds;
        }
    }

    private AsyncLock GetAdmissionLock(string tokenId)
    {
        return _admissionLocks[(StringComparer.Ordinal.GetHashCode(tokenId) & int.MaxValue) % _admissionLocks.Length];
    }

    private async Task<SessionResponseEx> BuildSessionResponse(Session session, AccessTokenData accessTokenData,
        bool? isValidAd)
    {
        // check if the ad is valid. MUST before access usage
        if (isValidAd == true) {
            session.ExpirationTime = null;
            session.IsRewardedAdPending = false;
        }

        // Build access usage: the session's own end, and the key's traffic, which is all of it, as this manager has no
        // cycles. Not the key's end, which the session's start tells (AccessInfo): the session's end ends a session as
        // its own time's, where the key's end is an access key's, which the app says, and for which always-on does not
        // try again
        var accessToken = accessTokenData.AccessToken;
        var accessUsage = new AccessUsage {
            ActiveClientCount = 0,
            ExpirationTime = session.ExpirationTime,
            MaxTraffic = accessToken.MaxTraffic,
            CycleTraffic = new Traffic(accessTokenData.Usage.Sent, accessTokenData.Usage.Received),
            TotalTraffic = new Traffic(accessTokenData.Usage.Sent, accessTokenData.Usage.Received),
            IsPremium = true // token is always premium in File Access Manager
        };


        // a refused ad that the connect required ends the session, with AdError, as apps keep their session on
        // RewardedAdRejected; an extension's refusal only extends nothing
        if (isValidAd == false)
            return new SessionResponseEx {
                ErrorCode = session.IsRewardedAdPending
                    ? SessionErrorCode.AdError
                    : SessionErrorCode.RewardedAdRejected,
                ErrorMessage = "Could not validate the RewardedAd.",
                AccessUsage = accessUsage
            };

        // validate session status
        // ReSharper disable once InvertIf
        if (session.ErrorCode == SessionErrorCode.Ok) {
            // check token expiration
            if (accessToken.ExpirationTime != null && accessToken.ExpirationTime < DateTime.UtcNow)
                return new SessionResponseEx {
                    ErrorCode = SessionErrorCode.AccessExpired,
                    ErrorMessage = "Access Expired.",
                    AccessUsage = accessUsage
                };

            // session expiration
            if (session.ExpirationTime != null && session.ExpirationTime < DateTime.UtcNow)
                return new SessionResponseEx {
                    ErrorCode = SessionErrorCode.SessionExpired,
                    AccessUsage = accessUsage,
                    ErrorMessage = "Session Expired!"
                };

            // check traffic
            if (accessUsage.MaxTraffic != 0 &&
                accessUsage.CycleTraffic.Total > accessUsage.MaxTraffic)
                return new SessionResponseEx {
                    ErrorCode = SessionErrorCode.AccessTrafficOverflow,
                    ErrorMessage = "All traffic quota has been consumed.",
                    AccessUsage = accessUsage
                };

            var otherSessions = Sessions.Values
                .Where(x => x.EndTime == null && x.TokenId == session.TokenId)
                .OrderBy(x => x.CreatedTime).ToArray();

            // suppressedTo yourself
            var selfSessions = otherSessions.Where(x =>
                x.ClientInfo.ClientId == session.ClientInfo.ClientId && x.SessionId != session.SessionId).ToArray();
            if (selfSessions.Any()) {
                session.SuppressedTo = SessionSuppressType.YourSelf;
                foreach (var selfSession in selfSessions) {
                    selfSession.SuppressedBy = SessionSuppressType.YourSelf;
                    selfSession.ErrorCode = SessionErrorCode.SessionSuppressedBy;
                    selfSession.Kill();

                    // told before the save, which its deadline may cut: the server must hear of the session's end
                    lock (_updatedSessionIds) {
                        _updatedSessionIds.TryAdd(selfSession.SessionId, true);
                    }

                    await Save(selfSession).Vhc();
                }
            }

            if (accessTokenData.AccessToken.MaxClientCount != 0) {
                // suppressedTo others by MaxClientCount
                var otherSessions2 = otherSessions
                    .Where(x =>
                        x.ClientInfo.ClientId != session.ClientInfo.ClientId &&
                        x.SessionId != session.SessionId)
                    .OrderBy(x => x.CreatedTime).ToArray();

                for (var i = 0; i <= otherSessions2.Length - accessTokenData.AccessToken.MaxClientCount; i++) {
                    var otherSession = otherSessions2[i];
                    otherSession.SuppressedBy = SessionSuppressType.Other;
                    otherSession.ErrorCode = SessionErrorCode.SessionSuppressedBy;
                    otherSession.EndTime = FastDateTime.UtcNow;
                    session.SuppressedTo = SessionSuppressType.Other;

                    // told before the save, as above
                    lock (_updatedSessionIds) {
                        _updatedSessionIds.TryAdd(otherSession.SessionId, true);
                    }

                    await Save(otherSession).Vhc();
                }
            }

            // the clients with a live session of the key after the suppressions above, this session's among them, which
            // a new session is not in yet
            accessUsage.ActiveClientCount = Sessions.Values
                .Where(x => x.IsAlive && x.TokenId == session.TokenId)
                .Select(x => x.ClientInfo.ClientId)
                .Append(session.ClientInfo.ClientId)
                .Distinct()
                .Count();
        }

        // build result
        return new SessionResponseEx {
            SessionId = session.SessionId,
            CreatedTime = session.CreatedTime,
            SessionKey = session.SessionKey,
            SuppressedTo = session.SuppressedTo,
            SuppressedBy = session.SuppressedBy,
            ErrorCode = session.ErrorCode,
            ErrorMessage = session.ErrorMessage,
            AccessUsage = accessUsage,
            AdRequirement = accessToken.AdRequirement,
            ExtraData = session.ExtraData,
            ProtocolVersion = session.ProtocolVersion
        };
    }

    internal async Task CloseSession(ulong sessionId, SessionErrorCode errorCode, CancellationToken cancellationToken)
    {
        // a cancel before the change only: its save is never cut (Save)
        cancellationToken.ThrowIfCancellationRequested();
        if (!Sessions.TryGetValue(sessionId, out var session) || !session.IsAlive)
            return; // an ended session keeps its end

        if (session.ErrorCode == SessionErrorCode.Ok)
            session.ErrorCode = errorCode;

        session.Kill();
        await Save(session).Vhc();
    }

    /// <inheritdoc/>
    /// <remarks>It stops the cleanup of old sessions.</remarks>
    public void Dispose()
    {
        _cleanupSessionsJob.Dispose();
    }
}