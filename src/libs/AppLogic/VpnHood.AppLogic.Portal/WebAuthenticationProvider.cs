using System.Text.Json;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Portal.Authentication;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.Portal;

/// <summary>
/// Provides the sign-in on the portal's own page, by every way that the page offers; new people make their account there too.
/// The page is an OpenID Connect issuer's, in a browser over the app, which the platform's own provider shows.
/// </summary>
/// <param name="storage">
/// Where a sign-in is kept while its page is open, for a system that may end the app meanwhile, as Android; or
/// <see langword="null"/>. It must be one that no device backup copies, as it holds the sign-in's own secrets.
/// </param>
public abstract class WebAuthenticationProvider(Storage? storage) : IAuthenticationExternalProvider
{
    private const string FlowFileName = "webSignIn.json";

    /// <inheritdoc/>
    /// <remarks>It is <see cref="AuthProviders.OpenId"/>.</remarks>
    public string ProviderId => AuthProviders.OpenId;

    /// <inheritdoc/>
    /// <remarks>It is <see langword="false"/> where the device has no browser, as an Android TV.</remarks>
    public abstract bool IsSupported { get; }

    /// <inheritdoc/>
    /// <remarks>It is half an hour: a new person makes an account on the page, and waits for the mail with its code.</remarks>
    public TimeSpan SignInTimeout => OpenIdCodeFlow.Timeout;

    /// <summary>
    /// Gets the app's own address that the page leads back to with its answer, as <c>com.example.app:/signed-in</c>.
    /// </summary>
    protected abstract Uri CallbackUri { get; }

    /// <summary>Shows the page over the app, and waits until it leads back to <see cref="CallbackUri"/>.</summary>
    /// <param name="uiContext">The window, or <see langword="null"/> where none is open.</param>
    /// <param name="pageUri">The page's address.</param>
    /// <param name="isAnswer">
    /// Whether an address that opened the app is the page's answer. Any page or app may open it with anything else, which changes
    /// nothing: the page stays, and is waited for.
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task whose result is the whole address that the page led back to, with its answer in the query.</returns>
    /// <exception cref="VpnHood.Core.Common.Exceptions.UiContextNotAvailableException">
    /// <paramref name="uiContext"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The person closed the page, or <paramref name="cancellationToken"/> was canceled.
    /// </exception>
    protected abstract Task<Uri> ShowPage(IUiContext? uiContext, Uri pageUri, Func<Uri, bool> isAnswer,
        CancellationToken cancellationToken);

    /// <summary>
    /// Takes an address that opened the app with no <see cref="ShowPage"/> waiting, as where the system ended the app while the
    /// page was open, and started it anew for the answer. The default has none, for a system that never brings one.
    /// </summary>
    /// <returns>The address, which is given once, or <see langword="null"/>.</returns>
    protected virtual Uri? TakeLateAnswer()
    {
        return null;
    }

    /// <inheritdoc/>
    /// <remarks>The browser keeps its own sign-in at the page, so the next one there is a tap.</remarks>
    /// <exception cref="NotSupportedException">The portal told no page.</exception>
    public async Task<string> SignIn(IUiContext? uiContext, ExternalSignInOptions signInOptions, CancellationToken cancellationToken)
    {
        var flow = OpenIdCodeFlow.Create(signInOptions, CallbackUri);
        var pageUri = await flow.CreatePageUri(signInOptions, deviceAddress: null, cancellationToken).Vhc();

        // until the page is done with: a process that ends meanwhile leaves it for the next
        storage?.Write(FlowFileName, JsonSerializer.Serialize(flow.FlowState));
        try {
            var answer = await ShowPage(uiContext, pageUri, flow.IsAnswer, cancellationToken).Vhc();
            return await flow.Redeem(answer, cancellationToken).Vhc();
        }
        finally {
            // its own alone: where this one was given up, the next may have begun already
            if (FindKeptFlow()?.FlowState.State == flow.FlowState.State)
                AbandonSignIn();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Only the answer to the sign-in that the process before this one began counts, within the half hour it had. It is good
    /// once: where it can't be redeemed, the person begins again, and the page remembers them.
    /// </remarks>
    public async Task<string?> ResumeSignIn(CancellationToken cancellationToken)
    {
        var answer = TakeLateAnswer();
        if (FindKeptFlow() is not { } flow || answer == null)
            return null;

        // whoever opens the app's address with anything else changes nothing
        if (!flow.IsAnswer(answer)) {
            VhLogger.Instance.LogInformation("The browser brought an answer to no sign-in that goes on.");
            return null;
        }

        AbandonSignIn();
        return await flow.Redeem(answer, cancellationToken).Vhc();
    }

    /// <inheritdoc/>
    public void AbandonSignIn()
    {
        storage?.Delete(FlowFileName);
    }

    // The sign-in that is kept, this process's or the one's before it, or null; one that is too old is no good to anybody, and
    // goes.
    private OpenIdCodeFlow? FindKeptFlow()
    {
        if (storage?.TryReadJson<OpenIdCodeFlowState>(FlowFileName, logger: VhLogger.Instance) is not { } flowState)
            return null;

        var flow = new OpenIdCodeFlow(flowState);
        if (!flow.IsOver)
            return flow;

        AbandonSignIn();
        return null;
    }

    /// <inheritdoc/>
    /// <remarks>It does nothing: the sign-in at the page is the browser's own, and the portal's session revoke is the sign-out.</remarks>
    public Task SignOut(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public virtual void Dispose()
    {
    }
}
