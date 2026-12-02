using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppLogic.Stores.GalaxyStore.Billing.Iap;

namespace VpnHood.AppLogic.Stores.GalaxyStore.Billing;

/// <summary>
/// Translates Samsung IAP's error codes into the store-agnostic <see cref="BillingException" />. Samsung's own
/// message travels as the exception message; the UI branches only on the mapped <see cref="BillingErrorCode" />.
/// </summary>
internal static class GalaxyStoreBillingErrors
{
    public static BillingException Create(ErrorVo errorVo)
    {
        var errorCode = errorVo.ErrorCode;
        if (errorCode == HelperDefine.IapErrorNone)
            throw new InvalidOperationException("Samsung IAP's answer is not an error.");

        var code = errorCode switch {
            HelperDefine.IapPaymentIsCanceled => BillingErrorCode.Cancelled,
            // paid, but no receipt came back: the owned list has the purchase once Samsung settles it
            HelperDefine.IapErrorConfirmInbox => BillingErrorCode.Pending,
            HelperDefine.IapErrorAlreadyPurchased => BillingErrorCode.AlreadyOwned,
            HelperDefine.IapErrorProductDoesNotExist => BillingErrorCode.ProductUnavailable,
            HelperDefine.IapErrorItemGroupDoesNotExist => BillingErrorCode.ProductUnavailable,
            HelperDefine.IapErrorNotExistLocalPrice => BillingErrorCode.ProductUnavailable,
            HelperDefine.IapErrorNetworkNotAvailable => BillingErrorCode.NetworkError,
            HelperDefine.IapErrorIoexceptionError => BillingErrorCode.NetworkError,
            HelperDefine.IapErrorSocketTimeout => BillingErrorCode.NetworkError,
            HelperDefine.IapErrorConnectTimeout => BillingErrorCode.NetworkError,
            HelperDefine.IapErrorInitialization => BillingErrorCode.Unavailable,
            HelperDefine.IapErrorNeedAppUpgrade => BillingErrorCode.Unavailable,
            HelperDefine.IapErrorNotAvailableShop => BillingErrorCode.Unavailable,
            HelperDefine.IapErrorNeedSaLogin => BillingErrorCode.Unavailable,
            _ => BillingErrorCode.Unknown
        };

        var message = string.IsNullOrWhiteSpace(errorVo.ErrorString)
            ? $"Samsung IAP failed. ErrorCode: {errorCode}"
            : $"{errorVo.ErrorString} ErrorCode: {errorCode}";

        return new BillingException(code, message);
    }
}
