namespace VpnHood.AppLogic.Stores.GooglePlay.Billing;

internal class SubscriptionPlanToken
{
    public required string ProductId { get; set; }
    public required string BasePlanId { get; set; }
    public required string OfferToken { get; set; }
}