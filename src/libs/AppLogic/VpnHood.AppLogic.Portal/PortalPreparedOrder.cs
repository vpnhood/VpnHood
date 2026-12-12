using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppLogic.Portal.Dto;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.Portal;

// One purchase's order: POST /billing/purchases answers the purchase's state, and a provisioned one completes it; the
// account's next refresh then reads the account's code and subscription, as the portal ranks them. A short retry only
// covers the store-side "pending" state. Each try by the buyer's session as it stands then, whose refusal ends that
// session alone
internal class PortalPreparedOrder(
    HttpClient httpClient,
    IAuthenticationProvider authenticationProvider,
    PurchaseAttribution attribution,
    string storeId,
    string packageName)
    : IPreparedOrder
{
    public PurchaseAttribution Attribution => attribution;

    public async Task CompleteOrder(PurchaseProof purchaseProof, CancellationToken cancellationToken)
    {
        for (var counter = 0; ; counter++) {
            // The session signed in at each try, read with its user: the buyer's goes on, a new one of the same person
            // included, as after a sign-out and sign-in while the store's sheet was up; another person's never carries
            // it, and the buyer takes the purchase with a Restore
            var session = await authenticationProvider.GetSession(cancellationToken).Vhc();
            if (session == null || session.UserId != attribution.UserId)
                throw new InvalidOperationException(
                    "The signed-in account changed while the purchase was being redeemed; Restore completes it.");

            var apiClient = new PortalApiClient(httpClient, session.AccessToken, authenticationProvider);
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
