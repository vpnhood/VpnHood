using VpnHood.AppLogic.Api.Accounts;
using VpnHood.AppLogic.Api.Ads;
using VpnHood.AppLogic.Api.Billing;
using VpnHood.AppLogic.Api.Device;
using VpnHood.AppLogic.Api.Updaters;
using ProviderAccounts = VpnHood.AppLogic.Abstractions.Accounts;
using ProviderAds = VpnHood.AppLogic.Abstractions.Ads;
using ProviderBilling = VpnHood.AppLogic.Abstractions.Billing;
using ProviderDevice = VpnHood.AppLogic.Abstractions.Device;
using ProviderUpdaters = VpnHood.AppLogic.Abstractions.Updaters;

namespace VpnHood.AppLogic.App.DtoConverters;

// The provider surface and the contract say the same things in two vocabularies, and this is where
// they meet. The duplication is the point: a head's account, billing, ad or device-UI provider
// compiles against VpnHood.AppLogic.Abstractions and never sees the app's published data model, so a
// field added to the contract for a UI cannot reach a third party's provider package, and a
// provider package does not rebuild when the contract moves.
//
// Every enum maps with no default arm - a member added on either side breaks this file rather than
// arriving somewhere as a silent fallback. The classes have no such guard: a property added to one
// side and forgotten here reaches the UI as a blank, so add the pair in one edit.
internal static class ProviderDtoConverters
{
    public static Account ToAppDto(this ProviderAccounts.Account account)
    {
        return new Account {
            UserId = account.UserId,
            Name = account.Name,
            Email = account.Email,
            Subscription = account.Subscription?.ToAppDto(),
            AccessCodeInfo = account.AccessCodeInfo?.ToAppDto()
        };
    }

    public static AccessCodeInfo ToAppDto(this ProviderAccounts.AccessCodeInfo accessCodeInfo)
    {
        return new AccessCodeInfo {
            AccessCode = accessCodeInfo.AccessCode,
            ExpirationTime = accessCodeInfo.ExpirationTime
        };
    }

    public static Subscription ToAppDto(this ProviderAccounts.Subscription subscription)
    {
        return new Subscription {
            StoreId = subscription.StoreId,
            CreatedTime = subscription.CreatedTime,
            ExpirationTime = subscription.ExpirationTime,
            PriceAmount = subscription.PriceAmount,
            PriceCurrency = subscription.PriceCurrency,
            BillingPeriod = subscription.BillingPeriod,
            IsAutoRenew = subscription.IsAutoRenew,
            Management = subscription.Management.ToAppDto()
        };
    }

    public static SubscriptionManagement ToAppDto(this ProviderAccounts.SubscriptionManagement management)
    {
        return management switch {
            ProviderAccounts.SubscriptionManagement.AnotherStore => SubscriptionManagement.AnotherStore,
            ProviderAccounts.SubscriptionManagement.NotOnThisDevice => SubscriptionManagement.NotOnThisDevice,
            ProviderAccounts.SubscriptionManagement.Available => SubscriptionManagement.Available
        };
    }

    // Inbound: what a UI asked for, handed to the authentication provider.
    public static ProviderAccounts.SignInOptions ToProvider(this SignInOptions signInOptions)
    {
        return new ProviderAccounts.SignInOptions {
            ProviderId = signInOptions.ProviderId,
            UserName = signInOptions.UserName,
            Password = signInOptions.Password,
            TwoFactorCode = signInOptions.TwoFactorCode,
            IsSignUp = signInOptions.IsSignUp,
            PageUrl = signInOptions.PageUrl,
            ReturnUrl = signInOptions.ReturnUrl
        };
    }

    public static SignInResult ToAppDto(this ProviderAccounts.SignInResult signInResult)
    {
        return new SignInResult {
            State = signInResult.State.ToAppDto(),
            NewBackupCode = signInResult.NewBackupCode,
            PageUrl = signInResult.PageUrl
        };
    }

    public static SignInMethods ToAppDto(this ProviderAccounts.SignInMethods signInMethods)
    {
        return new SignInMethods {
            Methods = signInMethods.Methods.Select(x => x.ToAppDto()).ToArray(),
            RemoteMethods = signInMethods.RemoteMethods.Select(x => x.ToAppDto()).ToArray(),
            SignUpUrl = signInMethods.SignUpUrl
        };
    }

    private static SignInMethod ToAppDto(this ProviderAccounts.SignInMethod signInMethod)
    {
        return new SignInMethod {
            ProviderId = signInMethod.ProviderId,
            HasPage = signInMethod.HasPage,
            IsPageOpenedByUi = signInMethod.IsPageOpenedByUi
        };
    }

    public static SignInState ToAppDto(this ProviderAccounts.SignInState state)
    {
        return state switch {
            ProviderAccounts.SignInState.SignedIn => SignInState.SignedIn,
            ProviderAccounts.SignInState.TotpRequired => SignInState.TotpRequired,
            ProviderAccounts.SignInState.PageRequired => SignInState.PageRequired
        };
    }

    // userId: the account the plan was priced for, or null for nobody
    public static SubscriptionPlan ToAppDto(this ProviderBilling.SubscriptionPlan plan, string? userId)
    {
        return new SubscriptionPlan {
            BasePrice = plan.BasePrice,
            CurrentPrice = plan.CurrentPrice,
            Period = plan.Period,
            TrialPeriod = plan.TrialPeriod,
            PlanToken = plan.PlanToken,
            CurrencySymbol = plan.CurrencySymbol,
            CurrencyCode = plan.CurrencyCode,
            CheckoutUrl = plan.CheckoutUrl,
            UserId = userId
        };
    }

    public static PurchaseState ToAppDto(this ProviderBilling.PurchaseState purchaseState)
    {
        return purchaseState switch {
            ProviderBilling.PurchaseState.None => PurchaseState.None,
            ProviderBilling.PurchaseState.Started => PurchaseState.Started,
            ProviderBilling.PurchaseState.Processing => PurchaseState.Processing
        };
    }

    // Inbound: the plan a UI picked, handed to the store.
    public static ProviderBilling.PurchaseParams ToProvider(this PurchaseParams purchaseParams)
    {
        return new ProviderBilling.PurchaseParams {
            PlanToken = purchaseParams.PlanToken
        };
    }

    public static ShowAdResult ToAppDto(this ProviderAds.ShowAdResult result)
    {
        return result switch {
            ProviderAds.ShowAdResult.Closed => ShowAdResult.Closed,
            ProviderAds.ShowAdResult.Clicked => ShowAdResult.Clicked
        };
    }

    // Inbound: how the UI's own internal ad ended, told to the ad service.
    public static ProviderAds.ShowAdResult ToProvider(this ShowAdResult result)
    {
        return result switch {
            ShowAdResult.Closed => ProviderAds.ShowAdResult.Closed,
            ShowAdResult.Clicked => ProviderAds.ShowAdResult.Clicked
        };
    }

    public static PrivateDns ToAppDto(this ProviderDevice.PrivateDns privateDns)
    {
        return new PrivateDns {
            IsActive = privateDns.IsActive,
            Provider = privateDns.Provider
        };
    }

    public static SystemBarsInfo ToAppDto(this ProviderDevice.SystemBarsInfo systemBarsInfo)
    {
        return new SystemBarsInfo {
            TopHeight = systemBarsInfo.TopHeight,
            BottomHeight = systemBarsInfo.BottomHeight
        };
    }

    public static AppUpdateState ToAppDto(this ProviderUpdaters.AppUpdateState state, Version version)
    {
        return new AppUpdateState {
            Version = version,
            Stage = state.Stage.ToAppDto(),
            DownloadedBytes = state.DownloadedBytes,
            TotalBytes = state.TotalBytes,
            ErrorMessage = state.ErrorMessage,
            IsInstallPermissionNeeded = state.IsInstallPermissionNeeded
        };
    }

    public static AppUpdateStage ToAppDto(this ProviderUpdaters.AppUpdateStage stage)
    {
        return stage switch {
            ProviderUpdaters.AppUpdateStage.None => AppUpdateStage.None,
            ProviderUpdaters.AppUpdateStage.Available => AppUpdateStage.Available,
            ProviderUpdaters.AppUpdateStage.Downloading => AppUpdateStage.Downloading,
            ProviderUpdaters.AppUpdateStage.Downloaded => AppUpdateStage.Downloaded,
            ProviderUpdaters.AppUpdateStage.Installing => AppUpdateStage.Installing,
            ProviderUpdaters.AppUpdateStage.Failed => AppUpdateStage.Failed
        };
    }
}
