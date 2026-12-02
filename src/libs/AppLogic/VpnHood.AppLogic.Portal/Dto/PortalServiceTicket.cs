namespace VpnHood.AppLogic.Portal.Dto;

/// <summary>
/// What a Microsoft Store purchase is attributed with: Microsoft hands the app no receipt, so the app makes a purchase
/// Store ID key with this ticket and the account's id, and that key is the purchase's proof. Good for an hour.
/// </summary>
internal class PortalServiceTicket
{
    public required string ServiceTicket { get; init; }
    public required DateTime ExpiresAt { get; init; }
}
