using System.Net;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.WebHost.Controllers;
using VpnHood.AppLogic.Api.WebHost.Controllers.Starlink;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using WatsonWebserver.Core;
using WatsonWebserver.Lite;
using HttpMethod = WatsonWebserver.Core.HttpMethod;

namespace VpnHood.AppLogic.Api.WebHost.Helpers;

// guard: run before every route but a preflight, and true when it answered the request itself (the
// local token's check, VpnHoodAppWebHost). A preflight carries no credentials, and answers nothing.
internal class ApiRouteMapper(WebserverLite server, bool allowAnyOrigin, Func<HttpContextBase, Task<bool>>? guard = null)
    : IRouteMapper
{
    private Task Options(HttpContextBase ctx)
    {
        CorsMiddleware.AddCors(ctx, allowAnyOrigin);
        ctx.Response.StatusCode = (int)HttpStatusCode.OK;
        return ctx.Response.Send(ctx.Token);
    }

    public void AddStatic(HttpMethod method, string path, Func<HttpContextBase, Task> handler)
    {
        server.Routes.PreAuthentication.Static.Add(method, path, async ctx => {
            try {
                // Add CORS to all requests centrally
                CorsMiddleware.AddCors(ctx, allowAnyOrigin);
                DrainBody(ctx);
                if (guard == null || !await guard(ctx).Vhc())
                    await handler(ctx).Vhc();
            }
            catch (Exception) when (ctx.Token.IsCancellationRequested) {
                // the request is gone: no answer to send, an error's neither
            }
            catch (Exception ex) {
                await HandleException(ctx, ex).Vhc();
            }
        });

        // Ensure preflight requests succeed for static routes
        server.Routes.PreAuthentication.Static.Add(HttpMethod.OPTIONS, path, Options);
    }

    public void AddParam(HttpMethod method, string path, Func<HttpContextBase, Task> handler)
    {
        server.Routes.PreAuthentication.Parameter.Add(method, path, async ctx => {
            try {
                // Add CORS to all requests centrally
                CorsMiddleware.AddCors(ctx, allowAnyOrigin);
                DrainBody(ctx);
                if (guard == null || !await guard(ctx).Vhc())
                    await handler(ctx).Vhc();
            }
            catch (Exception) when (ctx.Token.IsCancellationRequested) {
                // the request is gone: no answer to send, an error's neither
            }
            catch (Exception ex) {
                await HandleException(ctx, ex).Vhc();
            }
        });
        server.Routes.PreAuthentication.Parameter.Add(HttpMethod.OPTIONS, path, Options);
    }

    // The whole body, read before the route runs, whether or not it wants one (Watson keeps it for
    // ReadJson). A reply sent over a request body nobody read ends, on Windows, in a reset rather than
    // a close, which can cut the reply off at the caller: a POST whose route takes no body - a
    // restore - and answers with one.
    private static void DrainBody(HttpContextBase ctx)
    {
        _ = ctx.Request.DataAsBytes;
    }

    private static async Task HandleException(HttpContextBase context, Exception ex)
    {
        // Log the exception
        VhLogger.Instance.LogError(ex, "Unhandled exception occurred while processing API request.");

        // CORS is already added in the wrapper, no need to add it again

        // set correct https status code depends on exception
        var statusCode = HttpStatusCode.InternalServerError;
        if (NotExistsException.Is(ex)) statusCode = HttpStatusCode.NotFound;
        else if (AlreadyExistsException.Is(ex)) statusCode = HttpStatusCode.Conflict;
        else if (ex is ArgumentException or InvalidOperationException) statusCode = HttpStatusCode.BadRequest;
        else if (ex is UnauthorizedAccessException) statusCode = HttpStatusCode.Forbidden;
        else if (ex is HttpRequestException { StatusCode: not null } requestException)
            statusCode = requestException.StatusCode.Value;

        // Default to 500 for other exceptions
        var apiError = ex.ToApiError();
        apiError.Data.TryAdd("HttpStatusCode", statusCode.ToString());
        try {
            await context.SendJson(apiError, (int)statusCode).Vhc();
        }
        catch (Exception) when (context.Token.IsCancellationRequested) {
            // the request went during the error's own reply
        }
    }

    public ApiRouteMapper AddController(ControllerBase controller)
    {
        controller.AddRoutes(this);
        return this;
    }

    // The whole API on this transport: one controller per facet, each holding the contract
    // interface it serves. The API itself knows none of this - it is the same object a UI in the
    // app's own process calls directly.
    public ApiRouteMapper AddApi(VpnHoodApi api)
    {
        return AddController(new AppController(api.App))
            .AddController(new VpnProfileController(api.VpnProfiles))
            .AddController(new AccountController(api.Account))
            .AddController(new BillingController(api.Billing))
            .AddController(new IntentsController(api.Intents))
            .AddController(new ProxyEndPointController(api.ProxyEndPoints))
            .AddController(new StarlinkController(api.Starlink));
    }
}