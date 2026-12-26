using System.Text.Json;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.App.VpnProfiles;
using VpnHood.AppLogic.App.Settings;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Services.Accounts;

/// <summary>Provides the account on this device, its sign-in and its store.</summary>
internal class AccountService
{
    // A floor between attempts, NOT a poll: it only applies once the cached account has actually
    // expired and the server could not be reached. Without it an expired account would ask again on
    // every single read while the portal is down.
    private static readonly TimeSpan RefreshRetryInterval = TimeSpan.FromMinutes(5);

    // how long a person may take on the page where they delete their account (TryRefreshAfterPage)
    private static readonly TimeSpan DeletionPageInterval = TimeSpan.FromHours(1);

    // how long a sign-in or sign-out waits for another's change of session (BeginSessionChange)
    private static readonly TimeSpan SessionChangeWaitTimeout = TimeSpan.FromSeconds(30);

    // each step of an accepted deletion's part on the device, kept apart from the caller's wait
    private static readonly TimeSpan DeletionCleanupTimeout = TimeSpan.FromSeconds(30);

    private readonly AsyncLock _refreshLock = new();
    private readonly AsyncLock _uploadLock = new();

    // the upload under way's own end, which a sign-in's or sign-out's change of session sets off: under its lock, as
    // the upload disposes it at its end
    private readonly Lock _uploadUnderWayLock = new();
    private CancellationTokenSource? _uploadUnderWayCts;

    // account.json and the account held from it: a read the refresh overtakes must not put back the account it
    // replaced, and the file cannot be replaced or deleted while it is read
    private readonly AsyncLock _fileLock = new();
    private Account? _account;
    private DateTime _lastRefreshAttemptTime = DateTime.MinValue;
    private DateTime? _deletionPageTime;
    private readonly AppSettingsService _settingsService;
    private readonly IAccountProvider _accountProvider;
    private readonly VpnProfileService _vpnProfileService;
    private readonly string _storageFolderPath;
    private readonly string _accountFilePath;

    internal AccountService(
        AppSettingsService settingsService,
        IAccountProvider accountProvider,
        VpnProfileService vpnProfileService,
        string storageFolderPath)
    {
        _settingsService = settingsService;
        _accountProvider = accountProvider;
        _vpnProfileService = vpnProfileService;
        _storageFolderPath = storageFolderPath;
        _accountFilePath = Path.Combine(storageFolderPath, "account.json");
        AuthenticationService = new AuthenticationService(this, accountProvider.AuthenticationProvider);
        BillingService = accountProvider.Billing != null
            ? new BillingService(this, accountProvider.Billing)
            : null;
    }

    /// <summary>Does the backend already know a store subscription for this account? This is the
    /// silent-restore skip, not the premium question — a code-served account still wants the store
    /// asked, because its home store's subscription outranks the code (lifecycle §8).</summary>
    internal async Task<bool> HasSubscription(bool useCache, CancellationToken cancellationToken)
    {
        var account = await GetAccount(useCache, isFreshRequired: false, cancellationToken).Vhc();
        return account?.Subscription != null;
    }

    /// <summary>
    /// Is the account already served (lifecycle §8) — a delivered store subscription or the account's
    /// chosen access code, either channel? This is the purchase-prevention question, asked of the
    /// backend itself before the store's payment sheet opens: after the sheet there is no undo, and on
    /// at least one store no refund we can trigger. A backend that cannot be asked is no answer: the
    /// account held here may be a free one served since on another device, whose person would pay
    /// twice; nor could a payment be redeemed now.
    /// </summary>
    internal async Task<bool> IsServed(CancellationToken cancellationToken)
    {
        var account = await GetAccount(useCache: false, isFreshRequired: true, cancellationToken).Vhc();
        return account?.Subscription != null || account?.AccessCodeInfo != null;
    }

    internal AuthenticationService AuthenticationService { get; }

    internal BillingService? BillingService { get; }

    // When the account held here last changed. Every UI compares it between polls (AppState.AccountTime),
    // as a sign-in from a paired browser must reach the device's own UI. A time, not a count: a desktop
    // window outlives its service, and a count would start again at the same number.
    internal DateTime AccountTime { get; private set; } = DateTime.UtcNow;

    // Under the file lock. Each change is later than the last, so two in one tick of the clock still differ.
    private void MoveAccountTime()
    {
        var now = DateTime.UtcNow;
        AccountTime = now > AccountTime ? now : AccountTime.AddTicks(1);
    }

    // The account as held here, from its file where need be, never refreshed: what a page shows, which asks the portal
    // nothing, as on a network that cannot reach it
    internal async Task<Account?> GetHeldAccount(CancellationToken cancellationToken)
    {
        if (AuthenticationService.UserId == null)
            return null;

        if (_account == null)
            await ReadHeldAccount(cancellationToken).Vhc();

        return FindSignedInAccount();
    }

    // the account held here, read from its file where need be, whoever's it is
    private async Task<Account?> ReadHeldAccount(CancellationToken cancellationToken)
    {
        using var fileLock = await _fileLock.LockAsync(cancellationToken).Vhc();
        _account ??= await JsonUtils.TryDeserializeFileAsync<Account>(_accountFilePath, cancellationToken).Vhc();
        return _account;
    }

    // The account held, where it is the person's signed in now: one held from before a sign-in whose refresh is still
    // under way, or read for someone who has signed out since, is another's
    private Account? FindSignedInAccount()
    {
        var account = _account;
        return account != null && account.UserId == AuthenticationService.UserId ? account : null;
    }

    internal Task<Account?> GetAccount(CancellationToken cancellationToken)
    {
        return GetAccount(useCache: true, isFreshRequired: false, cancellationToken);
    }

    /// <summary>
    /// The VPN is connected, so a portal the network blocks is in reach: a signed-in device registers the restore
    /// credential it still lacks, which signs this person in on their next device, and a new device whose restore got
    /// no answer before the connection tries once more, and reads the account it signed in to, with its premium.
    /// Best-effort.
    /// </summary>
    internal async Task TryUseRestoreCredential(CancellationToken cancellationToken)
    {
        try {
            var isSignedIn = AuthenticationService.UserId != null;
            var session = await AuthenticationService.GetSessionAfterNetworkChange(cancellationToken).Vhc();
            if (session != null && !isSignedIn)
                await GetAccount(cancellationToken).Vhc();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not use the restore credential once connected.");
        }
    }

    // isFreshRequired: a refresh that fails throws, where the account held here would otherwise stand
    private async Task<Account?> GetAccount(bool useCache, bool isFreshRequired, CancellationToken cancellationToken)
    {
        if (AuthenticationService.UserId == null &&
            !await AuthenticationService.TryRestoreSession(cancellationToken).Vhc()) {
            await ClearAccount(cancellationToken).Vhc();
            return null;
        }

        // Get from local cache: the account held for the person signed in now, another's being no cache of theirs
        if (useCache && await GetHeldAccount(cancellationToken).Vhc() is { } heldAccount) {
            // Trust the cache while nothing it carries has expired, and ask NOTHING in the meantime.
            // A working credential needs no permission to go on working, and the portal is precisely
            // the thing this app's users often cannot reach — so a device that is fine says nothing
            // and costs nothing. Free accounts carry no expiry at all and therefore never call out,
            // which is the point: they are the many.
            // What the account gained meanwhile — a website purchase, a code from support — arrives
            // when something asks: an explicit refresh, a code typed here, a refusal, or a purchase.
            if (IsCacheCurrent(heldAccount))
                return heldAccount;

            // Expired, but the portal may simply be unreachable. One attempt per interval, then the
            // stale account stands: hammering a blocked portal helps nobody.
            if (IsRetryThrottled())
                return heldAccount;
        }

        // Update cache from server and update local cache. If the server is
        // unreachable, a stale account is still better than none for display.
        try {
            await Refresh(cancellationToken).Vhc();
        }
        // the caller's own cancel, not an HTTP timeout's, which is an outage
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) when (_account != null && !isFreshRequired) {
            // A rejected session is not an outage. The authentication provider has already dropped
            // it, so the account held here belongs to someone the server no longer knows — serving
            // the cache is what used to keep a deleted person on screen for good.
            if (AuthenticationService.UserId == null) {
                VhLogger.Instance.LogInformation(ex,
                    "The account session is no longer valid. Forgetting the account on this device.");
                await ClearAccount(cancellationToken).Vhc();
                return null;
            }

            // the account held is another's: nothing of this person's stands in for the refresh
            if (FindSignedInAccount() == null)
                throw;

            VhLogger.Instance.LogWarning(ex, "Could not refresh the account. Using the cached one.");
        }

        return FindSignedInAccount();
    }

    // The cached account is current while nothing it holds has expired: the subscription's period
    // end AND the access code's own clock both count — a code-served account goes stale the moment
    // its code runs out, exactly like a subscription-served one.
    private static bool IsCacheCurrent(Account account)
    {
        DateTime?[] expirations = [account.Subscription?.ExpirationTime, account.AccessCodeInfo?.ExpirationTime];
        return expirations.All(x => x == null || x.Value.ToUniversalTime() > FastDateTime.UtcNow);
    }

    private bool IsRetryThrottled()
    {
        return FastDateTime.UtcNow - _lastRefreshAttemptTime < RefreshRetryInterval;
    }

    /// <summary>The page where the person deletes their account by themselves — see <see cref="IAccountProvider.GetDeletionUrl" />.</summary>
    internal async Task<Uri?> GetDeletionUrl(CancellationToken cancellationToken)
    {
        var url = await _accountProvider.GetDeletionUrl(cancellationToken).Vhc();
        _deletionPageTime = url != null ? FastDateTime.UtcNow : null;
        return url;
    }

    /// <summary>
    /// The app is in front again, and its person may come from a page in the browser, of which nothing tells this device. One
    /// may have answered a sign-in that no call waits for, which the read below completes, and asks the portal nothing
    /// otherwise. Where they were shown the page to delete their account they may have done so: the portal is asked each time
    /// for an hour, or until the account is gone. Best-effort.
    /// </summary>
    internal async Task TryRefreshAfterPage(CancellationToken cancellationToken)
    {
        var isDeletionPageShown = _deletionPageTime is { } deletionPageTime &&
                                  FastDateTime.UtcNow - deletionPageTime <= DeletionPageInterval;

        if (AuthenticationService.UserId != null && !isDeletionPageShown)
            return;

        try {
            if (await GetAccount(useCache: false, isFreshRequired: false, cancellationToken).Vhc() == null)
                _deletionPageTime = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not read the account after a page in the browser.");
        }
    }

    /// <summary>
    /// Account deletion: the backend erases the person everywhere, then this device forgets the account —
    /// account-granted premium included. The refresh below is what strips the account-applied access
    /// code — whichever channel delivered it — because an account-applied
    /// code leaves with its account (lifecycle §8). Only a code the person typed themselves survives;
    /// for the rest, the order email or the client area is the way back.
    /// <para>
    /// The paid entitlement itself is not destroyed: the store still owns that subscription, the
    /// backend deliberately does not cancel it, and signing in again brings it back by itself.
    /// </para>
    /// <para>
    /// A change of session from before the backend's delete through the sign-out (BeginSessionChange): no
    /// upload crosses it. Once the backend has accepted the deletion, the device's part runs to its end
    /// whatever the caller's cancel, on limits of its own; a refused deletion keeps the codes not uploaded
    /// yet with their person, as nothing changed.
    /// </para>
    /// </summary>
    internal async Task DeleteAccount(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        await DeleteAndSignOut(uiContext, cancellationToken).Vhc();

        // the refresh takes the account's code with the account, on a limit of its own
        using var refreshCancellationTokenSource = new CancellationTokenSource(DeletionCleanupTimeout);
        await Refresh(refreshCancellationTokenSource.Token).Vhc();
    }

    // The backend's delete and the sign-out, under one change of session; the codes released only once the delete is
    // accepted. Signing this device out is part of deleting, not a step the caller may forget: a device still holding a
    // session for an erased account would silently re-create one on the next token renewal. It runs AFTER the backend
    // agreed — a refused deletion must leave the session intact so the person can come back and retry. The revoke it
    // sends is a harmless 204 by then; what matters locally is the session file and the IdP's cached credential
    private async Task DeleteAndSignOut(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        using var sessionChange = await AdmitSessionChange(cancellationToken).Vhc();
        await _accountProvider.DeleteAccount(cancellationToken).Vhc();
        _vpnProfileService.ReleaseAccessCodes();

        using var signOutCancellationTokenSource = new CancellationTokenSource(DeletionCleanupTimeout);
        await _accountProvider.AuthenticationProvider.SignOut(uiContext, signOutCancellationTokenSource.Token).Vhc();
    }

    /// <summary>
    /// Hand the account the code its person typed on this device during this sign-in while the portal
    /// could not be reached. That is ordinary rather than exotic here — VpnHood is used where the
    /// portal itself is blocked, and connecting is usually what unblocks it, which is why this is
    /// called after a successful connection as well as at every refresh (keyring plan §6).
    /// <para>
    /// Best-effort on the connection path: the person just connected successfully and must not be
    /// shown an error about a background upload. The code stays unsynced and is offered again next
    /// time, during the same sign-in.
    /// </para>
    /// </summary>
    internal async Task TryUploadPendingAccessCode(CancellationToken cancellationToken)
    {
        try {
            await UploadPendingAccessCode(cancellationToken).Vhc();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not upload the pending access code to the account.");
        }
    }

    private async Task UploadPendingAccessCode(CancellationToken cancellationToken)
    {
        // One upload at a time, the connect's and a refresh's alike, each taking the code pending at its turn: the
        // portal keeps the code that arrives last, so an older code's upload that landed after a newer one's left the
        // account with the older code, while the device took the newer one for the account's. A sign-in or sign-out
        // takes this lock too, so no upload spans a change of person (BeginSessionChange)
        using var uploadLock = await _uploadLock.LockAsync(cancellationToken).Vhc();

        // The upload's own end, set as it takes the lock, which a sign-in or sign-out sets off as its change of
        // session waits for it: the code is the device's by then
        using var uploadCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_uploadUnderWayLock)
            _uploadUnderWayCts = uploadCts;

        try {
            await UploadCodeOfPersonSignedIn(uploadCts.Token).Vhc();
        }
        catch (OperationCanceledException ex) when (uploadCts.IsCancellationRequested &&
                                                   !cancellationToken.IsCancellationRequested) {
            VhLogger.Instance.LogDebug(ex, "A sign-in or sign-out stopped the access code's upload.");
        }
        finally {
            lock (_uploadUnderWayLock)
                _uploadUnderWayCts = null;
        }
    }

    // Under the upload lock
    private async Task UploadCodeOfPersonSignedIn(CancellationToken cancellationToken)
    {
        // nobody to upload to, at its turn: a signed-out device's code is its own
        if (_accountProvider.AuthenticationProvider.UserId is not { } userId)
            return;

        // Only a code the person signed in now typed: the device's own goes to no account, nor does one another person
        // typed, where the session changed without the app's sign-in or sign-out, as at a portal's refusal
        var currentProfile = GetCurrentProfile();
        if (currentProfile is null ||
            _vpnProfileService.FindAccessCodeToUpload(currentProfile.VpnProfileId, userId) is not { } accessCode)
            return;

        await _accountProvider.SetAccessCode(accessCode, cancellationToken).Vhc();

        // The account has taken it, so the device owes nothing for it any more. The code uploaded, read before the
        // upload: the profile is the live one, and a code typed meanwhile owes an upload of its own
        _vpnProfileService.MarkAccessCodeSynced(currentProfile.VpnProfileId, accessCode, userId);
    }

    /// <summary>
    /// A sign-in's or sign-out's change of session, which the caller makes while it holds what this returns: the upload
    /// under way is stopped and waited for, then every code not uploaded yet becomes the device's, all under the upload
    /// lock, so no upload spans a change of person, and none sends a code to someone who did not type it during their
    /// sign-in (keyring plan §6). The caller lets it go before it refreshes the account, whose own upload takes the
    /// lock.
    /// <para>
    /// A change admitted releases the codes whatever follows, a sign-in that fails or waits for its second step
    /// included; one whose token is canceled before then changes nothing. A sign-out passes no token: whose caller
    /// gave up still makes its change on the device. Another change, an interactive sign-in's say, is waited for 30
    /// seconds, the provider's own bound on a sign-out beside a sign-in.
    /// </para>
    /// </summary>
    /// <exception cref="TimeoutException">
    /// Another sign-in or sign-out held the change for 30 seconds; nothing changed.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled before the codes were released; nothing changed.
    /// </exception>
    internal async Task<IDisposable> BeginSessionChange(CancellationToken cancellationToken)
    {
        var sessionChange = await AdmitSessionChange(cancellationToken).Vhc();
        try {
            cancellationToken.ThrowIfCancellationRequested();
            _vpnProfileService.ReleaseAccessCodes();
            return sessionChange;
        }
        catch {
            sessionChange.Dispose();
            throw;
        }
    }

    // The change's turn, as BeginSessionChange takes it, the codes not released yet: the upload under way stopped and
    // waited for, under the upload lock the caller holds. A canceled token stops nothing
    private async Task<IDisposable> AdmitSessionChange(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_uploadUnderWayLock)
            _uploadUnderWayCts?.TryCancel();

        var uploadLock = await _uploadLock.LockAsync(SessionChangeWaitTimeout, cancellationToken).Vhc();
        if (!uploadLock.Succeeded) {
            uploadLock.Dispose();
            throw new TimeoutException("Another sign-in or sign-out is under way.");
        }

        return uploadLock;
    }

    /// <summary>
    /// The access server refused a code on this device: tell the account, so the ranking stops
    /// handing the same dead credential to every device the person owns (keyring plan §4).
    /// <para>
    /// Reported only when the refused code IS the one the account is serving. A code typed on this
    /// device and never uploaded is nobody's business but this device's, and the backend checks the
    /// same thing again atomically — a report overtaken by a different code is dropped there rather
    /// than guessed about here.
    /// </para>
    /// Best-effort by design: the refusal has already been recorded on the profile and shown to the
    /// person, and failing to tell the account must never become a second error on top of it.
    /// </summary>
    internal async Task TryReportAccessCodeRejected(string refusedAccessCode, CancellationToken cancellationToken)
    {
        if (_account?.AccessCodeInfo?.AccessCode != refusedAccessCode)
            return;

        try {
            await _accountProvider.ReportAccessCodeRejected(refusedAccessCode, cancellationToken).Vhc();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not tell the account that its access code was refused.");
        }
    }

    internal async Task Refresh(CancellationToken cancellationToken)
    {
        // Serialized: this writes account.json and rewrites the current profile, and it is now
        // reached from the background at startup as well as from the UI. Two at once collide on the
        // file itself — the second writer finds it still open — and can leave the profile carrying
        // the loser's access code.
        using var refreshLock = await _refreshLock.LockAsync(cancellationToken).Vhc();

        // Another person's account held here, as one from before a sign-in, goes first, with the code it gave the
        // profile: a read for the person signed in now that fails, or that answers with no code, kept their premium on
        // this one, and the UI showing them
        await ClearHeldAccountOfAnother(AuthenticationService.UserId, cancellationToken).Vhc();

        // A code typed here while the portal was unreachable is offered BEFORE the account is read,
        // so the answer applied below already accounts for it. Without this the refresh would
        // silently throw away a decision the person made (keyring plan §6).
        await UploadPendingAccessCode(cancellationToken).Vhc();

        _lastRefreshAttemptTime = FastDateTime.UtcNow;
        var account = await _accountProvider.GetAccount(cancellationToken).Vhc();

        // The account of the person signed in now, alone, is held and gives the profile its code: one read for someone
        // who signed out meanwhile, or before a sign-in, would carry another's premium onto this one
        if (account != null && account.UserId != AuthenticationService.UserId)
            throw new InvalidOperationException("The signed-in account changed while the account was read.");

        // and again for the account accepted, as a sign-in during the read gave the next person's
        await ClearHeldAccountOfAnother(account?.UserId, cancellationToken).Vhc();
        await SaveAccount(account, cancellationToken).Vhc();

        // the current profile is what carries premium on this device
        var currentProfile = GetCurrentProfile();
        if (currentProfile is null)
            throw new InvalidOperationException("Could not refresh account when there is no current VPN profile.");

        ApplyAccountAccessCode(currentProfile);
    }

    // the account held here goes, with the code it gave the profile, where it is another's than that user's
    private async Task ClearHeldAccountOfAnother(string? userId, CancellationToken cancellationToken)
    {
        if (await ReadHeldAccount(cancellationToken).Vhc() is { } heldAccount && heldAccount.UserId != userId)
            await ClearAccount(cancellationToken).Vhc();
    }

    private async Task SaveAccount(Account? account, CancellationToken cancellationToken)
    {
        using var fileLock = await _fileLock.LockAsync(cancellationToken).Vhc();
        _account = account;
        // with the account held, before the file: a write that fails has still changed every read
        MoveAccountTime();
        Directory.CreateDirectory(_storageFolderPath);
        await FileUtils.WriteAllTextAtomicAsync(_accountFilePath, JsonSerializer.Serialize(account), cancellationToken)
            .Vhc();
    }

    /// <summary>
    /// Apply THE one code the backend ranked for this account (keyring plan §2). There is no
    /// precedence to weigh here and nothing to choose: the backend ranks everything the account
    /// holds — what is being paid for right now first, then the best of the rest — and recomputes
    /// the winner on every read. A signed-in device holds only account state, so whatever arrives
    /// simply replaces what is on the profile.
    /// </summary>
    private void ApplyAccountAccessCode(VpnProfile currentProfile)
    {
        // No account at all — deleted here or on another device, or a session the portal no longer
        // honours. Premium must not outlive the account that granted it, and must not be carried into
        // whatever account signs in next. Read once: a sign-out clears it under another lock.
        var account = _account;
        if (account is null) {
            RemoveAccountAccessCode();
            return;
        }

        // The account is still here and simply ranked nothing: a subscription ran out, its last code
        // did, or the panel stopped offering it. The code STAYS on the profile (keyring plan §8).
        // Clearing it would drop VpnProfile.IsPremium and turn the build into its own free edition
        // on nobody's decision — premium locations gone, promotion banner back, nobody told. It costs
        // nothing to leave: the access server gates every premium-by-code feature again at connect
        // time, so a spent code opens the local toggles and then fails the connection, which is where
        // the person is told and offered Restore Premium or a new code. That is the road a refusal
        // already takes, and there is deliberately only one.
        var accessCode = account.AccessCodeInfo?.AccessCode;
        if (string.IsNullOrEmpty(accessCode))
            return;

        // It came from the account, so this device owes nothing for it. Handing the same credential
        // back churns nothing and keeps its refusal — the store compares before it writes. A code
        // typed on the device and not uploaded stays, unless the access server refused it: the person
        // removes it to use this one.
        _vpnProfileService.SetAccountAccessCode(currentProfile.VpnProfileId, accessCode);
    }

    /// <summary>Forget the account on this device, premium included.</summary>
    private async Task ClearAccount(CancellationToken cancellationToken)
    {
        using var fileLock = await _fileLock.LockAsync(cancellationToken).Vhc();
        // moved only when an account was held: every read on a signed-out device comes here, and a UI
        // reads the account again whenever the time moves. A UI only ever got an account held here.
        var hadAccount = _account != null;
        if (File.Exists(_accountFilePath))
            File.Delete(_accountFilePath);

        _account = null;
        if (hadAccount)
            MoveAccountTime();
        RemoveAccountAccessCode();
    }

    /// <summary>
    /// Take the code away WITH THE ACCOUNT: signed out, deleted here, deleted on another device, or a
    /// session the portal no longer honours. A signed-in device holds only account state (keyring
    /// plan §6), so there is nothing to keep back — the code came from the account and leaves with
    /// it. Leaving it behind would keep serving premium off an account that no longer exists, and
    /// would carry paid access into whatever account signs in next.
    /// <para>
    /// The account merely running out of codes is NOT this: nobody chose it, the account is still
    /// here, and the code stays so the app does not quietly demote itself. See
    /// <see cref="ApplyAccountAccessCode" />.
    /// </para>
    /// <para>
    /// Nothing is destroyed: the store still owns that subscription, so Restore Purchase brings it
    /// back onto a new account, and an uploaded code stays in the account it was uploaded to. Only a
    /// code typed on the device and never uploaded is the device's own, which stays.
    /// </para>
    /// </summary>
    private void RemoveAccountAccessCode()
    {
        var currentProfile = GetCurrentProfile();
        if (currentProfile == null)
            return;

        // A code the account never took never became the account's, so it is not the account's to
        // take away — it stays with the device (keyring plan §6). This is the one exception to
        // "a signed-in device holds only account state", and the only provenance the design keeps.
        // Checked in the same step as the clear, so a code typed meanwhile stays too.
        _vpnProfileService.ClearSyncedAccessCode(currentProfile.VpnProfileId);
    }

    /// <summary>
    /// The profile that carries premium on this device: the selected one, or — when nothing is
    /// selected yet — the only profile there is. The account world is built for a single-profile app,
    /// and an account build ships a built-in key that <c>VpnHoodApp</c> selects at construction, so
    /// the fallback normally never runs.
    /// <para>
    /// If that assumption ever breaks it throws instead of guessing. Picking one of several at random
    /// would put a paid code on an arbitrary profile and nobody would find out — a silent wrong
    /// answer that costs far more than a loud failure.
    /// </para>
    /// </summary>
    private VpnProfile? GetCurrentProfile()
    {
        var selected = _vpnProfileService.FindById(_settingsService.UserSettings.VpnProfileId ?? Guid.Empty);
        if (selected != null)
            return selected;

        var profiles = _vpnProfileService.List();
        return profiles.Length switch {
            0 => null,
            1 => profiles[0],
            _ => throw new InvalidOperationException(
                "Could not tell which profile carries premium: none is selected and this app holds more " +
                "than one. The account services assume a single-profile app.")
        };
    }

    /// <summary>The store product ids this app may sell — see <see cref="IAccountProvider.GetProductIds" />.</summary>
    internal Task<IReadOnlyList<string>> GetProductIds(CancellationToken cancellationToken)
    {
        return _accountProvider.GetProductIds(cancellationToken);
    }
}
