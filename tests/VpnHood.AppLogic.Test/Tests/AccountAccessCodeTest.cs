using System.Net;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.Api.Premium;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Services.Accounts;
using VpnHood.AppLogic.App.VpnProfiles;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Net.Toolkit.Storages;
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
    private static Account CreateFreeAccount(string? accessCode = null, string? userId = null)
    {
        return new Account {
            UserId = userId ?? Guid.Empty.ToString(),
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
        TypeAccessCode(app.VpnProfileService, vpnProfileId, accessCode);
    }

    private static void TypeAccessCode(VpnProfileService profileService, Guid vpnProfileId, string? accessCode)
    {
        profileService.Update(vpnProfileId,
            new VpnProfileUpdateParams { AccessCode = new Patch<string?>(accessCode) });
    }

    // a profile store of the test's own, in a folder of its own
    private Storage CreateStorage()
    {
        return new Storage(new FileSystemStorageProvider(),
            Path.Combine(TestAppHelper.WorkingPath, Guid.NewGuid().ToString()));
    }

    private static void AssertUpload(TestAccountProvider accountProvider, string userId, string accessCode)
    {
        var upload = accountProvider.AccessCodeUploads.Single();
        Assert.AreEqual(userId, upload.UserId, "The code went to another account.");
        Assert.AreEqual(accessCode, upload.AccessCode);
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

    // A sign-out the provider could not begin was followed by a refresh, which read the account it never left, and
    // whose own failure would have hidden why
    [TestMethod]
    public async Task A_sign_out_that_could_not_begin_reports_its_timeout_and_refreshes_nothing()
    {
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount() };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        await SignIn(accountService);
        var getAccountCalls = accountProvider.GetAccountCalls;

        accountProvider.TestAuthenticationProvider.SignOutException =
            new TimeoutException("Test: a sign-in under way keeps the credentials.");

        await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
            accountService.AuthenticationService.SignOut(AppUiContext.RequiredContext, TestCt));

        Assert.AreEqual(getAccountCalls, accountProvider.GetAccountCalls, "The sign-out that never began refreshed.");
        Assert.IsNotNull(accountService.AuthenticationService.UserId);
    }

    // A code typed while the portal is out of reach waits for the account signed in when it was typed: another
    // account signed in on the device before the upload, a shared device's say, never gets it, while the device goes on
    // using it, and the account it waits for gets it once back (finding 390)
    [TestMethod]
    public async Task A_waiting_code_goes_only_to_the_account_it_was_typed_for()
    {
        var typedCode = TestAppHelper.BuildAccessCode();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(userId: "user-a") };
        var authenticationProvider = accountProvider.TestAuthenticationProvider;
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        authenticationProvider.NextUserId = "user-a";
        await SignIn(accountService);

        // A types a code with the portal out of reach: the connect's upload fails, and A signs out
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        accountProvider.SetAccessCodeException = new HttpRequestException("portal unreachable");
        TypeAccessCode(app, profileId, typedCode);
        await accountService.TryUploadPendingAccessCode(TestCt);
        await accountService.AuthenticationService.SignOut(AppUiContext.RequiredContext, TestCt);

        // B signs in on the same device with the portal back: neither the sign-in's refresh nor a connect's upload
        // sends it
        accountProvider.SetAccessCodeException = null;
        authenticationProvider.NextUserId = "user-b";
        accountProvider.Account = CreateFreeAccount(userId: "user-b");
        await SignIn(accountService);
        await accountService.TryUploadPendingAccessCode(TestCt);
        Assert.IsEmpty(accountProvider.AccessCodeUploads, "B's account got the code A typed.");
        var profile = app.VpnProfileService.Get(profileId);
        Assert.AreEqual(typedCode, profile.AccessCode, "The device stopped using the code it holds.");
        Assert.IsFalse(profile.IsAccessCodeSynced, "The code was taken as uploaded while A never got it.");

        // A comes back: the code goes to A
        await accountService.AuthenticationService.SignOut(AppUiContext.RequiredContext, TestCt);
        authenticationProvider.NextUserId = "user-a";
        accountProvider.Account = CreateFreeAccount(userId: "user-a");
        await SignIn(accountService);
        AssertUpload(accountProvider, "user-a", typedCode);
        Assert.IsTrue(app.VpnProfileService.Get(profileId).IsAccessCodeSynced);
    }

    // The account held answered for whoever signed in after it was read: a sign-in the account service had not heard of
    // yet was shown the account, and served the code, of the person before
    [TestMethod]
    public async Task A_held_account_answers_only_for_its_own_person()
    {
        var accountCode = TestAppHelper.BuildAccessCode();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(accountCode, userId: "user-a") };
        var authenticationProvider = accountProvider.TestAuthenticationProvider;
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        authenticationProvider.NextUserId = "user-a";
        await SignIn(accountService);
        var accountA = await accountService.GetAccount(TestCt);
        Assert.AreEqual("user-a", accountA?.UserId);

        // B signs in at the provider, and the account service has not refreshed for it yet
        authenticationProvider.NextUserId = "user-b";
        accountProvider.Account = CreateFreeAccount(userId: "user-b");
        await authenticationProvider.SignIn(AppUiContext.RequiredContext,
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);

        Assert.IsNull(await accountService.GetHeldAccount(TestCt), "B was shown A's account.");
        var accountB = await accountService.GetAccount(TestCt);
        Assert.AreEqual("user-b", accountB?.UserId);
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        Assert.IsNull(app.VpnProfileService.Get(profileId).AccessCode, "B's free account was served A's code.");
    }

    // The same where B's read fails: the account held, and the code it gave the profile, were A's still
    [TestMethod]
    public async Task A_failed_read_for_the_next_person_leaves_nothing_of_the_one_before()
    {
        var accountCode = TestAppHelper.BuildAccessCode();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(accountCode, userId: "user-a") };
        var authenticationProvider = accountProvider.TestAuthenticationProvider;
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        authenticationProvider.NextUserId = "user-a";
        await SignIn(accountService);
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        Assert.AreEqual(accountCode, app.VpnProfileService.Get(profileId).AccessCode);

        // B signs in at the provider, and B's read fails
        authenticationProvider.NextUserId = "user-b";
        await authenticationProvider.SignIn(AppUiContext.RequiredContext,
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);

        accountProvider.GetAccountException = new HttpRequestException("portal unreachable");
        var accountTime = accountService.AccountTime;
        await Assert.ThrowsAsync<HttpRequestException>(() => accountService.GetAccount(TestCt));

        Assert.IsNull(app.VpnProfileService.Get(profileId).AccessCode, "B was served A's code.");
        Assert.IsNull(await accountService.GetHeldAccount(TestCt));
        Assert.IsGreaterThan(accountTime, accountService.AccountTime, "The UI was not told the account changed.");
    }

    // A sign-in during a refresh's read gave the next person's free account, which took the place of the one held while
    // the profile kept that one's code: the next person was served the premium of the person before
    [TestMethod]
    public async Task A_sign_in_during_a_refresh_leaves_nothing_of_the_person_before()
    {
        var accountCode = TestAppHelper.BuildAccessCode();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(accountCode, userId: "user-a") };
        var authenticationProvider = accountProvider.TestAuthenticationProvider;
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        authenticationProvider.NextUserId = "user-a";
        await SignIn(accountService);
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        Assert.AreEqual(accountCode, app.VpnProfileService.Get(profileId).AccessCode);

        // a refresh reads the account, and B, with a free account, signs in at the provider before it answers
        var getAccountEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        accountProvider.GetAccountEnd = getAccountEnd;
        var refresh = accountService.Refresh(TestCt);
        await accountProvider.GetAccountHeld.Task.WaitAsync(TestCt);
        authenticationProvider.NextUserId = "user-b";
        await authenticationProvider.SignIn(AppUiContext.RequiredContext,
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);

        accountProvider.Account = CreateFreeAccount(userId: "user-b");
        getAccountEnd.SetResult();
        await refresh;

        Assert.IsNull(app.VpnProfileService.Get(profileId).AccessCode, "B was served A's code.");
        Assert.AreEqual("user-b", (await accountService.GetHeldAccount(TestCt))?.UserId);
    }

    // A code typed while nobody is signed in goes to the first account it is offered to, which claims it before the
    // upload: where that upload fails, the code waits for that account, not for whoever signs in next (finding 390)
    [TestMethod]
    public async Task A_code_typed_signed_out_waits_for_the_first_account_it_was_offered_to()
    {
        var typedCode = TestAppHelper.BuildAccessCode();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(userId: "user-a") };
        var authenticationProvider = accountProvider.TestAuthenticationProvider;
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        TypeAccessCode(app, profileId, typedCode);

        // A signs in with the portal out of reach: the sign-in's refresh fails at the upload
        authenticationProvider.NextUserId = "user-a";
        accountProvider.SetAccessCodeException = new HttpRequestException("portal unreachable");
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => SignIn(accountService));
        await accountService.AuthenticationService.SignOut(AppUiContext.RequiredContext, TestCt);

        // B signs in with the portal back: the code waits for A
        accountProvider.SetAccessCodeException = null;
        authenticationProvider.NextUserId = "user-b";
        accountProvider.Account = CreateFreeAccount(userId: "user-b");
        await SignIn(accountService);
        Assert.IsEmpty(accountProvider.AccessCodeUploads, "B's account got the code A's sign-in claimed.");
        Assert.IsFalse(app.VpnProfileService.Get(profileId).IsAccessCodeSynced);
    }

    // An account ranking a waiting code is no sign that the account it waits for got it, nor its slot: the code waits
    // for its upload, which alone makes it the account's (finding 390)
    [TestMethod]
    public async Task An_account_ranking_a_waiting_code_leaves_it_to_its_upload()
    {
        var typedCode = TestAppHelper.BuildAccessCode();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(userId: "user-a") };
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        accountProvider.TestAuthenticationProvider.NextUserId = "user-a";
        await SignIn(accountService);

        // typed on the device, the profile's own write, and not uploaded yet
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        TypeAccessCode(app, profileId, typedCode);

        app.VpnProfileService.SetAccountAccessCode(profileId, typedCode, userId: "user-a");
        Assert.IsFalse(app.VpnProfileService.Get(profileId).IsAccessCodeSynced,
            "An account ranking the code took it as uploaded.");

        await accountService.TryUploadPendingAccessCode(TestCt);
        AssertUpload(accountProvider, "user-a", typedCode);
        Assert.IsTrue(app.VpnProfileService.Get(profileId).IsAccessCodeSynced);
    }

    // The account a waiting code goes to is kept with the profile, the one it was typed for and the one that claimed a
    // code typed signed out, so both hold after a restart (finding 390)
    [TestMethod]
    public async Task A_waiting_codes_account_is_kept_across_a_restart()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var authenticationProvider = new TestAuthenticationProvider { NextUserId = "user-a" };
        var storage = CreateStorage();
        var profileService = new VpnProfileService(storage, app.Descriptor, authenticationProvider);
        var typedFor = profileService.ImportAccessKey(CreateToken().ToAccessKey());
        var claimed = profileService.ImportAccessKey(CreateToken().ToAccessKey());

        // typed signed out, then claimed by the first account it is offered to
        TypeAccessCode(profileService, claimed.VpnProfileId, TestAppHelper.BuildAccessCode());
        Assert.IsNotNull(profileService.ClaimAccessCode(claimed.VpnProfileId, "user-b"));

        // typed while A is signed in
        await authenticationProvider.SignIn(uiContext: null, new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        TypeAccessCode(profileService, typedFor.VpnProfileId, TestAppHelper.BuildAccessCode());

        // the profiles read again from their file, as at the app's next start
        var reloaded = new VpnProfileService(storage, app.Descriptor, authenticationProvider: null);
        Assert.AreEqual("user-a", reloaded.FindById(typedFor.VpnProfileId)?.AccessCodeUserId);
        Assert.AreEqual("user-b", reloaded.FindById(claimed.VpnProfileId)?.AccessCodeUserId);
    }

    // A code waiting for an account that signed out gives way to the code the account signed in now serves, so its
    // person is served on the device by what they pay for; the waiting code goes to neither account (finding 390)
    [TestMethod]
    public async Task Another_accounts_waiting_code_gives_way_to_the_signed_in_accounts_own()
    {
        var typedCode = TestAppHelper.BuildAccessCode();
        var accountCode = BuildDistinctAccessCode(typedCode);
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(userId: "user-a") };
        var authenticationProvider = accountProvider.TestAuthenticationProvider;
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        authenticationProvider.NextUserId = "user-a";
        await SignIn(accountService);

        // A types a code with the portal out of reach, and signs out
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        accountProvider.SetAccessCodeException = new HttpRequestException("portal unreachable");
        TypeAccessCode(app, profileId, typedCode);
        await accountService.AuthenticationService.SignOut(AppUiContext.RequiredContext, TestCt);

        // B, whose account serves a code of its own, signs in with the portal back
        accountProvider.SetAccessCodeException = null;
        authenticationProvider.NextUserId = "user-b";
        accountProvider.Account = CreateFreeAccount(accountCode, userId: "user-b");
        await SignIn(accountService);

        Assert.IsEmpty(accountProvider.AccessCodeUploads, "B's account got the code A typed.");
        var profile = app.VpnProfileService.Get(profileId);
        Assert.AreEqual(accountCode, profile.AccessCode, "B's own code did not reach the device.");
        Assert.IsTrue(profile.IsAccessCodeSynced);
    }

    // The person signed in typing a waiting code again makes it theirs, as typing is the choice: a code waiting for an
    // account that never comes back is not stranded (finding 390)
    [TestMethod]
    public async Task Typing_a_waiting_code_again_makes_it_the_signed_in_accounts()
    {
        var typedCode = TestAppHelper.BuildAccessCode();
        var accountProvider = new TestAccountProvider { Account = CreateFreeAccount(userId: "user-a") };
        var authenticationProvider = accountProvider.TestAuthenticationProvider;
        await using var app = CreateAppWithAccount(accountProvider);
        var accountService = GetAccountService(app);
        authenticationProvider.NextUserId = "user-a";
        await SignIn(accountService);

        // A's code waits for A, who signs out; B, whose account serves none, signs in
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        accountProvider.SetAccessCodeException = new HttpRequestException("portal unreachable");
        TypeAccessCode(app, profileId, typedCode);
        await accountService.AuthenticationService.SignOut(AppUiContext.RequiredContext, TestCt);
        accountProvider.SetAccessCodeException = null;
        authenticationProvider.NextUserId = "user-b";
        accountProvider.Account = CreateFreeAccount(userId: "user-b");
        await SignIn(accountService);
        Assert.IsEmpty(accountProvider.AccessCodeUploads);

        // B types it again: B's now
        TypeAccessCode(app, profileId, typedCode);
        await accountService.TryUploadPendingAccessCode(TestCt);
        AssertUpload(accountProvider, "user-b", typedCode);
        Assert.IsTrue(app.VpnProfileService.Get(profileId).IsAccessCodeSynced);
    }

    // An upload marks its code synced only for the account it was made for: the same code owed to another account by
    // then still owes that account its upload (finding 390)
    [TestMethod]
    public async Task An_upload_marks_its_code_synced_only_for_its_own_account()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var authenticationProvider = new TestAuthenticationProvider { NextUserId = "user-b" };
        await authenticationProvider.SignIn(uiContext: null, new SignInOptions { ProviderId = AuthProviders.Google },
            TestCt);

        var profileService = new VpnProfileService(CreateStorage(), app.Descriptor, authenticationProvider);
        var profile = profileService.ImportAccessKey(CreateToken().ToAccessKey());
        var accessCode = TestAppHelper.BuildAccessCode();
        TypeAccessCode(profileService, profile.VpnProfileId, accessCode);

        profileService.MarkAccessCodeSynced(profile.VpnProfileId, accessCode, userId: "user-a");
        Assert.IsFalse(profileService.FindById(profile.VpnProfileId)?.IsAccessCodeSynced,
            "An upload for A marked the code owed to B synced.");

        profileService.MarkAccessCodeSynced(profile.VpnProfileId, accessCode, userId: "user-b");
        Assert.IsTrue(profileService.FindById(profile.VpnProfileId)?.IsAccessCodeSynced);
    }

    // A typed code is owed to the account signed in, so a provider whose read of it throws fails the update whole, with
    // nothing changed; the account's own code needs no such read and is applied all the same (finding 390)
    [TestMethod]
    public async Task A_throwing_sign_in_read_fails_a_typed_code_whole_and_spares_the_accounts()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var authenticationProvider = new TestAuthenticationProvider {
            UserIdException = new InvalidOperationException("The sign-in could not be read.")
        };

        var profileService = new VpnProfileService(CreateStorage(), app.Descriptor, authenticationProvider);
        var profile = profileService.ImportAccessKey(CreateToken().ToAccessKey());

        Assert.ThrowsExactly<InvalidOperationException>(() => profileService.Update(profile.VpnProfileId,
            new VpnProfileUpdateParams {
                VpnProfileName = new Patch<string?>("renamed"),
                AccessCode = new Patch<string?>(TestAppHelper.BuildAccessCode())
            }));

        var unchanged = profileService.FindById(profile.VpnProfileId);
        Assert.IsNull(unchanged?.AccessCode, "The code changed though the update failed.");
        Assert.AreNotEqual("renamed", unchanged?.VpnProfileName, "The name changed though the update failed.");

        var accountCode = TestAppHelper.BuildAccessCode();
        profileService.SetAccountAccessCode(profile.VpnProfileId, accountCode, userId: "user-a");
        var applied = profileService.FindById(profile.VpnProfileId);
        Assert.AreEqual(accountCode, applied?.AccessCode, "The account's code was not applied.");
        Assert.IsTrue(applied?.IsAccessCodeSynced);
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
