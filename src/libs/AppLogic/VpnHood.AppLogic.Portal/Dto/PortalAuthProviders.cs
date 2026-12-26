namespace VpnHood.AppLogic.Portal.Dto;

/// <summary>How the portal's people sign in, and its pages where one makes an account and where one deletes theirs.</summary>
internal class PortalAuthProviders
{
    public required IReadOnlyList<PortalAuthProvider> Providers { get; init; }
    public Uri? SignUpUrl { get; init; }
    public Uri? AccountDeletionUrl { get; init; }

    /// <summary>What the portal says of a way in, by its ID, or <see langword="null"/> where it takes none such.</summary>
    public PortalAuthProvider? Find(string id)
    {
        return Providers.FirstOrDefault(x => x.Id == id);
    }
}
