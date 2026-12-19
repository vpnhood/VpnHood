using System.Text.Json;
using VpnHood.AppLogic.Portal.Dto;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.Portal.Authentication;

// The session signed in on this device, and its file, which never disagree. Each sign-in, sign-out and refusal moves
// the revision, so a zero-tap restore that answers late signs in only where nothing changed while it was asked: a
// person can sign in and out meanwhile, which no look at the session alone tells
internal sealed class PortalSessionStore(Storage storage)
{
    private const string SessionFileName = "portalSession.json";

    // the method a restored session is recorded under: local bookkeeping only, never a wire discriminator or a UI
    // choice
    private const string RestoreCredentialMethodId = "restorecredential";

    private readonly Lock _lock = new();
    private PortalSession? _session = storage.TryReadJson<PortalSession>(SessionFileName, logger: VhLogger.Instance);
    private int _revision;
    private bool _isRestoreTurnLeft = true; // this run's zero-tap restore: one turn, and again by RenewRestoreTurn
    private bool _isRestoreOver; // a sign-out ended it for this run

    public PortalSession? Session {
        get {
            lock (_lock)
                return _session;
        }
    }

    // a sign-in's session, in place of whatever was signed in
    public PortalSession Install(PortalSignInResponse response, string providerId)
    {
        var session = BuildSession(response, providerId);
        lock (_lock) {
            _revision++;
            Write(session);
        }

        return session;
    }

    // The zero-tap restore's turn, where it is left and only while nobody is signed in. revision: what the restored
    // session must find unchanged
    public bool TryTakeRestoreTurn(out int revision)
    {
        lock (_lock) {
            revision = _revision;
            if (_session != null || !_isRestoreTurnLeft)
                return false;

            _isRestoreTurnLeft = false;
            return true;
        }
    }

    // a turn again, as the one before may have asked over a network that blocks the portal; none after a sign-out
    public void RenewRestoreTurn()
    {
        lock (_lock) {
            if (!_isRestoreOver)
                _isRestoreTurnLeft = true;
        }
    }

    // the restore's turn still its own: no sign-in, sign-out or refusal came since it took it
    public bool HoldsRestoreTurn(int revision)
    {
        lock (_lock)
            return _session == null && _revision == revision;
    }

    // a turn whose caller gave up, for the next ask, unless a sign-in or a sign-out came meanwhile
    public void ReturnRestoreTurn(int revision)
    {
        lock (_lock) {
            if (_revision == revision)
                _isRestoreTurnLeft = true;
        }
    }

    // the restore's answer, kept only where nothing changed since its turn: a sign-in, a sign-out or a refusal won
    public PortalSession? TryInstallRestored(PortalSession session, int revision)
    {
        lock (_lock) {
            if (_session != null || _revision != revision)
                return null;

            _revision++;
            Write(session);
            return session;
        }
    }

    // the restore key's ID, recorded against the session it was registered under alone
    public bool TrySetRestoreCredentialId(PortalSession session, string credentialId)
    {
        lock (_lock) {
            if (_session?.AccessToken != session.AccessToken)
                return false;

            Write(new PortalSession {
                AccessToken = session.AccessToken,
                UserId = session.UserId,
                ProviderId = session.ProviderId,
                RestoreCredentialId = credentialId
            });

            return true;
        }
    }

    // the session the portal refused, only while it is the one signed in
    public bool TryForget(string accessToken)
    {
        lock (_lock) {
            if (_session?.AccessToken != accessToken)
                return false;

            _revision++;
            Write(null);
            return true;
        }
    }

    // A sign-out's start, which returns the session it signs out: no zero-tap restore signs the person back in from
    // here on in this run, nor one under way
    public PortalSession? BeginSignOut()
    {
        lock (_lock) {
            _isRestoreTurnLeft = false;
            _isRestoreOver = true;
            _revision++;
            return _session;
        }
    }

    public void Forget()
    {
        lock (_lock) {
            _revision++;
            Write(null);
        }
    }

    // the restore's answer, as the session it would sign in
    public static PortalSession BuildRestoredSession(PortalSignInResponse response)
    {
        return BuildSession(response, RestoreCredentialMethodId);
    }

    // a sign-in answer that must be a session, never a challenge
    private static PortalSession BuildSession(PortalSignInResponse response, string providerId)
    {
        return new PortalSession {
            AccessToken = response.AccessToken
                ?? throw new InvalidOperationException("The portal sign-in answer carries no session token."),
            UserId = response.UserId
                ?? throw new InvalidOperationException("The portal sign-in answer carries no user id."),
            ProviderId = providerId
        };
    }

    // the field first: a write that fails has still changed every read, as the revision says
    private void Write(PortalSession? session)
    {
        _session = session;
        if (session == null)
            storage.Delete(SessionFileName);
        else
            storage.Write(SessionFileName, JsonSerializer.Serialize(session));
    }
}
