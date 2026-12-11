using System.Net;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.Api.WebHost.Helpers;
using VpnHood.AppLogic.Api.WebHost.Listeners;
using VpnHood.AppLogic.App.WebHosting;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using WatsonWebserver.Core;
using WatsonWebserver.Lite;

namespace VpnHood.AppLogic.Api.WebHost;

// The local and remote listeners serve the same UI and API.
// Plain HTTP: no trusted certificate names a LAN address, a self-signed one teaches people to click
// through warnings, and public names resolving to private addresses (Plex's way) need DNS and renewals.
internal class VpnHoodAppWebHost : IAppWebHost, IWebServerFactory
{
    private readonly WebHostCreateParams _createParams;
    private readonly WebHostAccess _access;
    private readonly WebHostFiles _files;
    private readonly WebHostListeners _listeners;

    // Up for the life of the process whether or not anything asked, and refusing to stop because
    // nothing holds it that could let go. The app decides which host gets it, and this one obeys.
    public bool IsAlwaysOn => _createParams.IsAlwaysOn;
    public bool IsActive => _listeners.IsActive;
    public IReadOnlyList<Uri> Urls => _listeners.Urls;
    public IReadOnlyList<IPAddress> ConnectedDevices => _access.ConnectedDevices;
    internal IReadOnlyList<WebServerListener> BoundListeners => _listeners.BoundListeners;
    public event EventHandler? Restarted;

    internal VpnHoodAppWebHost(WebHostCreateParams createParams, bool isRemote, ILanAddressSource lanSource,
        TimeSpan watchdogInterval)
    {
        _createParams = createParams;
        _files = new WebHostFiles(createParams);
        _access = new WebHostAccess(createParams, isRemote, _files);

        // One lock for the listeners' life and their bindings, so a start, a bind, a close and a Stop have one order.
        // It also guards the access's token, which a bind writes; a request reads the token without it, replaced whole.
        var hostLock = new Lock();
        _listeners = new WebHostListeners(hostLock, isRemote, createParams.IsAlwaysOn, watchdogInterval, _files,
            new WebHostAddresses(isRemote, _access, lanSource),
            new WebHostBindings(hostLock, createParams, isRemote, _access, this));

        _listeners.Restarted += (_, _) => Restarted?.Invoke(this, EventArgs.Empty);

        AppUiContext.OnResumed += AppUiContextOnResumed;
        if (isRemote)
            AppUiContext.OnChanged += AppUiContextOnChanged;
    }

    // One real connect per listener on every resume, off the UI thread: iOS suspends the process and
    // can close a socket meanwhile.
    private void AppUiContextOnResumed(object? sender, EventArgs e)
    {
        Task.Run(async () => {
            try {
                await _listeners.CheckOnResume(CancellationToken.None).Vhc();
            }
            catch (Exception ex) {
                VhLogger.Instance.LogError(ex, "The web host's resume check failed.");
            }
        });
    }

    // The activity or window that owned the pairing screen is gone, so the screen is too. Remote only:
    // the local host outlives every UI context, since the next one loads from it.
    private void AppUiContextOnChanged(object? sender, EventArgs e)
    {
        if (AppUiContext.Context == null)
            _listeners.Stop();
    }

    public Task<Uri> EnsureStarted(CancellationToken cancellationToken)
    {
        return _listeners.EnsureStarted(cancellationToken);
    }

    // A remote caller stopping this is cutting its own line, and that is deliberate: it is the "unpair
    // this device" button, and the phone finding the connection gone is the confirmation. A stopped
    // host is not revived by a poll - the caller checks IsActive first - only by an explicit start.
    public Task Stop(CancellationToken cancellationToken)
    {
        _ = cancellationToken; // dropping listeners is synchronous and cannot be abandoned half-way
        _listeners.Stop();
        return Task.CompletedTask;
    }

    internal void Rebind() => _listeners.Rebind();
    internal Task WatchdogTick(CancellationToken cancellationToken) => _listeners.WatchdogTick(cancellationToken);

    internal static IReadOnlyList<IPAddress> NonPublicAddresses(IReadOnlyList<IPAddress> addresses)
    {
        return WebHostAddresses.NonPublicAddresses(addresses);
    }

    WebserverLite IWebServerFactory.CreateWebServer(string host, int port)
    {
        var settings = new WebserverSettings(host, port);

        // Watson adds "Access-Control-Allow-Origin: *" and friends to every response that did not set
        // them itself. CorsMiddleware decides per origin, and "no header" is one of its answers.
        foreach (var header in new[] { "Access-Control-Allow-Origin", "Access-Control-Allow-Methods", "Access-Control-Allow-Headers" })
            settings.Headers.DefaultHeaders.Remove(header);

        var server = new WebserverLite(settings, DefaultRoute);
        server.Routes.PreRouting = ctx => _access.OnPreRouting(ctx, host);

        // Every path of the contract, through its controller - CORS is handled centrally in the route mapper
        server
            .AddRouteMapper(_access.AllowAnyOrigin, _access.RefuseWithoutLocalToken)
            .AddApi(_createParams.Api);

        return server;
    }

    private async Task DefaultRoute(HttpContextBase context)
    {
        // Add CORS centrally for default route
        CorsMiddleware.AddCors(context, _access.AllowAnyOrigin);

        if (context.Request.Url.RawWithoutQuery.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) {
            context.Response.StatusCode = (int)HttpStatusCode.NotFound;
            await context.Response.Send(context.Token).Vhc();
            return;
        }

        await _files.Serve(context).Vhc();
    }

    public void Dispose()
    {
        AppUiContext.OnResumed -= AppUiContextOnResumed;
        AppUiContext.OnChanged -= AppUiContextOnChanged;
        _listeners.Dispose();
    }
}
