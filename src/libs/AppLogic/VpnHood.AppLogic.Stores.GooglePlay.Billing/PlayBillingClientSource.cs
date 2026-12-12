using Android.BillingClient.Api;
using Android.Gms.Common;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Stores.GooglePlay.Billing.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.Stores.GooglePlay.Billing;

// Play's billing clients, each with a listener of its own, whose answers go to the purchase flow as that client's
internal sealed class PlayBillingClientSource(PlayPurchaseFlow purchaseFlow) : IBillingClientSource<BillingClient>
{
    public BillingClient Create()
    {
        BillingClient? client = null;
        var builder = BillingClient.NewBuilder(Application.Context);

        // the listener names its own client, made just below, before any purchase can be answered
        // ReSharper disable once AccessToModifiedClosure - the client is made after its listener
        builder.SetListener((billingResult, purchases) => purchaseFlow.Settle(client, billingResult, purchases));

        // We don't have the On-Time Purchase in this app, but if EnablePendingPurchases is not implemented,
        // we get the error "Pending purchases for one-time products must be supported."
        client = builder.EnablePendingPurchases(
            PendingPurchasesParams.NewBuilder().EnableOneTimeProducts().Build()
        ).Build();

        return client;
    }

    public bool IsReady(BillingClient client)
    {
        return client.IsReady;
    }

    public async Task Connect(BillingClient client)
    {
        var result = GoogleApiAvailability.Instance.IsGooglePlayServicesAvailable(Application.Context);
        if (result != ConnectionResult.Success)
            throw GoogleBillingErrors.PlayUnavailable();

        var billingResult = await client.StartConnectionAsync().Vhc();
        if (billingResult.ResponseCode != BillingResponseCode.Ok)
            throw GoogleBillingErrors.Create(billingResult);
    }

    public void Retire(BillingClient client)
    {
        try {
            client.EndConnection();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not end a Google Play billing connection.");
        }

        client.TryDispose(LogLevel.Warning);
    }
}
