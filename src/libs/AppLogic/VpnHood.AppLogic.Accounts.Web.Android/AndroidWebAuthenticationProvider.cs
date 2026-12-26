using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.Portal;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.Accounts.Web.Android;

/// <summary>
/// Provides the sign-in on the portal's own page, by every way that the page offers, in the device's browser: a tab of it over
/// the app, made for a sign-in where the browser has such tabs (Auth Tab) and a Custom Tab where it has not, and the browser
/// itself where it has neither.
/// </summary>
/// <remarks>
/// The package brings the two activities it needs, and with them the callback address into the app's manifest. Android ends an
/// app that it needs the memory of, as while its person reads the mail with the page's code, and starts it anew for the page's
/// answer: so the sign-in is kept while the page is open, in a folder that no device backup copies.
/// </remarks>
public sealed class AndroidWebAuthenticationProvider() : WebAuthenticationProvider(OpenStorage())
{
    /// <inheritdoc/>
    public override bool IsSupported => AndroidBrowserUtils.IsExternalBrowserAvailable();

    /// <inheritdoc/>
    /// <remarks>
    /// It is <c>/signed-in</c> under the app's package name as the scheme, in lower case, as a browser writes any scheme, and
    /// with a hyphen for each underscore, which none may hold: <c>com.example.my-app:/signed-in</c> for
    /// <c>com.example.My_App</c>. The account backend knows the app by the same address.
    /// </remarks>
    protected override Uri CallbackUri { get; } = new($"{GetCallbackScheme()}:{WebCallbackActivity.CallbackPath}");

    /// <inheritdoc/>
    /// <remarks>
    /// The page closes with the person's answer, or as they go back to the app without one. A page that is still open where
    /// another sign-in begins is given up, as its person would answer the wrong one.
    /// </remarks>
    protected override async Task<Uri> ShowPage(IUiContext? uiContext, Uri pageUri, Func<Uri, bool> isAnswer,
        CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException());
        using var partialActivityScope = AppUiContext.CreatePartialIntentScope();
        return await WebPageActivity.Show(appUiContext.Activity, pageUri, CallbackUri.Scheme, isAnswer, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override Uri? TakeLateAnswer()
    {
        return WebPageActivity.TakeLateAnswer();
    }

    private static Storage OpenStorage()
    {
        var folder = Application.Context.NoBackupFilesDir ?? throw new InvalidOperationException("The app has no folder of its own.");
        return new Storage(new FileSystemStorageProvider(), folder.AbsolutePath);
    }

    // as the package's build targets give it to the manifest
    private static string GetCallbackScheme()
    {
        var packageName = Application.Context.PackageName ?? throw new InvalidOperationException("The app has no package name.");
        return packageName.ToLowerInvariant().Replace('_', '-');
    }
}
