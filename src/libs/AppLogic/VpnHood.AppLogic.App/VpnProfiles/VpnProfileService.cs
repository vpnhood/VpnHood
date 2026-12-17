using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Net.Toolkit.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Storages;
using VpnHood.Net.Toolkit.Utils;

using VpnHood.AppLogic.App.DtoConverters;

namespace VpnHood.AppLogic.App.VpnProfiles;

/// <summary>
/// Provides the VPN profiles, kept in the storage's <c>profiles</c> folder
/// (<see cref="VpnHoodApp.VpnProfileService"/>).
/// </summary>
/// <remarks>Its members are safe to call from any thread.</remarks>
public class VpnProfileService
{
    private const string FilenameProfiles = "vpn_profiles.json";
    private List<VpnProfile> _vpnProfiles;
    private string _savedProfilesJson; // the profiles as last loaded or written, which a failed write puts back
    private readonly Lock _updateByUrlLock = new();

    /// <summary>
    /// Owns the whole store: the in-memory list AND the file behind it. Every mutation, every read
    /// and <see cref="Save" /> itself run under it, so a mutate-then-write is one atomic act.
    /// <para>
    /// Without it two threads land here at once — the account refresh runs in the background while
    /// the UI edits a profile — and one meets the other's open file handle. That surfaces as an
    /// IOException from a background task on a device where nothing looks wrong, or worse, as a lost
    /// write. The lock is re-entrant, so the mutators may call Save() while already holding it.
    /// </para>
    /// </summary>
    private readonly Lock _storeLock = new();
    private readonly Storage _storage;
    private readonly AppDescriptor _appDescriptor;
    private readonly IAuthenticationProvider? _authenticationProvider;
    private VpnProfileInfo? _cashInfo;
    private string? _cashInfoRegion;

    // after each write of the store, off the writer's thread and lock
    internal event EventHandler? Changed;

    // how many times the store was written, which the app's state watches so a UI reads the profiles again (ConfigTime)
    private long _saveCount;
    internal long SaveCount => Interlocked.Read(ref _saveCount);

    // authenticationProvider: who is signed in when a code is typed, the account the code then waits for; null where
    // the app has no accounts
    internal VpnProfileService(Storage storage, AppDescriptor appDescriptor,
        IAuthenticationProvider? authenticationProvider)
    {
        _storage = storage;
        _appDescriptor = appDescriptor;
        _authenticationProvider = authenticationProvider;
        _vpnProfiles = [.. LoadMigrated()];
        _savedProfilesJson = JsonSerializer.Serialize(_vpnProfiles);
    }

    internal VpnProfileInfo? FindInfo(Guid vpnProfileId)
    {
        lock (_storeLock) {
            // the cached info bakes in the client country (policy & locations), so it is only valid
            // while the region it was built for is still the current one
            if (_cashInfo?.VpnProfileId == vpnProfileId &&
                _cashInfoRegion == AppRegionInfo.CurrentRegion.Name)
                return _cashInfo;

            var vpnProfile = FindById(vpnProfileId);
            _cashInfoRegion = AppRegionInfo.CurrentRegion.Name;
            _cashInfo = vpnProfile?.ToInfo(_appDescriptor);
            return _cashInfo;
        }
    }

    internal VpnProfileInfo GetInfo(Guid vpnProfileId)
    {
        return FindInfo(vpnProfileId)
               ?? throw new NotExistsException($"Could not find VpnProfile. VpnProfileId={vpnProfileId}");
    }

    internal VpnProfile? FindById(Guid vpnProfileId)
    {
        lock (_storeLock)
            return _vpnProfiles.SingleOrDefault(x => x.VpnProfileId == vpnProfileId);
    }

    internal VpnProfile? FindByTokenId(string tokenId)
    {
        lock (_storeLock)
            return _vpnProfiles.SingleOrDefault(x => x.Token.TokenId == tokenId);
    }

    internal VpnProfile Get(Guid vpnProfileId)
    {
        return FindById(vpnProfileId)
               ?? throw new NotExistsException($"Could not find VpnProfile. VpnProfileId={vpnProfileId}");
    }

    internal Token GetToken(string tokenId)
    {
        var vpnProfile = FindByTokenId(tokenId) ??
                            throw new NotExistsException($"TokenId does not exist. TokenId: {tokenId}");
        return vpnProfile.Token;
    }

    /// <summary>Returns the VPN profiles.</summary>
    /// <returns>The profiles, in a new array.</returns>
    public VpnProfile[] List()
    {
        lock (_storeLock)
            return [.. _vpnProfiles];
    }

    internal void Delete(Guid vpnProfileId)
    {
        lock (_storeLock) {
            var item = GetDeletable(vpnProfileId);
            _vpnProfiles.Remove(item);
            Save();
        }
    }

    // What Delete refuses, asked before a delete's disconnect: a built-in profile's delete disconnected the
    // VPN, then threw.
    internal void ThrowIfNotDeletable(Guid vpnProfileId)
    {
        lock (_storeLock)
            GetDeletable(vpnProfileId);
    }

    private VpnProfile GetDeletable(Guid vpnProfileId)
    {
        var item = _vpnProfiles.SingleOrDefault(x => x.VpnProfileId == vpnProfileId)
                   ?? throw new NotExistsException($"VpnProfile does not exist. VpnProfileId: {vpnProfileId}");

        // BuiltInToken should not be removed
        if (item.IsBuiltIn)
            throw new InvalidOperationException("Can not delete built-In tokens.");

        return item;
    }

    internal void TryRemoveByTokenId(string tokenId)
    {
        lock (_storeLock) {
            var items = _vpnProfiles.Where(x => x.Token.TokenId == tokenId).ToArray();
            foreach (var item in items)
                _vpnProfiles.Remove(item);

            Save();
        }
    }

    private static IPEndPoint ParseEndPoint(string endpoint)
    {
        var ret = IPEndPoint.Parse(endpoint);

        // change port 0 to 443 as default
        if (ret.Port == 0)
            ret = new IPEndPoint(ret.Address, 443);

        return ret;
    }

    internal VpnProfile Update(Guid vpnProfileId, VpnProfileUpdateParams updateParams)
    {
        lock (_storeLock) {
            // a typed code is the person's signed in now, whose account it is uploaded to during this sign-in, read
            // before any field changes, so a provider whose read throws changes nothing
            var accessCodeUserId = updateParams.AccessCode?.Value != null ? _authenticationProvider?.UserId : null;
            var item = ApplyUpdate(vpnProfileId, updateParams, accessCodeUserId, isTyped: true);
            Save();
            return item;
        }
    }

    /// <summary>
    /// The account holds this code, ranked for this device, so the device owes no upload for it; a code
    /// typed here and not uploaded stays, as only an upload makes it the account's, unless the access
    /// server refused it (keyring plan §6).
    /// <para>
    /// Deliberately NOT a field on <see cref="VpnProfileUpdateParams" />: those params are
    /// reachable from the web API, and anything able to claim <i>already synced</i> could make a code
    /// typed while the portal was blocked never reach the account at all. Only the account service
    /// knows this, and only it can say it.
    /// </para>
    /// </summary>
    internal void SetAccountAccessCode(Guid vpnProfileId, string accessCode)
    {
        lock (_storeLock) {
            // A code typed on the device and not uploaded stays where an account's code comes: the device keeps what
            // was typed on it, and the person removes it to use the account's. One the person signed in typed is their
            // latest choice, which the account has not heard of yet, as one typed during a refresh, after its upload
            // step; the device's own, no account's at all. The account ranking the same code is no sign that its slot
            // got it (keyring plan §6). One the access server refused gives way, the one exception: its person, a
            // subscriber say, is served by the account, where the device would go on with a code that no longer works
            if (FindById(vpnProfileId) is { AccessCode: not null, IsAccessCodeSynced: false, AccessCodeRefusal: null })
                return;

            var item = ApplyUpdate(vpnProfileId,
                new VpnProfileUpdateParams { AccessCode = new Patch<string?>(accessCode) }, accessCodeUserId: null,
                isTyped: false);

            // the account's, whether or not the code changed
            item.IsAccessCodeSynced = true;
            item.AccessCodeUserId = null;
            Save();
        }
    }

    // The code to upload for that person: one they typed during this sign-in that their account has not taken yet.
    // Null for the device's own code, typed while nobody was signed in or released at a sign-in or sign-out since, for
    // one another person typed, and where the profile owes no upload
    internal string? FindAccessCodeToUpload(Guid vpnProfileId, string userId)
    {
        lock (_storeLock) {
            return FindById(vpnProfileId) is { AccessCode: { } accessCode, IsAccessCodeSynced: false } item &&
                   item.AccessCodeUserId == userId
                ? accessCode
                : null;
        }
    }

    // At each sign-in and sign-out the app makes, an account switch included: every code not uploaded yet becomes the
    // device's own, which stays on the device and goes to no account, the one whose person typed it included, so no
    // code follows its person into another sign-in, nor reaches the next person (keyring plan §6)
    internal void ReleaseAccessCodes()
    {
        lock (_storeLock) {
            var released = _vpnProfiles
                .Where(x => x is { AccessCode: not null, IsAccessCodeSynced: false, AccessCodeUserId: not null })
                .ToArray();

            if (released.Length == 0)
                return;

            foreach (var item in released)
                item.AccessCodeUserId = null;

            Save();
        }
    }

    // The account of that user took this code, which the device uploaded: the profile owes no upload for it while it
    // still holds it for that person. Another code typed since the upload began, or the same one released to the
    // device meanwhile, stays unsynced
    internal void MarkAccessCodeSynced(Guid vpnProfileId, string accessCode, string userId)
    {
        lock (_storeLock) {
            var item = FindById(vpnProfileId);
            if (item == null || item.AccessCode != accessCode || item.IsAccessCodeSynced ||
                item.AccessCodeUserId != userId)
                return;

            item.IsAccessCodeSynced = true;
            item.AccessCodeUserId = null;
            Save();
        }
    }

    // The account's code leaves with the account: cleared where the profile holds a synced one, checked in the same
    // step, so a code typed meanwhile, which the account never took, stays with the device (keyring plan §6)
    internal void ClearSyncedAccessCode(Guid vpnProfileId)
    {
        lock (_storeLock) {
            if (FindById(vpnProfileId) is not { AccessCode: not null, IsAccessCodeSynced: true })
                return;

            ApplyUpdate(vpnProfileId, new VpnProfileUpdateParams { AccessCode = new Patch<string?>(null) },
                accessCodeUserId: null, isTyped: false);

            Save();
        }
    }

    // accessCodeUserId: the person signed in who typed the code, whose account it is uploaded to during that sign-in,
    // or null for a code the device keeps as its own. isTyped: the person's own write, not the account's
    private VpnProfile ApplyUpdate(Guid vpnProfileId, VpnProfileUpdateParams updateParams, string? accessCodeUserId,
        bool isTyped)
    {
        var item = FindById(vpnProfileId)
                   ?? throw new NotExistsException(
                       $"VpnProfile does not exist. VpnProfileId: {vpnProfileId}");

        // what may be refused, read before any field changes: a refused update left the fields before it changed
        // in memory, and the next save wrote them. The access code in its NORMALIZED form: Validate strips the
        // dashes, so the same code typed again as "1614-2791-…" would otherwise read as a different credential and
        // clear a refusal that still applies to it.
        var customServerEndpoints = updateParams.CustomServerEndpoints?.Value?.Select(ParseEndPoint).ToArray();
        var accessCode = string.IsNullOrEmpty(updateParams.AccessCode?.Value)
            ? null
            : AccessCodeUtils.Validate(updateParams.AccessCode.Value);

        // update name
        if (updateParams.VpnProfileName != null) {
            var name = updateParams.VpnProfileName.Value?.Trim();
            if (name == item.Token.Name?.Trim()) name = null; // set default if the name is same as token name
            if (name?.Length == 0) name = null;
            item.VpnProfileName = name;
        }

        if (updateParams.IsFavorite != null)
            item.IsFavorite = updateParams.IsFavorite.Value;

        if (updateParams.CustomServerEndpoints != null)
            item.CustomServerEndpoints = customServerEndpoints;

        if (updateParams.IsCustomServerEndpointsEnabled != null)
            item.IsCustomServerEndpointsEnabled = updateParams.IsCustomServerEndpointsEnabled.Value;

        if (updateParams.CustomData != null)
            item.CustomData = updateParams.CustomData.Value;

        if (updateParams.IsPremiumLocationSelected != null)
            item.IsPremiumLocationSelected = updateParams.IsPremiumLocationSelected.Value;

        if (updateParams.SelectedLocation != null)
            item.SelectedLocation = updateParams.SelectedLocation;

        if (updateParams.AccessCode != null) {
            if (accessCode != item.AccessCode) {
                item.AccessCode = accessCode;

                // this component's invariant, not a caller ritual: a code that appears here is not the
                // account's until an upload makes it so, and clearing one owes nothing (§6)
                item.IsAccessCodeSynced = accessCode == null;

                // typed while nobody is signed in, it is the device's own from the start, which no sign-in takes
                item.AccessCodeUserId = accessCode == null ? null : accessCodeUserId;

                // a different (or no) code is a different credential — the old refusal is not its story
                item.AccessCodeRefusal = null;

                // reset premium location selection if access code is removed
                if (item.AccessCode is null) {
                    item.IsPremiumLocationSelected = false;
                    item.SelectedLocation = null;
                }
            }
            else if (accessCode != null && isTyped) {
                // The same code typed again is a new typing, as typing is the choice: its person's, uploaded to their
                // account during this sign-in, the account's own code too, which its upload clears a refusal of there;
                // signed out, the device's own. The refusal recorded here stays, as the credential is the same
                item.IsAccessCodeSynced = false;
                item.AccessCodeUserId = accessCodeUserId;
            }
        }

        return item;
    }

    /// <summary>
    /// The access server refused this profile's code (keyring plan §8): KEEP the code and record the
    /// refusal. The profile goes on claiming premium — a refusal must never turn the build into its
    /// own free edition on nobody's decision — and what the mark buys instead is the truth: the app
    /// can say <i>expired</i> rather than <i>rejected</i>, and stay quiet at the next sign-in about a
    /// code the server has never heard of. Idempotent; the first refusal's story stands until the
    /// code changes or a connection succeeds.
    /// </summary>
    internal void MarkAccessCodeRefused(Guid vpnProfileId, SessionErrorCode errorCode)
    {
        lock (_storeLock) {
            var item = FindById(vpnProfileId);
            if (item?.AccessCode == null || item.AccessCodeRefusal != null)
                return;

            item.AccessCodeRefusal = new AccessCodeRefusal { ErrorCode = errorCode.ToAppDto(), RefusedTime = FastDateTime.UtcNow };
            Save();
        }
    }

    /// <summary>
    /// A connection with this profile's code succeeded — revival proves itself (keyring plan §8):
    /// the refusal mark clears by itself, with nothing to re-enter.
    /// </summary>
    internal void ClearAccessCodeRefused(Guid vpnProfileId)
    {
        lock (_storeLock) {
            var item = FindById(vpnProfileId);
            if (item?.AccessCodeRefusal == null)
                return;

            item.AccessCodeRefusal = null;
            Save();
        }
    }

    /// <summary>
    /// Adds an access key as a VPN profile, or updates the profiles of its token with it, and saves the profiles.
    /// </summary>
    /// <param name="accessKey">The access key.</param>
    /// <returns>The profile of the key's token.</returns>
    /// <exception cref="FormatException">The key is not valid.</exception>
    /// <exception cref="System.Text.Json.JsonException">The key's JSON is not valid.</exception>
    /// <exception cref="InvalidDataException">The key's JSON is <c>null</c>.</exception>
    /// <exception cref="OverflowException">A duration in the key is out of range.</exception>
    /// <exception cref="UnauthorizedAccessException">
    /// The key is a built-in profile's (<see cref="VpnProfile.IsBuiltIn"/>), or the process may not write the profiles.
    /// </exception>
    /// <exception cref="IOException">The profiles could not be saved.</exception>
    /// <exception cref="NotSupportedException">
    /// The app takes no access keys (<see cref="AppDescriptor.IsAddAccessKeySupported"/>), before the key is read; or the
    /// key's version is not supported.
    /// </exception>
    public VpnProfile ImportAccessKey(string accessKey)
    {
        // a head that takes no keys has its servers from its own key alone, whatever a link, a file or a call brings
        if (!_appDescriptor.IsAddAccessKeySupported)
            throw new NotSupportedException("This app takes no access keys.");

        try {
            var token = Token.FromAccessKey(accessKey);
            return ImportAccessToken(token, overwriteNewer: true, allowOverwriteBuiltIn: false);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not import access key.");
            throw;
        }
    }

    // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local
    private VpnProfile ImportAccessToken(Token token, bool overwriteNewer,
        bool allowOverwriteBuiltIn,
        bool isBuiltIn = false)
    {
        lock (_storeLock) {
            // make sure no one overwrites built-in tokens
            if (!allowOverwriteBuiltIn && _vpnProfiles.Any(x => x.IsBuiltIn && x.Token.TokenId == token.TokenId))
                throw new UnauthorizedAccessException("Could not overwrite BuiltIn tokens.");

            // update tokens
            foreach (var item in _vpnProfiles.Where(vpnProfile =>
                         vpnProfile.Token.TokenId == token.TokenId)) {
                if (overwriteNewer || token.IssuedAt >= item.Token.IssuedAt)
                    item.Token = token;
            }

            // add if it is a new token
            if (_vpnProfiles.All(x => x.Token.TokenId != token.TokenId)) {
                var vpnProfile = new VpnProfile {
                    VpnProfileId = Guid.NewGuid(),
                    VpnProfileName = token.Name,
                    Token = token,
                    IsBuiltIn = isBuiltIn
                };

                _vpnProfiles.Add(vpnProfile);
            }

            // save profiles
            Save();

            var ret = _vpnProfiles.First(x => x.Token.TokenId == token.TokenId);
            return ret;
        }
    }

    internal VpnProfile[] ImportBuiltInAccessKeys(string[] accessKeys)
    {
        lock (_storeLock) {
            // insert & update new built-in access tokens, every key read first: one that is not valid fails the
            // start before any is added
            var accessTokens = accessKeys.Select(Token.FromAccessKey).ToArray();
            var vpnProfiles = accessTokens
                .Select(token =>
                    ImportAccessToken(token, overwriteNewer: false, allowOverwriteBuiltIn: true, isBuiltIn: true))
                .ToArray();

            // remove old built-in VPN profiles that does not exist in the new list
            if (_vpnProfiles.RemoveAll(x =>
                    x.IsBuiltIn && vpnProfiles.All(y => y.VpnProfileId != x.VpnProfileId)) > 0)
                Save();

            return vpnProfiles;
        }
    }

    internal bool TryUpdateTokenByAccessKey(string tokenId, string accessKey)
    {
        try {
            var token = GetToken(tokenId);
            var newToken = Token.FromAccessKey(accessKey);
            if (JsonUtils.JsonEquals(token, newToken))
                return false;

            if (token.TokenId != newToken.TokenId)
                throw new Exception("Could not update the token via access key because its token ID is not the same.");

            // allow to overwrite builtIn because update token is from internal source and can update itself
            ImportAccessToken(newToken, overwriteNewer: true, allowOverwriteBuiltIn: true);
            VhLogger.Instance.LogInformation("ServerToken has been updated.");
            return true;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not update token from the given access-key.");
            return false;
        }
    }

    internal async Task<bool> UpdateServerTokenByUrls(Token token, CancellationToken cancellationToken)
    {
        // run update for all urls asynchronously and return true if any of them is successful
        if (VhUtils.IsNullOrEmpty(token.ServerToken.Urls) || token.ServerToken.Secret == null)
            return false;

        var urls = token.ServerToken.Urls.Where(IsAllowedUpdateUrl).ToArray();
        if (urls.Length == 0)
            return false;

        // An http link is read from the device itself alone: through no proxy, which could answer for it, and with no
        // redirect, which could lead off the device in plain text. An https one follows its redirects, to https only
        using var httpClient = new HttpClient();
        using var loopbackHttpClient = new HttpClient(new HttpClientHandler {
            AllowAutoRedirect = false,
            UseProxy = false
        });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tasks = urls
            .Select(url => UpdateServerTokenByUrl(token, url,
                new Uri(url).Scheme == Uri.UriSchemeHttp ? loopbackHttpClient : httpClient, cts))
            .ToList();

        // wait for any of the tasks to complete successfully
        while (tasks.Count > 0) {
            var finishedTask = await Task.WhenAny(tasks).Vhc();
            if (await finishedTask.Vhc())
                return true;

            tasks.Remove(finishedTask);
        }

        return false;
    }

    // https only, or http to the device itself: the update is encrypted with the key's secret, which every copy of the
    // key holds, so a plain http answer from elsewhere could come from anyone on the way and send the app to their server
    private static bool IsAllowedUpdateUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            return true;

        VhLogger.Instance.LogWarning("An update URL of the access key is ignored, as it is not https. Url: {Url}",
            VhLogger.FormatHostName(url));

        return false;
    }

    private async Task<bool> UpdateServerTokenByUrl(Token token, string url,
        HttpClient httpClient, CancellationTokenSource cts)
    {
        try {
            if (VhUtils.IsNullOrEmpty(token.ServerToken.Urls) || token.ServerToken.Secret == null)
                return false;

            // update token
            VhLogger.Instance.LogInformation("Trying to get a new ServerToken from url. Url: {Url}",
                VhLogger.FormatHostName(url));

            var encryptedServerToken = await VhUtils
                .RunTask(httpClient.GetStringAsync(url, cts.Token), TimeSpan.FromSeconds(20), cts.Token)
                .Vhc();

            // update token
            lock (_updateByUrlLock) {
                cts.Token.ThrowIfCancellationRequested();
                var newServerToken = ServerToken.Decrypt(token.ServerToken.Secret, encryptedServerToken);

                // return if the token is not new, by the profile's token now: a key imported since the update began
                // may be newer, hold another secret or no longer list this link, and a profile deleted meanwhile
                // stays deleted
                if (!TryUpdateServerToken(token.TokenId, token.ServerToken.Secret, url, newServerToken)) {
                    VhLogger.Instance.LogInformation(
                        "The remote ServerToken has not been updated: it is not newer, or the key no longer has its " +
                        "secret or its link. Url: {Url}",
                        VhLogger.FormatHostName(url));
                    return false;
                }

                VhLogger.Instance.LogInformation("ServerToken has been updated from url.");
                cts.Cancel();
                return true;
            }
        }
        catch (Exception ex) {
            if (!cts.IsCancellationRequested)
                VhLogger.Instance.LogError(ex, "Could not update ServerToken from url.");
            return false;
        }
    }

    // The profile's server token, replaced where the new one is newer than the one it holds now, and came under the
    // secret the profile's token still holds, from a link it still lists: a key imported since may hold another secret,
    // or the same one with a link dropped, whose answer still in flight is no longer the key's
    private bool TryUpdateServerToken(string tokenId, byte[] secret, string url, ServerToken newServerToken)
    {
        lock (_storeLock) {
            var item = _vpnProfiles.SingleOrDefault(x => x.Token.TokenId == tokenId);
            if (item?.Token.ServerToken.Secret is not { } itemSecret || !itemSecret.AsSpan().SequenceEqual(secret) ||
                item.Token.ServerToken.Urls?.Contains(url) != true ||
                !item.Token.ServerToken.IsTokenUpdated(newServerToken))
                return false;

            var token = JsonUtils.JsonClone(item.Token);
            token.ServerToken = newServerToken;
            item.Token = token;
            Save();
            return true;
        }
    }

    // A change the mutators made in place is kept only where it is written: a write that fails, on a full disk or a
    // refused one, puts back the profiles as last written, which a restart would read, and the caller hears of it
    private void Save()
    {
        lock (_storeLock) {
            try {
                var profilesJson = JsonSerializer.Serialize(_vpnProfiles);
                _storage.Write(FilenameProfiles, profilesJson);
                _savedProfilesJson = profilesJson;
                Interlocked.Increment(ref _saveCount);
            }
            catch {
                _vpnProfiles = [.. JsonUtils.Deserialize<VpnProfile[]>(_savedProfilesJson)];
                throw;
            }
            finally {
                // clear cache
                _cashInfo = null;
            }
        }

        Task.Run(() => Changed?.Invoke(this, EventArgs.Empty));
    }

    // The first load, with the file's migration of an older version's keys on one read of it, written once, whole. The
    // profiles load from the result whether or not that write worked: one that failed left the old keys, whose read
    // failed into no profiles at all, and the next save wrote the built-in keys over the person's.
    private IEnumerable<VpnProfile> LoadMigrated()
    {
        try {
            var json = _storage.Read(FilenameProfiles);
            return json is null ? [] : JsonUtils.Deserialize<VpnProfile[]>(MigrateProfiles(json));
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not read the profiles.");
            return [];
        }
    }

    private string MigrateProfiles(string json)
    {
        string migratedJson;
        try {
            var root = JsonNode.Parse(json) ?? throw new InvalidDataException("The file holds no JSON.");
#pragma warning disable CS0618 // Type or member is obsolete
            if (!ClientProfileMigration.MigrateProfiles(root))
                return json;
#pragma warning restore CS0618 // Type or member is obsolete

            migratedJson = root.ToJsonString();
        }
        catch (Exception ex) {
            // the read that follows reports an unreadable file its own way
            VhLogger.Instance.LogError(ex, "Could not migrate the profiles.");
            return json;
        }

        try {
            _storage.Write(FilenameProfiles, migratedJson);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not write the migrated profiles; the next save writes them.");
        }

        return migratedJson;
    }
}