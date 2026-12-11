using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.App.Services.Accounts;
using VpnHood.AppLogic.App.Settings;
using VpnHood.AppLogic.App.VpnProfiles;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Connections;

// What a server's answer to a connect carries for the app, whether it let the session in or refused it: a renewed access
// key, and the client's country as the server sees it. A refusal may also reset the location, or mark the profile's
// access code refused, tell the account and repair the code from it. Whether to connect again is the connect's.
internal sealed class SessionResponseHandler(
    VpnProfileService vpnProfileService,
    AccountService? accountService,
    AppSettingsService settingsService)
{
    // the session is up
    public void HandleSession(string tokenId, SessionInfo sessionInfo)
    {
        // update the access token if AccessKey is set
        if (!string.IsNullOrWhiteSpace(sessionInfo.AccessKey))
            vpnProfileService.TryUpdateTokenByAccessKey(tokenId, sessionInfo.AccessKey);

        // update the client country reported by the server
        if (sessionInfo.ClientCountry != null)
            UpdateClientCountryByServer(sessionInfo.ClientCountry);
    }

    // Whether the account repaired the profile's refused access code: the profile holds another code, not refused
    public async Task<bool> HandleRefusal(SessionException sessionException, VpnProfileInfo profileInfo,
        CancellationToken cancellationToken)
    {
        // update the access token if AccessKey is set
        if (!string.IsNullOrWhiteSpace(sessionException.SessionResponse.AccessKey)) {
            vpnProfileService.TryUpdateTokenByAccessKey(profileInfo.TokenId,
                sessionException.SessionResponse.AccessKey);

            sessionException.SessionResponse.AccessKey = null;
        }

        // update the client country reported by the server
        if (sessionException.SessionResponse.ClientCountry != null)
            UpdateClientCountryByServer(sessionException.SessionResponse.ClientCountry);

        // process session error codes
        switch (sessionException.SessionResponse.ErrorCode) {
            // reset the selected location if no server available or premium location required
            case SessionErrorCode.NoServerAvailable or SessionErrorCode.PremiumLocation:
                VhLogger.Instance.LogWarning(
                    "No server available or premium location required. Resetting selected location.");

                vpnProfileService.Update(profileInfo.VpnProfileId,
                    new VpnProfileUpdateParams { SelectedLocation = new Patch<string?>(null) });

                break;

            // An authoritative refusal of the profile's access code (keyring plan §6): KEEP the
            // code — its issuer may extend it and a later retry revives it by itself — but mark it
            // refused, so the profile stops claiming premium and precedence lets a working account
            // code take over. Then try the repair: refresh the account, whose code application
            // yields past a refused typed code. Nothing is ever auto-removed.
            case SessionErrorCode.AccessCodeRejected or SessionErrorCode.AccessExpired
                when profileInfo.AccessCode != null:
                VhLogger.Instance.LogWarning(
                    "The access server refused the profile's access code. Keeping the code and marking it refused. ErrorCode: {ErrorCode}",
                    sessionException.SessionResponse.ErrorCode);

                vpnProfileService.MarkAccessCodeRefused(profileInfo.VpnProfileId,
                    sessionException.SessionResponse.ErrorCode);

                // The refusal is REPORTED whether or not the connect may try again: that report is what moves the
                // account on to the next code.
                return await TryRepairRefusedAccessCode(profileInfo, cancellationToken).Vhc();
        }

        return false;
    }

    // Resolve the account before surfacing a refusal. A different account credential repairs and
    // reconnects immediately; refresh failures and unchanged/refused codes preserve the original
    // authoritative access-server error for the UI.
    private async Task<bool> TryRepairRefusedAccessCode(VpnProfileInfo refusedProfile,
        CancellationToken cancellationToken)
    {
        if (accountService == null)
            return false;

        // Tell the account BEFORE asking it again (keyring plan §4). Without this the refresh below
        // ranks the same dead code straight back, and every device the person owns keeps meeting it:
        // the account is the only place that can rule a code out for all of them. The refused code
        // is read from the store rather than from refusedProfile, whose AccessCode is redacted.
        var refusedCode = vpnProfileService.FindById(refusedProfile.VpnProfileId)?.AccessCode;
        if (refusedCode != null)
            await accountService.TryReportAccessCodeRejected(refusedCode, cancellationToken).Vhc();

        try {
            await accountService.Refresh(cancellationToken).Vhc();
            var repaired = vpnProfileService.FindById(refusedProfile.VpnProfileId);
            // compared against the RAW refused code: VpnProfileInfo.AccessCode is redacted, so
            // comparing with it made every refresh look like a repair and reconnected with the same
            // dead credential
            return repaired is { AccessCode: not null, AccessCodeRefusal: null } &&
                   repaired.AccessCode != refusedCode;
        }
        catch (Exception ex) {
            // No response is not a removal or an entitlement verdict; the refused mark stands.
            VhLogger.Instance.LogWarning(ex, "Could not refresh the account after a refused access code.");
            return false;
        }
    }

    // The server reports the client country as it sees it; persist it for the next launch.
    // Only the country code is used; the client never resolves country from an IP address.
    private void UpdateClientCountryByServer(string countryCode)
    {
        if (settingsService.UserSettings.CountryCode == countryCode)
            return;

        VhLogger.Instance.LogInformation("Client country has been updated by the server. CountryCode: {CountryCode}",
            countryCode);

        settingsService.UserSettings.CountryCode = countryCode;
        settingsService.Save(); // ApplySettings applies it to AppRegionInfo; VpnProfileService rebuilds its cache on region change
    }
}
