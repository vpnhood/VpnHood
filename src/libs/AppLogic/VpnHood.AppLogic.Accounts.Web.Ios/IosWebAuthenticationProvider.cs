using System.Security.Authentication;
using AuthenticationServices;
using Foundation;
using UIKit;
using VpnHood.AppLogic.Portal;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Client.Devices.Ios.Extensions;
using VpnHood.Core.Client.Devices.Ios.Utils;
using VpnHood.Core.Common.Exceptions;

namespace VpnHood.AppLogic.Accounts.Web.Ios;

/// <summary>
/// Provides the sign-in on the portal's own page, by every way that the page offers, in the system's own browser sheet
/// (<c>ASWebAuthenticationSession</c>). On Apple TV the system has the person's iPhone or iPad show the page.
/// </summary>
/// <remarks>The system takes the callback address itself, so the app declares no URL scheme for it.</remarks>
public sealed class IosWebAuthenticationProvider() : WebAuthenticationProvider(storage: null)
{
    private const string CallbackPath = "/signed-in";
    private readonly string _callbackScheme = NSBundle.MainBundle.BundleIdentifier?.ToLowerInvariant() ??
                                              throw new InvalidOperationException("The app has no bundle ID.");

    /// <inheritdoc/>
    /// <remarks>It is <see langword="true"/>: the system always has its sheet.</remarks>
    public override bool IsSupported => true;

    /// <inheritdoc/>
    /// <remarks>
    /// It is <c>/signed-in</c> under the app's bundle ID as the scheme, in lower case, as a browser writes any scheme. The
    /// account backend knows the app by the same address.
    /// </remarks>
    protected override Uri CallbackUri => new($"{_callbackScheme}:{CallbackPath}");

    /// <inheritdoc/>
    /// <remarks>The system gives the sheet's own answer and no other, so there is none to tell apart from it.</remarks>
    /// <exception cref="System.Security.Authentication.AuthenticationException">The system could not show the page.</exception>
    protected override async Task<Uri> ShowPage(IUiContext? uiContext, Uri pageUri, Func<Uri, bool> isAnswer,
        CancellationToken cancellationToken)
    {
        // the sheet shows over the window
        if (uiContext is null)
            throw new UiContextNotAvailableException();

        var completion = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new ASWebAuthenticationSession(new NSUrl(pageUri.AbsoluteUri), _callbackScheme,
            (callbackUrl, error) => Complete(completion, callbackUrl, error));

#if !__TVOS__
        using var presentation = new PresentationContext();
        session.PresentationContextProvider = presentation;
#endif
        await IosUtils.RunOnUiThread(() => {
            if (!session.Start())
                completion.TrySetException(new AuthenticationException("The sign-in's page could not be shown."));
        }).ConfigureAwait(false);

        // the sheet goes with the caller's wait, but on Apple TV, where the system has no call for it: it stays until its
        // person closes it
        await using var cancellation = cancellationToken.Register(() => {
#if !__TVOS__
            UIApplication.SharedApplication.InvokeOnMainThread(session.Cancel);
#endif
            completion.TrySetCanceled(cancellationToken);
        });

        var answer = await completion.Task.ConfigureAwait(false);

        // nothing else holds the session while its sheet is up, and one that is collected never answers
        GC.KeepAlive(session);
        return answer;
    }

    private static void Complete(TaskCompletionSource<Uri> completion, NSUrl? callbackUrl, NSError? error)
    {
        if (Uri.TryCreate(callbackUrl?.AbsoluteString, UriKind.Absolute, out var answer))
            completion.TrySetResult(answer);
        else if (error == null || error.Code == (long)ASWebAuthenticationSessionErrorCode.CanceledLogin)
            completion.TrySetException(new UserCanceledException("The sign-in's page was closed."));
        else
            completion.TrySetException(new AuthenticationException("The sign-in's page could not be shown.",
                new InvalidOperationException(error.Describe())));
    }

#if !__TVOS__
    private sealed class PresentationContext : NSObject, IASWebAuthenticationPresentationContextProviding
    {
        public UIWindow GetPresentationAnchor(ASWebAuthenticationSession session)
        {
            return UIApplication.SharedApplication.ConnectedScenes
                       .OfType<UIWindowScene>()
                       .SelectMany(scene => scene.Windows)
                       .FirstOrDefault(window => window.IsKeyWindow)
                   ?? throw new InvalidOperationException("No key window to show the sign-in's page over.");
        }
    }
#endif
}
