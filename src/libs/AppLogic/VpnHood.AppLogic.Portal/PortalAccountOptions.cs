using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.Portal;

/// <summary>Represents what an app gives for its account at the portal (<see cref="PortalAccountProvider.Create"/>).</summary>
public sealed class PortalAccountOptions
{
    /// <summary>
    /// Gets the portal's address, or <see langword="null"/> where the build has no portal, so its app has no account.
    /// </summary>
    public required Uri? PortalBaseUrl { get; init; }

    /// <summary>Gets the app's package name, which the portal knows the app by.</summary>
    public required string PackageName { get; init; }

    /// <summary>
    /// Gets the storage the sign-in session is kept in, one no device backup or transfer copies, as
    /// <c>AppOptionsContext.NoBackupStorage</c>.
    /// </summary>
    public required Storage Storage { get; init; }

    /// <summary>
    /// Gets the sign-ins outside the app's own form, as Google's or Apple's, offered before the portal's own email and password,
    /// and the portal's own page in the browser (<see cref="AuthProviders.OpenId"/>), with every way in that it has and the
    /// place to make an account: an extra that shows where the portal has a page, as the app asks the portal when the sign-in
    /// opens. The default is none.
    /// </summary>
    public IReadOnlyList<IAuthenticationExternalProvider> AuthenticationExternalProviders { get; init; } = [];

    /// <summary>
    /// Gets the device's restore credential, for the zero-tap restore of a sign-in, or <see langword="null"/>, the
    /// default, for none.
    /// </summary>
    public IRestoreCredentialProvider? RestoreCredentialProvider { get; init; }

    /// <summary>
    /// Gets the store this build sells through, or <see langword="null"/>, the default, where it sells nothing or on the
    /// portal's own web checkout (<see cref="UseWebBilling"/>).
    /// </summary>
    public IBillingProvider? BillingProvider { get; init; }

    /// <summary>
    /// Gets a value indicating whether the build sells on the portal's own web checkout, in the browser
    /// (<see cref="PortalWebBillingProvider"/>), for a build no store sells or whose store permits it. The default is
    /// <see langword="false"/>.
    /// </summary>
    public bool UseWebBilling { get; init; }

    /// <summary>
    /// Gets a value indicating whether any server certificate is accepted, as a development portal's. The default is
    /// <see langword="false"/>.
    /// </summary>
    public bool IgnoreSslVerification { get; init; }
}
