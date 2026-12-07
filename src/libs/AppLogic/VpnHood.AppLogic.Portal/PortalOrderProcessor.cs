using System.Security.Authentication;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppLogic.Portal.Dto;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.Portal;

/// <summary>
/// Portal reconciliation: POST /billing/purchases answers the purchase's state, and a
/// provisioned one completes the order; the account's next refresh then reads the account's code
/// and subscription, as the portal ranks them. A short retry only covers the store-side "pending" state.
/// </summary>
internal class PortalOrderProcessor(
    HttpClient httpClient,
    IAuthenticationProvider authenticationProvider,
    string storeId,
    string packageName)
    : IOrderProcessor
{
    public async Task<PurchaseAttribution> PreparePurchase(CancellationToken cancellationToken)
    {
        // The portal's external uid is a UUID by contract, which is what lets every store take it as
        // it is — Apple only accepts a UUID. Reshaping it is the billing provider's business.
        var userId = authenticationProvider.UserId
            ?? throw new AuthenticationException("Could not prepare the purchase because the user is not signed in.");

        // The Microsoft Store gives the app no receipt: the app proves a purchase with a key it makes from the
        // portal's ticket, so the ticket is part of what the purchase is attributed with.
        var serviceTicket = storeId == StoreIds.Microsoft
            ? (await new PortalApiClient(httpClient, authenticationProvider)
                .CreateServiceTicket(storeId, packageName, cancellationToken).Vhc()).ServiceTicket
            : null;

        return new PurchaseAttribution { UserId = userId, ServiceTicket = serviceTicket };
    }

    public async Task CompleteOrder(PurchaseProof purchaseProof, CancellationToken cancellationToken)
    {
        // each try under the buyer's own session: the retry after a pending answer took whoever was signed in by then
        var buyer = authenticationProvider.UserId;
        var apiClient = new PortalApiClient(httpClient, authenticationProvider);
        for (var counter = 0; ; counter++) {
            if (authenticationProvider.UserId != buyer)
                throw new InvalidOperationException(
                    "The signed-in account changed while the purchase was being redeemed; Restore completes it.");

            var state = await apiClient
                .CreatePurchase(storeId, packageName, purchaseProof, cancellationToken).Vhc();

            if (state == PortalPurchaseState.Provisioned)
                return;

            // store-side payment not complete yet — brief retry, then give up loudly
            VhLogger.Instance.LogWarning("Purchase is still pending at the store. Attempt: {Attempt}", counter + 1);
            if (counter == 2)
                throw new InvalidOperationException("The store has not completed the payment yet. Try again later.");
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).Vhc();
        }
    }
}
