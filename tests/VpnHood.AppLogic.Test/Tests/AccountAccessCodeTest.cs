using System.Net;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.Api.Premium;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Services.Accounts;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Test.Tests;

/// <summary>
/// The backend hands the app ONE access code or nothing (keyring plan §2). It ranks everything the
/// account holds and recomputes the winner on every read, so the app never sees a list, never picks
/// and never weighs precedence of its own. A signed-in device therefore holds only account state:
/// whatever the account sends replaces what was on the profile, and it leaves again with the account
/// on sign-out or deletion (§6). Uploading a code is the one write the app has, and null empties the
/// account's single slot.
/// </summary>
[TestClass]
public class AccountAccessCodeTest : TestAppBase
{
    private static Token CreateToken()
    {
        var randomId = Guid.NewGuid();
        return new Token {
            Name = "Default Test Server",
            IssuedAt = DateTime.UtcNow,
            SupportId = "1",
            TokenId = randomId.ToString(),
            Secret = randomId.ToByteArray(),
            ServerToken = new ServerToken {
                HostEndPoints = [IPEndPoint.Parse("127.0.0.1:443")],
                CertificateHash = randomId.ToByteArray(),
                HostName = randomId.ToString(),
                HostPort = 443,
                Secret = randomId.ToByteArray(),
                CreatedTime = DateTime.UtcNow,
                IsValidHostName = false
            }
        };
    }

    private VpnHoodApp CreateAppWithAccount(TestAccountProvider accountProvider)
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AccountProvider = accountProvider;
        appOptions.AccessKeys = [CreateToken().ToAccessKey()];
        return TestAppHelper.CreateClientApp(appOptions);
    }

    private static AccountService GetAccountService(VpnHoodApp app)
    {
        return app.AppServices.AccountService
               ?? throw new InvalidOperationException("AccountService is not available in the test app.");
    }

    /// <summary>A signed-in person with NO store subscription — served by the account's own code alone.</summary>
    private static Account CreateFreeAccount(string? accessCode = null)
    {
        return new Account {
            UserId = Guid.Empty.ToString(),
            Email = "buyer@example.com",
            Subscription = null,
            AccessCodeInfo = accessCode != null ? new AccessCodeInfo { AccessCode = accessCode } : null
        };
    }

    /// <summary>A second code whose last four digits differ, since the profile info masks the rest.</summary>
    private string BuildDistinctAccessCode(string other)
    {
        var code = TestAppHelper.BuildAccessCode();
        while (code[^4..] == other[^4..])
            code = TestAppHelper.BuildAccessCode();
        return code;
    }

    private static void TypeAccessCode(VpnHoodApp app, Guid vpnProfileId, string? accessCode)
    {
        app.VpnProfileService.Update(vpnProfileId,
            new VpnProfileUpdateParams { AccessCode = new Patch<string?>(accessCode) });
    }

    private Task SignIn(AccountService accountService)
    {
        return accountService.AuthenticationService.SignIn(AppUiContext.RequiredContext,
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);
    }

    [TestMethod]
    public async Task Sign_in_applies_the_code_the_backend_ranked()
    {
        var accountCode = TestAppHelper.BuildAccessCode();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(accountCode) };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);

        await SignIn(accountService);

        var profile = app.CurrentVpnProfileInfo;
        Assert.IsNotNull(profile);
        Assert.IsNotNull(profile.AccessCode,
            "the one code the backend ranked must be applied at sign-in — the app itself never picks");
        // the profile info masks codes; the unmasked tail is enough to prove WHICH code was applied
        StringAssert.EndsWith(profile.AccessCode, accountCode[^4..]);
        Assert.IsTrue(profile.IsPremium);
    }

    [TestMethod]
    public async Task Sign_in_with_no_code_applies_nothing()
    {
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount() };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);

        await SignIn(accountService);

        var profile = app.CurrentVpnProfileInfo;
        Assert.IsNotNull(profile);
        Assert.IsNull(profile.AccessCode,
            "the backend answered 'nothing' — signed in, not premium, and the app must not invent a code");
    }

    [TestMethod]
    public async Task A_code_left_on_the_device_at_sign_in_is_uploaded_not_discarded()
    {
        var typedCode = TestAppHelper.BuildAccessCode();
        var accountCode = BuildDistinctAccessCode(typedCode);
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(accountCode) };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);

        // A code typed on this device before it ever signed in. Reaching a signed-in state with a
        // code still on the device means the person chose "sign in and sync my code" at the prompt
        // (§6) — choosing "without it" would have removed it first — so the code is theirs to upload,
        // never something the refresh may quietly overwrite.
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        TypeAccessCode(app, profileId, typedCode);

        await SignIn(accountService);

        Assert.AreEqual(typedCode, accountProvider.UploadedAccessCode);
        var profile = app.VpnProfileService.Get(profileId);
        Assert.AreEqual(typedCode, profile.AccessCode);
        Assert.IsTrue(profile.IsAccessCodeSynced);
    }

    [TestMethod]
    public async Task A_subscription_code_outranks_the_uploaded_one()
    {
        var uploadedCode = TestAppHelper.BuildAccessCode();
        var subscriptionCode = BuildDistinctAccessCode(uploadedCode);

        // the backend ranks the channels itself: what is being paid for right now comes first, so the
        // code it hands the app IS the subscription's and the uploaded one simply waits behind it
        var accountProvider = new TestAccountProvider {
            Account = new Account {
                UserId = Guid.Empty.ToString(),
                Email = "buyer@example.com",
                AccessCodeInfo = new AccessCodeInfo { AccessCode = subscriptionCode },
                Subscription = new Subscription {
                    StoreId = "googleplay",
                    ExpirationTime = DateTime.UtcNow.AddDays(30)
                }
            }
        };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);

        await SignIn(accountService);

        var profile = app.CurrentVpnProfileInfo;
        Assert.IsNotNull(profile);
        Assert.IsNotNull(profile.AccessCode);
        StringAssert.EndsWith(profile.AccessCode, subscriptionCode[^4..],
            "they are paying for the subscription right now — its code is the one that must connect");
    }

    [TestMethod]
    public async Task Deletion_takes_the_applied_code_off_the_device()
    {
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(TestAppHelper.BuildAccessCode()) };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);
        Assert.IsNotNull(app.CurrentVpnProfileInfo?.AccessCode);

        await accountService.DeleteAccount(AppUiContext.RequiredContext, TestCt);

        var profile = app.CurrentVpnProfileInfo;
        Assert.IsNotNull(profile);
        Assert.IsNull(profile.AccessCode,
            "the code came from the account and leaves with it — the farewell mail is the way back, not the device");
        Assert.AreEqual(1, accountProvider.DeleteAccountCalls);
    }

    [TestMethod]
    public async Task Deletion_signs_this_device_out()
    {
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(TestAppHelper.BuildAccessCode()) };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        await accountService.DeleteAccount(AppUiContext.RequiredContext, TestCt);

        Assert.IsNull(accountProvider.TestAuthenticationProvider.UserId,
            "a device still holding a session for an erased account would silently re-create one");
    }

    [TestMethod]
    public async Task Deletion_refused_by_the_backend_keeps_the_session()
    {
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(TestAppHelper.BuildAccessCode()) };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        // the portal's "deletion_blocked": the person must keep the session to come back and retry
        accountProvider.DeleteAccountException = new InvalidOperationException("deletion_blocked");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            accountService.DeleteAccount(AppUiContext.RequiredContext, TestCt));

        Assert.IsNotNull(accountProvider.TestAuthenticationProvider.UserId,
            "sign-out runs only after the backend agreed");
        Assert.IsNotNull(app.CurrentVpnProfileInfo?.AccessCode, "and premium is untouched");
    }

    [TestMethod]
    public async Task Sign_out_takes_the_applied_code_off_the_device()
    {
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(TestAppHelper.BuildAccessCode()) };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);
        Assert.IsNotNull(app.CurrentVpnProfileInfo?.AccessCode);

        await accountService.AuthenticationService.SignOut(AppUiContext.RequiredContext, TestCt);

        var profile = app.CurrentVpnProfileInfo;
        Assert.IsNull(profile?.AccessCode,
            "signing out must take the account's code with it — leaving it would carry premium into whatever account signs in next");
    }

    // A sign-out whose caller gave up still takes the account's code off the device: its refresh ran on the caller's
    // token, which ended it before it read that nobody is signed in, and the device kept using the account's code
    [TestMethod]
    public async Task A_canceled_sign_out_still_takes_the_applied_code_off_the_device()
    {
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(TestAppHelper.BuildAccessCode()) };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);
        Assert.IsNotNull(app.CurrentVpnProfileInfo?.AccessCode);

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        await cancellationTokenSource.CancelAsync();
        try {
            await accountService.AuthenticationService.SignOut(AppUiContext.RequiredContext,
                cancellationTokenSource.Token);
        }
        catch (OperationCanceledException) {
            // the caller's cancel may come back, after the sign-out's local part
        }

        Assert.IsNull(app.CurrentVpnProfileInfo?.AccessCode);
    }

    [TestMethod]
    public async Task A_code_typed_into_the_profile_reaches_the_account_slot()
    {
        var oldCode = TestAppHelper.BuildAccessCode();
        var newCode = BuildDistinctAccessCode(oldCode);

        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(oldCode) };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        // The profile is the only door: typing a code makes it work HERE first, and the account hears
        // about it afterwards (keyring plan §6, §7). There is no set-code call on the account API.
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        TypeAccessCode(app, profileId, newCode);
        Assert.IsFalse(app.VpnProfileService.Get(profileId).IsAccessCodeSynced,
            "it works on this device before anyone has told the account");

        await accountService.Refresh(TestCt);

        CollectionAssert.AreEqual(new[] { newCode }, accountProvider.SetAccessCodeCalls);
        Assert.AreEqual(newCode, accountProvider.UploadedAccessCode);
        StringAssert.EndsWith(app.CurrentVpnProfileInfo!.AccessCode, newCode[^4..]);
        Assert.IsTrue(app.VpnProfileService.Get(profileId).IsAccessCodeSynced);
    }

    // the upload marked the code the profile held as it ended, so a code typed while it ran read as the account's: it
    // owed no upload, and a sign-out took it away
    [TestMethod]
    public async Task A_code_typed_during_an_upload_still_owes_its_own()
    {
        var firstCode = TestAppHelper.BuildAccessCode();
        var secondCode = BuildDistinctAccessCode(firstCode);
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount() };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        // the first code's upload, held at the portal
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        TypeAccessCode(app, profileId, firstCode);
        accountProvider.SetAccessCodeGate =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var upload = accountService.TryUploadPendingAccessCode(TestCt);
        await accountProvider.SetAccessCodeHeld.Task.WaitAsync(TestCt);

        // the person types another code meanwhile; then the first upload lands
        TypeAccessCode(app, profileId, secondCode);
        accountProvider.SetAccessCodeGate.TrySetResult();
        await upload.WaitAsync(TestCt);

        var profile = app.VpnProfileService.Get(profileId);
        Assert.AreEqual(secondCode, profile.AccessCode);
        Assert.IsFalse(profile.IsAccessCodeSynced, "The second code never reached the account.");
    }

    // A refresh applied the account's code over one typed while its upload ran, which never reached the account: the
    // person's choice was thrown away
    [TestMethod]
    public async Task A_code_typed_during_a_refresh_is_not_replaced_by_the_accounts()
    {
        var firstCode = TestAppHelper.BuildAccessCode();
        var secondCode = BuildDistinctAccessCode(firstCode);
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount() };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        // the refresh's upload of the first code, held at the portal
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        TypeAccessCode(app, profileId, firstCode);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        accountProvider.SetAccessCodeGate = gate;
        var refresh = accountService.Refresh(TestCt);
        await accountProvider.SetAccessCodeHeld.Task.WaitAsync(TestCt);

        // the person types the second code meanwhile; then the upload lands, and the refresh reads the account
        accountProvider.SetAccessCodeGate = null;
        TypeAccessCode(app, profileId, secondCode);
        gate.TrySetResult();
        await refresh.WaitAsync(TestCt);

        var profile = app.VpnProfileService.Get(profileId);
        Assert.AreEqual(secondCode, profile.AccessCode, "The account's code was put over the one typed.");
        Assert.IsFalse(profile.IsAccessCodeSynced);
    }

    // the connect's upload and a refresh's went side by side, so an older code's upload that landed after a newer
    // one's left the account with the older code, while the device took the newer one for the account's
    [TestMethod]
    public async Task Two_uploads_land_in_the_order_the_codes_were_typed()
    {
        var firstCode = TestAppHelper.BuildAccessCode();
        var secondCode = BuildDistinctAccessCode(firstCode);
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount() };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        // the connect's upload of the first code, held at the portal
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        TypeAccessCode(app, profileId, firstCode);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        accountProvider.SetAccessCodeGate = gate;
        var firstUpload = accountService.TryUploadPendingAccessCode(TestCt);
        await accountProvider.SetAccessCodeHeld.Task.WaitAsync(TestCt);

        // the person types the second code, whose refresh uploads it; then the first upload lands
        accountProvider.SetAccessCodeGate = null;
        TypeAccessCode(app, profileId, secondCode);
        var refresh = accountService.Refresh(TestCt);
        gate.TrySetResult();
        await firstUpload.WaitAsync(TestCt);
        await refresh.WaitAsync(TestCt);

        Assert.AreEqual(secondCode, accountProvider.UploadedAccessCode, "The account holds the older code.");
        var profile = app.VpnProfileService.Get(profileId);
        Assert.AreEqual(secondCode, profile.AccessCode);
        Assert.IsTrue(profile.IsAccessCodeSynced);
    }

    [TestMethod]
    public async Task A_code_typed_while_the_portal_is_blocked_is_uploaded_at_the_next_refresh()
    {
        var accountCode = TestAppHelper.BuildAccessCode();
        var typedCode = BuildDistinctAccessCode(accountCode);
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(accountCode) };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        // the portal is blocked — which is ordinary where VpnHood is used — so the code is typed here
        // and the account never hears about it
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        accountProvider.SetAccessCodeException = new HttpRequestException("portal unreachable");
        TypeAccessCode(app, profileId, typedCode);
        Assert.IsFalse(app.VpnProfileService.Get(profileId).IsAccessCodeSynced);

        // the connection came up, so the portal is reachable again
        accountProvider.SetAccessCodeException = null;
        await accountService.Refresh(TestCt);

        var profile = app.VpnProfileService.Get(profileId);
        Assert.AreEqual(typedCode, accountProvider.UploadedAccessCode,
            "the refresh must offer the pending code BEFORE reading the account, or it silently " +
            "overwrites a decision the person made");
        Assert.AreEqual(typedCode, profile.AccessCode);
        Assert.IsTrue(profile.IsAccessCodeSynced);
    }

    [TestMethod]
    public async Task A_pending_code_survives_sign_out_because_the_account_never_took_it()
    {
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount() };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        accountProvider.SetAccessCodeException = new HttpRequestException("portal unreachable");
        TypeAccessCode(app, profileId, TestAppHelper.BuildAccessCode());

        await accountService.AuthenticationService.SignOut(AppUiContext.RequiredContext, TestCt);

        Assert.IsNotNull(app.VpnProfileService.Get(profileId).AccessCode,
            "a code the account never took never became the account's, so it is not the account's to take away");
    }

    [TestMethod]
    public async Task A_working_account_asks_the_portal_nothing()
    {
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(TestAppHelper.BuildAccessCode()) };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        // Nothing it holds has expired — no subscription end, no code expiry — so there is nothing to
        // ask about. A credential that works needs no permission to go on working, and the portal is
        // exactly what this app's users often cannot reach. Free accounts carry no expiry at all and
        // are the many: every read of theirs must be free.
        var callsAfterSignIn = accountProvider.GetAccountCalls;
        for (var i = 0; i < 5; i++)
            await accountService.GetAccount(TestCt);

        Assert.AreEqual(callsAfterSignIn, accountProvider.GetAccountCalls,
            "a device that is fine must cost the portal nothing — no launch poll, no recheck clock");
    }

    [TestMethod]
    public async Task Clearing_a_code_while_signed_in_never_empties_the_account_slot()
    {
        var accountCode = TestAppHelper.BuildAccessCode();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(accountCode) };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        Assert.IsNotNull(app.VpnProfileService.Get(profileId).AccessCode);

        // The app has no way to empty the account's slot: inventory lives in the panel (§5, §7), and
        // there is no Remove at all while signed in. Clearing the profile therefore says nothing to
        // the account, and the very next refresh hands the code straight back.
        TypeAccessCode(app, profileId, null);
        await accountService.Refresh(TestCt);

        Assert.AreEqual(accountCode, app.VpnProfileService.Get(profileId).AccessCode);
        Assert.IsFalse(accountProvider.SetAccessCodeCalls.Any(x => x == null),
            "nothing in the app may reach for the account's slot");
    }

    [TestMethod]
    public async Task A_device_code_the_server_would_refuse_is_replaced_at_sign_in_and_connects()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var baseToken = await TestHelper.CreateAccessToken(server);
        var premiumToken = await TestHelper.CreateAccessToken(server, maxClientCount: 6);
        var unknownCode = TestAppHelper.BuildAccessCode();
        var accountCode = BuildDistinctAccessCode(unknownCode);
        accessManager.AccessCodes.Add(accountCode, premiumToken.TokenId);

        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(accountCode) };
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AccountProvider = accountProvider;
        appOptions.AccessKeys = [baseToken.ToAccessKey()];
        appOptions.Premium = new AppPremiumOptions { AllowImportAccessCode = true };
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var accountService = GetAccountService(app);

        // This device holds a code the access server has never heard of, and the person chose
        // "sign in without it" at the prompt (§6) — which removes it before the sign-in, so there is
        // nothing to upload and nothing dead left to block a working credential.
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        TypeAccessCode(app, profileId, unknownCode);
        TypeAccessCode(app, profileId, null);

        await SignIn(accountService);
        await app.Connect(profileId, TestCt);

        var profile = app.VpnProfileService.Get(profileId);
        Assert.AreEqual(AppConnectionState.Connected, app.ConnectionState);
        Assert.AreEqual(accountCode, profile.AccessCode,
            "sign-in put the account's ranked code on the device, so the dead one never reaches a connection");
        Assert.IsNull(profile.AccessCodeRefusal);
        Assert.IsNull(accountProvider.UploadedAccessCode, "a code removed at the prompt is never uploaded");
    }

    [TestMethod]
    public async Task A_refused_account_code_is_reported_so_the_account_stops_handing_it_out()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var baseToken = await TestHelper.CreateAccessToken(server);

        // the account's code, and the access server has never heard of it
        var deadCode = TestAppHelper.BuildAccessCode();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount() };
        await accountProvider.SetAccessCode(deadCode, TestCt);

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AccountProvider = accountProvider;
        appOptions.AccessKeys = [baseToken.ToAccessKey()];
        appOptions.Premium = new AppPremiumOptions { AllowImportAccessCode = true };
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        await SignIn(GetAccountService(app));
        Assert.AreEqual(deadCode, app.VpnProfileService.Get(profileId).AccessCode,
            "the account handed its code down before anything was tried");

        var ex = await Assert.ThrowsExactlyAsync<SessionException>(() => app.Connect(profileId, TestCt));
        Assert.AreEqual(SessionErrorCode.AccessCodeRejected, ex.SessionResponse.ErrorCode);

        // ONE bit of news, and the code is what names it (keyring plan §4)
        Assert.HasCount(1, accountProvider.ReportedRejections);
        Assert.AreEqual(deadCode, accountProvider.ReportedRejections[0]);

        // …and the point of telling it: every other device asks the same account, and it now knows
        // this code was refused, so it ranks past it in favour of anything else the person holds.
        // Here there IS nothing else, and a refusal demotes a code rather than taking it away
        // (keyring plan §4) — so the same code keeps coming back, and so does the same honest error.
        Assert.IsTrue(accountProvider.RejectedCodes.Contains(deadCode),
            "the account must remember that the access server refused this code");
        Assert.AreEqual(deadCode, accountProvider.Account?.AccessCodeInfo?.AccessCode,
            "with nothing to fall back to the account keeps serving it: it is still the person's code");

        // nothing was deleted anywhere (§3): the code is still in the slot, and still on the device
        Assert.AreEqual(deadCode, accountProvider.UploadedAccessCode);
        var profile = app.VpnProfileService.Get(profileId);
        Assert.AreEqual(deadCode, profile.AccessCode);
        Assert.IsNotNull(profile.AccessCodeRefusal);

        // Retry, with no second endpoint: writing the code again lifts the refusal, so the code
        // stops being demoted at all
        await accountProvider.SetAccessCode(deadCode, TestCt);
        Assert.IsFalse(accountProvider.RejectedCodes.Contains(deadCode));
        Assert.AreEqual(deadCode, accountProvider.Account?.AccessCodeInfo?.AccessCode);
    }

    [TestMethod]
    public async Task A_refused_code_the_account_is_not_serving_is_never_reported()
    {
        // The account serves one code; a refusal arrives for a DIFFERENT one — a code typed on this
        // device and never uploaded, or one left over from before a replacement. Reporting it would
        // disable a credential the account is serving perfectly well, so the guard is the app's as
        // well as the backend's (§4).
        var accountCode = TestAppHelper.BuildAccessCode();
        var strangerCode = BuildDistinctAccessCode(accountCode);
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount() };
        await accountProvider.SetAccessCode(accountCode, TestCt);

        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);

        await accountService.TryReportAccessCodeRejected(strangerCode, TestCt);

        Assert.IsEmpty(accountProvider.ReportedRejections,
            "a code the account is not serving must never be reported against the account's own");
        Assert.AreEqual(accountCode, accountProvider.Account?.AccessCodeInfo?.AccessCode,
            "the account's own code is untouched by another code's refusal");

        // and the one it IS serving goes through
        await accountService.TryReportAccessCodeRejected(accountCode, TestCt);
        Assert.HasCount(1, accountProvider.ReportedRejections);
        Assert.IsTrue(accountProvider.RejectedCodes.Contains(accountCode));
    }
}
