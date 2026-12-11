using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.Api.Premium;
using VpnHood.AppLogic.App.Connections;
using VpnHood.AppLogic.App.Settings;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.Test.Tests;

// What a server's answer to a connect carries for the app: a renewed key, the client's country, and on a refused access
// code the account's word, asked only after it was told.
[TestClass]
public class SessionResponseHandlerTest : TestAppBase
{
    [TestMethod]
    public async Task A_refusal_takes_its_renewed_key_and_keeps_it_no_longer()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var token = TestAppHelper.CreateOfflineToken();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        var handler = new SessionResponseHandler(app.VpnProfileService, accountService: null, app.SettingsService);

        // the server's renewed key, as a refusal carries it
        token.Name = "Renewed";
        var sessionException = new SessionException(new SessionResponse {
            ErrorCode = SessionErrorCode.GeneralError,
            AccessKey = token.ToAccessKey()
        });

        var isRepaired = await handler.HandleRefusal(sessionException,
            app.VpnProfileService.GetInfo(vpnProfile.VpnProfileId), TestCt);

        Assert.IsFalse(isRepaired);
        Assert.AreEqual("Renewed", app.VpnProfileService.GetToken(token.TokenId).Name);
        Assert.IsNull(sessionException.SessionResponse.AccessKey, "The response keeps no key once it is taken.");
    }

    [TestMethod]
    public async Task The_country_the_server_reports_is_saved_only_when_it_changed()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(TestAppHelper.CreateOfflineToken().ToAccessKey());
        var profileInfo = app.VpnProfileService.GetInfo(vpnProfile.VpnProfileId);

        // settings of their own, as the app's saves apply the country to the process's region
        var storagePath = Path.Combine(TestAppHelper.WorkingPath, "settings_" + Guid.CreateVersion7());
        Directory.CreateDirectory(storagePath);
        var settingsService = new AppSettingsService(new Storage(new FileSystemStorageProvider(), storagePath),
            remoteSettingsUrl: null) {
            UserSettings = { CountryCode = "US" }
        };

        var saveCount = 0;
        settingsService.BeforeSave += (_, _) => saveCount++;
        var handler = new SessionResponseHandler(app.VpnProfileService, accountService: null, settingsService);

        await handler.HandleRefusal(CreateRefusal(SessionErrorCode.GeneralError, clientCountry: "US"), profileInfo,
            TestCt);

        Assert.AreEqual(0, saveCount, "The same country saves nothing.");

        await handler.HandleRefusal(CreateRefusal(SessionErrorCode.GeneralError, clientCountry: "FR"), profileInfo,
            TestCt);

        Assert.AreEqual(1, saveCount);
        Assert.AreEqual("FR", settingsService.UserSettings.CountryCode);
    }

    [TestMethod]
    public async Task A_refused_code_is_reported_as_stored_before_the_account_is_asked_again()
    {
        // the account's code, which the access server refuses
        var refusedCode = TestAppHelper.BuildAccessCode();
        var accountProvider = new TestAccountProvider {
            Account = new Account { UserId = Guid.Empty.ToString(), Email = "buyer@example.com" }
        };
        await accountProvider.SetAccessCode(refusedCode, TestCt);

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AccountProvider = accountProvider;
        appOptions.AccessKeys = [TestAppHelper.CreateOfflineToken().ToAccessKey()];
        appOptions.Premium = new AppPremiumOptions { AllowImportAccessCode = true };
        await using var app = TestAppHelper.CreateClientApp(appOptions);
        var accountService = app.AppServices.AccountService ??
                             throw new InvalidOperationException("The test app has no account service.");

        await accountService.AuthenticationService.SignIn(AppUiContext.RequiredContext,
            new SignInOptions { ProviderId = AuthProviders.Google }, TestCt);

        // the connect holds the profile as its info shows it, the code masked
        var profileId = app.VpnProfileService.List().First().VpnProfileId;
        var profileInfo = app.VpnProfileService.GetInfo(profileId);
        Assert.AreNotEqual(refusedCode, profileInfo.AccessCode);

        // the account's next read held, as a slow portal's
        accountProvider.GetAccountEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new SessionResponseHandler(app.VpnProfileService, accountService, app.SettingsService);
        var refusal = handler.HandleRefusal(CreateRefusal(SessionErrorCode.AccessCodeRejected), profileInfo, TestCt);
        await accountProvider.GetAccountHeld.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        // the account heard of the code, as stored, before it was asked again
        CollectionAssert.AreEqual(new[] { refusedCode }, accountProvider.ReportedRejections);

        accountProvider.GetAccountEnd.SetResult();
        Assert.IsFalse(await refusal, "The account serves the same code: there is no repair.");
        Assert.IsNotNull(app.VpnProfileService.Get(profileId).AccessCodeRefusal);
    }

    private static SessionException CreateRefusal(SessionErrorCode errorCode, string? clientCountry = null)
    {
        return new SessionException(new SessionResponse {
            ErrorCode = errorCode,
            ClientCountry = clientCountry
        });
    }
}
