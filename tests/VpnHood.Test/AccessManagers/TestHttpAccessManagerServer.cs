using System.Net;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.WebHost.Helpers;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Server.Access;
using VpnHood.Core.Server.Access.Managers;
using VpnHood.Core.Server.Access.Messaging;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Core.Tunneling;
using WatsonWebserver.Core;
using WatsonWebserver.Lite;
using HttpMethod = WatsonWebserver.Core.HttpMethod;

namespace VpnHood.Test.AccessManagers;

public class TestHttpAccessManagerServer : IDisposable
{
    private WebserverLite _webServer;
    private readonly bool _autoDisposeBaseAccessManager;

    public TestHttpAccessManagerServer(IAccessManager baseAccessManager,
        bool autoDisposeBaseAccessManager = true)
    {
        BaseAccessManager = baseAccessManager;
        _autoDisposeBaseAccessManager = autoDisposeBaseAccessManager;
        _webServer = CreateServer(BaseUri);
    }

    public IAccessManager BaseAccessManager { get; }
    public Uri BaseUri { get; } = new($"http://{TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback)}");
    public HttpStatusCode? HttpExceptionStatusCode { get; set; }

    // The usage routes - a status and a sync - answer with this code once the access manager has applied
    // them: a reply lost on its way back, as when a proxy times out waiting for it.
    public HttpStatusCode? HttpExceptionStatusCodeAfterApply { get; set; }

    // Awaited as a status arrives, before the access manager applies it: a test holds it there, as a slow
    // access manager would.
    public Func<Task>? StatusArrived { get; set; }

    // The same for a sync.
    public Func<Task>? SyncArrived { get; set; }

    // Awaited with a status's reply once the access manager has built it, before it goes back: a test holds the
    // reply there, as a slow way back would.
    public Func<ServerCommand, Task>? StatusApplied { get; set; }

    private WebserverLite CreateServer(Uri url)
    {
        var settings = new WebserverSettings(url.Host, url.Port);
        var server = new WebserverLite(settings, DefaultRoute);

        // Answer every agent route with HttpExceptionStatusCode while it is set: this is how a real
        // access manager reports maintenance (503/403), and it answers instantly. Stopping the listener
        // simulates the other maintenance signal - an unreachable manager - but every call then pays a
        // refused-connection timeout, so tests use it only where that path is what they mean to cover.
        // The route mapper's guard, once the body is read: a reply sent over an unread body ends, on Windows, in a
        // reset that can cut it off, which the server took for a refused key
        server
            .AddRouteMapper(allowAnyOrigin: true, guard: TryAnswerMaintenance)
            .AddController(new ApiController(this));

        return server;
    }

    // true where maintenance answered the request, so no route runs
    private async Task<bool> TryAnswerMaintenance(HttpContextBase ctx)
    {
        if (HttpExceptionStatusCode is not { } statusCode)
            return false;

        ctx.Response.StatusCode = (int)statusCode;
        await ctx.Response.Send(ctx.Token);
        return true;
    }

    private static async Task DefaultRoute(HttpContextBase ctx)
    {
        ctx.Response.StatusCode = (int)HttpStatusCode.NotFound;
        await ctx.Response.Send(ctx.Token);
    }

    public void Start()
    {
        _webServer = CreateServer(BaseUri);
        _webServer.Start();
        VhLogger.Instance.LogInformation(GeneralEventId.Test,
            "TestHttpAccessManagerServer is listening to {BaseUri}", BaseUri);
    }

    public void Stop()
    {
        _webServer.TryStop();
        VhLogger.Instance.LogInformation(GeneralEventId.Test,
            "TestHttpAccessManagerServer has stopped listening to {Uri}", BaseUri);

        // do not call dispose to prevent crash if there are active connections
        // _webServer.Dispose();
    }

    public void Dispose()
    {
        Stop();
        if (_autoDisposeBaseAccessManager)
            BaseAccessManager.Dispose();
    }

    private class ApiController(TestHttpAccessManagerServer httpAccessManagerServer) : ControllerBase
    {
        private IAccessManager AccessManager => httpAccessManagerServer.BaseAccessManager;

        public override void AddRoutes(IRouteMapper mapper)
        {
            const string baseUrl = "/api/tower/";

            mapper.AddStatic(HttpMethod.GET, baseUrl + "sessions", async ctx => {
                var res = await AccessManager.Session_GetAll(ctx.Token);
                await ctx.SendJson(res);
            });

            mapper.AddParam(HttpMethod.GET, baseUrl + "sessions/{sessionId}", async ctx => {
                var sessionId = ctx.GetRouteParameter<ulong>("sessionId");
                var hostEndPoint = ctx.GetQueryParameter<string>("hostEndPoint");
                var clientIpStr = ctx.GetQueryParameter<string?>("clientIp", null);
                var res = await AccessManager.Session_Get(sessionId, IPEndPoint.Parse(hostEndPoint),
                    clientIpStr != null ? IPAddress.Parse(clientIpStr) : null, ctx.Token);
                await ctx.SendJson(res);
            });

            mapper.AddStatic(HttpMethod.POST, baseUrl + "sessions", async ctx => {
                var sessionRequestEx = ctx.ReadJson<SessionRequestEx>();
                var res = await AccessManager.Session_Create(sessionRequestEx, ctx.Token);
                await ctx.SendJson(res);
            });

            mapper.AddParam(HttpMethod.POST, baseUrl + "sessions/{sessionId}/usage", async ctx => {
                var sessionId = ctx.GetRouteParameter<ulong>("sessionId");
                var closeSession = ctx.GetQueryParameter<bool>("closeSession");
                var adData = ctx.GetQueryParameter<string?>("adData", null);
                var traffic = ctx.ReadJson<Traffic>();
                var res = closeSession
                    ? await AccessManager.Session_Close(sessionId, traffic, ctx.Token)
                    : await AccessManager.Session_AddUsage(sessionId, traffic, adData, ctx.Token);
                await ctx.SendJson(res);
            });

            mapper.AddStatic(HttpMethod.POST, baseUrl + "sessions/usages", async ctx => {
                var sessionUsages = ctx.ReadJson<SessionUsage[]>();
                if (httpAccessManagerServer.SyncArrived != null)
                    await httpAccessManagerServer.SyncArrived();

                var res = await AccessManager.Session_AddUsages(sessionUsages, ctx.Token);
                await SendUsageReply(ctx, res);
            });

            mapper.AddStatic(HttpMethod.POST, baseUrl + "status", async ctx => {
                var serverStatus = ctx.ReadJson<ServerStatus>();
                if (httpAccessManagerServer.StatusArrived != null)
                    await httpAccessManagerServer.StatusArrived();

                var res = await AccessManager.Server_UpdateStatus(serverStatus, ctx.Token);
                if (httpAccessManagerServer.StatusApplied != null)
                    await httpAccessManagerServer.StatusApplied(res);

                await SendUsageReply(ctx, res);
            });

            mapper.AddStatic(HttpMethod.POST, baseUrl + "configure", async ctx => {
                var serverInfo = ctx.ReadJson<ServerInfo>();
                var res = await AccessManager.Server_Configure(serverInfo, ctx.Token);
                await ctx.SendJson(res);
            });

            mapper.AddStatic(HttpMethod.GET, baseUrl + "acme/http01_key_authorization", async ctx => {
                var token = ctx.GetQueryParameter<string>("token");
                var res = await AccessManager.Acme_GetHttp01KeyAuthorization(token, ctx.Token);
                await ctx.SendJson(res);
            });
        }

        private async Task SendUsageReply(HttpContextBase ctx, object reply)
        {
            if (httpAccessManagerServer.HttpExceptionStatusCodeAfterApply is { } statusCode) {
                ctx.Response.StatusCode = (int)statusCode;
                await ctx.Response.Send(ctx.Token);
                return;
            }

            await ctx.SendJson(reply);
        }
    }
}