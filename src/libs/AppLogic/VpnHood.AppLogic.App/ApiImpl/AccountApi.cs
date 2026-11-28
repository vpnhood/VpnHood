using VpnHood.AppLogic.Api.Accounts;
using VpnHood.AppLogic.App.Services.Accounts;
using VpnHood.AppLogic.App.DtoConverters;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppLogic.App.ApiImpl;

internal sealed class AccountApi(VpnHoodApp app) : IAccountApi
{
    // NotSupportedException, as the other calls without their backend throw, where it was a bare Exception. Each call
    // awaits, so this failure too comes in its task, where it came before the task to a caller that keeps the task.
    private AccountService AccountService =>
        app.AppServices.AccountService ??
        throw new NotSupportedException("The app has no account backend.");

    public async Task<Account?> Get(CancellationToken cancellationToken)
    {
        if (app.AppServices.AccountService is null)
            return null;

        var account = await app.AppServices.AccountService.GetAccount(cancellationToken).Vhc();
        return account?.ToAppDto();
    }

    public async Task Refresh(CancellationToken cancellationToken)
    {
        await AccountService.Refresh(cancellationToken: cancellationToken).Vhc();
    }

    public async Task<Uri?> GetPasswordResetUrl(CancellationToken cancellationToken)
    {
        if (app.AppServices.AccountService is null)
            return null;

        return await app.AppServices.AccountService.AuthenticationService.GetPasswordResetUrl(cancellationToken).Vhc();
    }

    public async Task<SignInResult> SignIn(SignInOptions signInOptions, CancellationToken cancellationToken)
    {
        if (!AccountService.AuthenticationService.ProviderIds.Contains(signInOptions.ProviderId))
            throw new NotSupportedException($"Sign-in provider is not supported. ProviderId: {signInOptions.ProviderId}");

        // the window this process has, if any: the desktop service never has one, and a provider
        // that needs one says so
        var result = await AccountService.AuthenticationService
            .SignIn(AppUiContext.Context, signInOptions.ToProvider(), cancellationToken).Vhc();
        return result.ToAppDto();
    }

    public async Task SignOut(CancellationToken cancellationToken)
    {
        await AccountService.AuthenticationService.SignOut(AppUiContext.Context, cancellationToken).Vhc();
    }

    public async Task Delete(CancellationToken cancellationToken)
    {
        await AccountService.DeleteAccount(AppUiContext.Context, cancellationToken).Vhc();
    }
}