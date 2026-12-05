using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.WebHost.Controllers;
using VpnHood.AppLogic.Api.WebHost.Helpers;
using VpnHood.AppLogic.App.WebHosting;
using VpnHood.Net.Toolkit.Extensions;
using WatsonWebserver.Core;

namespace VpnHood.AppLogic.Api.WebHost;

internal class WebHostAccess(WebHostCreateParams createParams, bool isRemote, WebHostFiles files)
{
    // The pairing: a short token in the QR's address that becomes a cookie on the first hit. Eight
    // characters from an alphabet without 0/O/1/l, since someone may type it from the screen. One per
    // run of the app, like the port: made at the first bind and kept across stop and start, so a phone
    // that paired earlier in this run gets back in without a scan when the screen is opened again (an
    // accidental Back on the TV would otherwise cost a rescan). The screen still decides when anything
    // is reachable at all; only a restart makes a new token, and nothing is persisted, so it never
    // becomes a standing credential for the install.
    private const string PairQueryName = "pair";
    private const string PairCookieName = "vh-pair";
    private const string BearerPrefix = "Bearer ";
    private const string PairAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";
    private const int PairTokenLength = 8;

    // The local listener's token, made at each bind and carried after "#" (LocalApiToken), which an
    // API call sends back as a bearer header; long, since nobody types it.
    private const int LocalTokenBytes = 32;

    // A box with no screen's sign-in (WebHostCreateParams.Password): a form posted here, and the session it gives as an
    // HttpOnly cookie, kept 400 days, the most a browser keeps one: a router's page is opened now and then, and a sign-in
    // each time would be a chore. The password's next change ends it, which the person can make at any time.
    private const string SignInPath = "/sign-in";
    private const string SessionCookieName = "vh-session";
    private const int SessionCookieMaxAge = 400 * 24 * 60 * 60;
    private const int SignInFormMaxLength = 4096; // a password of 128 characters, form-encoded, with room to spare

    private static readonly TimeSpan PresenceWindow = TimeSpan.FromSeconds(5);
    private readonly string _nocache = Environment.TickCount64.ToString();

    // of this host's kind: the pairing, or the local token; written under the listeners' lock as they bind (BindToken),
    // read by a request without it
    private string? _token;

    // Presence, not sessions: a paired page polls every second, so an address seen within the window
    // is a device that is on, and a closed tab ages out. Keyed by address, so two browsers on one
    // phone count once. Fed by every request that passed the pairing.
    private readonly ConcurrentDictionary<IPAddress, DateTime> _clients = new();

    // Whether a caller must carry this host's token: the pairing, or the local token on an API call.
    // The app's rule, not this host's: false is the developer's open door.
    private bool IsTokenRequired => createParams.IsTokenRequired;

    // A box with no screen asks for its password in place of a pairing; the developer's open door asks for neither.
    private RemoteAccessPassword? Password => isRemote && IsTokenRequired ? createParams.Password : null;
    private bool IsPairingRequired => isRemote && IsTokenRequired && createParams.Password == null;

    // Only where a page may legitimately come from somewhere else: a developer's dev server talking to
    // a device. A screen-held pairing keeps the Origin check, since the phone is served that page by
    // this very address.
    public bool AllowAnyOrigin => isRemote && !IsTokenRequired;

    public bool UsesPassword => Password != null;

    public IReadOnlyList<IPAddress> ConnectedDevices {
        get {
            var threshold = DateTime.UtcNow - PresenceWindow;
            foreach (var stale in _clients.Where(x => x.Value < threshold).Select(x => x.Key).ToArray())
                _clients.TryRemove(stale, out _);

            return [.. _clients.Keys];
        }
    }

    // Called under the listeners' lock. A local rebind rotates its token and a TV keeps its pairing.
    public void BindToken()
    {
        _token = isRemote
            ? IsPairingRequired ? _token ?? CreatePairToken() : null
            : CreateLocalToken();
    }

    // A browser caches by URL, so a value of this run rides along on the local address and a page
    // it cached in an earlier run is never served again, and the local token rides after "#". A
    // phone gets the pairing token instead, once, from the QR; a developer's listeners ask for none.
    public Uri BuildUrl(IPAddress address, int port)
    {
        var endPoint = new IPEndPoint(address, port);
        var query = isRemote
            ? IsPairingRequired ? $"?{PairQueryName}={_token}" : ""
            : $"?nocache={_nocache}{LocalApiToken.Fragment(_token ?? throw new InvalidOperationException("The local listener has no token."))}";

        return new Uri($"http://{endPoint}/{query}");
    }

    private static string CreatePairToken()
    {
        return new string(RandomNumberGenerator.GetItems<char>(PairAlphabet, PairTokenLength));
    }

    private static string CreateLocalToken()
    {
        return Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(LocalTokenBytes));
    }

    // Watson's pre-routing hook, on every listener. Two checks stand in front of every request, the
    // app's own page included, because CORS governs READING a reply and not sending one: a page on
    // any site can post to an address it guesses, and without these the routes that take their
    // parameters in the query string (connect, disconnect, the intents that open OS settings) would be
    // obeyed while the browser merely hid the answer.
    //
    // 1. Host must name the address this listener bound to. DNS rebinding walks a real browser here
    //    under a stranger's name, and the page then reads replies as same-origin. "localhost" is
    //    allowed on a loopback listener, since the dev server dials it by that name and no one else
    //    can point that name at this machine.
    // 2. An Origin, when it is there, must be one we allow - which includes the pages this server
    //    itself served. A cross-site request always carries its real Origin, so this is the line
    //    between the app's own UI and any other tab.
    //
    // A loopback call to the API must also carry the local token, which the API's routes check
    // themselves (RefuseWithoutLocalToken), so no path reaches a route without it.
    //
    // A remote request must also carry the pairing, unless a developer holds the port open. The same
    // token, three ways: in the query once, from the QR, which becomes an HttpOnly cookie for a
    // browser; that cookie afterwards; or a bearer header, for a native client that runs no cookie jar
    // and wants no redirect. The cookie is SameSite=Lax, not Strict: the phone arrives by a navigation
    // from a camera or scanner app, and Strict can be withheld on the redirect that follows, which
    // would hand the hint page to someone who just scanned correctly. Lax still withholds the cookie
    // from a cross-site POST or XHR, and the Origin gate above covers the rest. A header cannot be sent
    // cross-site without a preflight this server refuses, so it needs no such care. Only a request that
    // passed all of it counts as presence, so a scanner is never "connected".
    public async Task<bool> OnPreRouting(HttpContextBase ctx, string boundHost)
    {
        var hostHeader = ctx.Request.RetrieveHeaderValue("Host");
        if (!IsExpectedHost(hostHeader, boundHost)) {
            await ctx.SendPlainText("This address is not one the device is listening on.", (int)HttpStatusCode.Forbidden).Vhc();
            return true;
        }

        var origin = ctx.Request.Headers.Get("Origin");
        if (!string.IsNullOrEmpty(origin) && !CorsMiddleware.IsAllowedOrigin(origin, hostHeader, AllowAnyOrigin)) {
            await ctx.SendPlainText("A page on another site cannot use this API.", (int)HttpStatusCode.Forbidden).Vhc();
            return true;
        }

        if (!ctx.IsRemote())
            return false;

        if (Password is { } password) {
            if (await RefuseWithoutPassword(ctx, password).Vhc())
                return true;
        }
        else if (IsTokenRequired) {
            var pairToken = _token;
            if (ctx.Request.QuerystringExists(PairQueryName) && TokenEquals(ctx.Request.RetrieveQueryValue(PairQueryName), pairToken)) {
                ctx.Response.StatusCode = (int)HttpStatusCode.Found;
                ctx.Response.Headers.Add("Set-Cookie", $"{PairCookieName}={pairToken}; Path=/; HttpOnly; SameSite=Lax");
                ctx.Response.Headers.Add("Location", "/");
                await ctx.Response.Send(ctx.Token).Vhc();
                return true;
            }

            if (!TokenEquals(ctx.GetCookie(PairCookieName), pairToken) && !TokenEquals(GetBearerToken(ctx), pairToken)) {
                await ctx.SendPlainText("Scan the code on the TV, or type the full address shown under it.", (int)HttpStatusCode.Unauthorized).Vhc();
                return true;
            }
        }

        if (IPAddress.TryParse(ctx.Request.Source.IpAddress, out var ipAddress))
            _clients[ipAddress] = DateTime.UtcNow;

        return false;
    }

    // A box with no screen (WebHostCreateParams.Password): open until a password is set, then a browser signs in once and
    // keeps its session. The UI's files stay open, as the sign-in page draws the app's logo from them, and they hold
    // nothing of the person's. A call of the page's own is refused, never answered with the sign-in page, which only a
    // navigation shows. True when it answered.
    private async Task<bool> RefuseWithoutPassword(HttpContextBase ctx, RemoteAccessPassword password)
    {
        if (!password.IsSet || password.IsSession(ctx.GetCookie(SessionCookieName)))
            return false;

        // the UI's files, read only, by the path as routing serves them
        var method = ctx.Request.Method;
        if (method is WatsonWebserver.Core.HttpMethod.GET or WatsonWebserver.Core.HttpMethod.HEAD &&
            ctx.Request.Url.Uri.LocalPath.StartsWith("/" + WebHostFiles.AssetsPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var path = ctx.Request.Url.RawWithoutQuery;

        if (method == WatsonWebserver.Core.HttpMethod.POST &&
            path.Equals(SignInPath, StringComparison.OrdinalIgnoreCase)) {
            await SignIn(ctx, password).Vhc();
            return true;
        }

        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) {
            await ctx.SendPlainText("Sign in to this page first.", (int)HttpStatusCode.Unauthorized).Vhc();
            return true;
        }

        await files.SendSignInPage(ctx, isWrongPassword: false).Vhc();
        return true;
    }

    // The sign-in form's post: a right password gets the session and a 303 to the page, which the browser follows with a
    // GET, so a reload never posts the password again; a wrong one gets the page again, saying so.
    private async Task SignIn(HttpContextBase ctx, RemoteAccessPassword password)
    {
        var form = ctx.Request.ContentLength is > 0 and <= SignInFormMaxLength ? ctx.Request.DataAsString : "";
        var session = await password.SignIn(ReadFormValue(form, "password") ?? "", ctx.Token).Vhc();
        if (session == null) {
            await files.SendSignInPage(ctx, isWrongPassword: true).Vhc();
            return;
        }

        ctx.Response.StatusCode = (int)HttpStatusCode.SeeOther;
        ctx.Response.Headers.Add("Set-Cookie",
            $"{SessionCookieName}={session}; Path=/; Max-Age={SessionCookieMaxAge}; HttpOnly; SameSite=Lax");
        ctx.Response.Headers.Add("Location", "/");
        await ctx.Response.Send(ctx.Token).Vhc();
    }

    // A field of the form a browser posted, application/x-www-form-urlencoded, or null where it has none
    private static string? ReadFormValue(string form, string name)
    {
        foreach (var pair in form.Split('&')) {
            var separator = pair.IndexOf('=');
            var key = separator < 0 ? pair : pair[..separator];
            if (Uri.UnescapeDataString(key.Replace('+', ' ')) == name)
                return separator < 0 ? "" : Uri.UnescapeDataString(pair[(separator + 1)..].Replace('+', ' '));
        }

        return null;
    }

    // The API routes' guard (ApiRouteMapper): a loopback call carries the local token as a bearer
    // header, never as a cookie, which ignores ports - any local user listening on another loopback
    // port could be sent one. The promotion image needs none: the app downloads it from its server, and
    // it holds nothing secret. A remote call passed its pairing in OnPreRouting. True when it refused.
    public async Task<bool> RefuseWithoutLocalToken(HttpContextBase ctx)
    {
        if (ctx.IsRemote() || !IsTokenRequired || TokenEquals(GetBearerToken(ctx), _token) ||
            ctx.Request.Url.RawWithoutQuery.Equals(AppController.PromotionImagePath, StringComparison.OrdinalIgnoreCase))
            return false;

        await ctx.SendPlainText("The API needs the app's token, sent as a bearer header.",
            (int)HttpStatusCode.Unauthorized).Vhc();
        return true;
    }

    // The name the browser asked for, which is the Host header and nothing else: Watson's own
    // destination fields describe the listener, so they would agree with themselves whatever the
    // browser believed.
    private static bool IsExpectedHost(string? hostHeader, string boundHost)
    {
        var hostname = StripPort(hostHeader);
        if (hostname == null)
            return false;

        if (string.Equals(hostname, boundHost, StringComparison.OrdinalIgnoreCase))
            return true;

        // A loopback listener answers to its name too: the dev server's VITE_API_BASE_URL says
        // localhost, and that name reaches no one else's machine.
        return string.Equals(hostname, "localhost", StringComparison.OrdinalIgnoreCase) &&
               IPAddress.TryParse(boundHost, out var address) && IPAddress.IsLoopback(address);
    }

    private static string? StripPort(string? hostHeader)
    {
        if (string.IsNullOrEmpty(hostHeader))
            return null;

        // IPv6 arrives bracketed, "[::1]:9090", so the port is the colon after the bracket
        var closingBracket = hostHeader.LastIndexOf(']');
        var portSeparator = hostHeader.LastIndexOf(':');
        var hostname = portSeparator > 0 && portSeparator > closingBracket ? hostHeader[..portSeparator] : hostHeader;
        return hostname.Length > 1 && hostname[0] == '[' && hostname[^1] == ']' ? hostname[1..^1] : hostname;
    }

    private static string? GetBearerToken(HttpContextBase ctx)
    {
        var authorization = ctx.Request.Headers.Get("Authorization");
        return authorization != null && authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase)
            ? authorization[BearerPrefix.Length..].Trim()
            : null;
    }

    private static bool TokenEquals(string? presented, string? expected)
    {
        return presented != null && expected != null &&
               CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(presented), System.Text.Encoding.UTF8.GetBytes(expected));
    }
}
