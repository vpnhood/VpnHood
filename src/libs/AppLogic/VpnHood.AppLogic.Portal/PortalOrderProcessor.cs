using System.Security.Authentication;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.Portal;

/// <summary>
/// Portal reconciliation: each purchase's order is made for the person signed in as it is prepared, and redeems the
/// store's proof by that person's session alone (<see cref="PortalPreparedOrder" />).
/// </summary>
internal class PortalOrderProcessor(
    HttpClient httpClient,
    IAuthenticationProvider authenticationProvider,
    string storeId,
    string packageName)
    : IOrderProcessor
{
    public async Task<IPreparedOrder> PreparePurchase(CancellationToken cancellationToken)
    {
        // The buyer and the credential read together: the preparation's calls carry that credential, so a sign-in
        // meanwhile changes nothing of whom it acts for
        var session = await authenticationProvider.GetSession(cancellationToken).Vhc()
            ?? throw new AuthenticationException("Could not prepare the purchase because the user is not signed in.");

        var apiClient = new PortalApiClient(httpClient, session.AccessToken, authenticationProvider);

        // The Microsoft Store gives the app no receipt: the app proves a purchase with a key it makes from the
        // portal's ticket, so the ticket is part of what the purchase is attributed with.
        var serviceTicket = storeId == StoreIds.Microsoft
            ? await CreateServiceTicket(apiClient, cancellationToken).Vhc()
            : null;

        // The portal's external uid is a UUID by contract, which is what lets every store take it as
        // it is — Apple only accepts a UUID. Reshaping it is the billing provider's business.
        var attribution = new PurchaseAttribution { UserId = session.UserId, ServiceTicket = serviceTicket };
        return new PortalPreparedOrder(httpClient, authenticationProvider, attribution, storeId, packageName);
    }

    private async Task<string> CreateServiceTicket(PortalApiClient apiClient, CancellationToken cancellationToken)
    {
        var serviceTicket = await apiClient.CreateServiceTicket(storeId, packageName, cancellationToken).Vhc();
        return serviceTicket.ServiceTicket;
    }
}
