using VpnHood.AppLogic.Api.App;

namespace VpnHood.AppLogic.App;

internal static class AppDescriptorExtensions
{
    // A build that may send a buyer out shows any operator's shop; a store's build only one whose policy lists its
    // store, as a store allows it in some countries alone and only the policy knows which
    public static bool IsPurchaseUrlAllowed(this AppDescriptor descriptor, IReadOnlyList<string>? clientStores)
    {
        if (descriptor.Premium is not { } premium)
            return false;

        return premium.IsPurchaseUrlSupported ||
               (descriptor.BillingStoreId != null &&
                clientStores?.Contains(descriptor.BillingStoreId, StringComparer.OrdinalIgnoreCase) == true);
    }
}
