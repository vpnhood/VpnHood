using System.Net;
using System.Text;
using System.Text.Json;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.Test.Providers;

/// <summary>
/// A scripted Portal REST API on a loopback HttpListener: answers each route
/// ("POST /billing/purchases") from a response script and records every request
/// (method, path, body, auth headers) so tests assert the real HTTP surface,
/// not internals. Failures are RFC 9457 problem+json, as the portal sends them.
/// </summary>
public sealed class TestPortalServer : IDisposable
{
    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly Dictionary<string, Queue<Script>> _scripts = [];

    public Uri BaseUrl { get; }
    public List<RecordedRequest> Requests { get; } = [];

    /// <summary>
    /// Called as each request is recorded, before it is answered, as a test's moment between two calls of a client; it
    /// must not call the portal, which answers one request at a time.
    /// </summary>
    public Action<RecordedRequest>? RequestRecorded { get; set; }

    /// <summary>The marker for a 204 answer (DELETE /auth/sessions/current).</summary>
    public static readonly object NoContent = new();

    /// <summary>
    /// The real portal's anonymous resources — everything else 401s without a bearer, exactly as
    /// api.php does. Enforced, not just recorded: without this, a client that hits a protected
    /// route with the wrong HttpClient still gets its scripted answer, and the suite asserts a
    /// contract the real server does not honour.
    /// </summary>
    private static readonly HashSet<string> AnonymousRoutes = [
        "GET /system/status",
        "GET /openapi.json",
        "POST /auth/sessions",
        "POST /auth/restore-credentials/assertion-options",
        "GET /auth/password-reset",
        "GET /auth/providers",
        "GET /billing/products",
        "GET /billing/plans" // a session, where one comes, prices the plans in its client's currency
    ];

    public sealed class RecordedRequest
    {
        /// <summary>"POST /billing/purchases" — method and path, as the routing table names it.</summary>
        public required string Route { get; init; }
        public required string Path { get; init; }
        public string? Query { get; init; }
        public JsonElement Body { get; init; }
        public string? Authorization { get; init; }
        public string? PortalToken { get; init; }
        public string? AcceptLanguage { get; init; }
    }

    public sealed class ErrorScript
    {
        public required string Code { get; init; }
        public required string Detail { get; init; }
        public int StatusCode { get; init; } = 400;
    }

    private sealed class Script
    {
        public required object Value { get; init; }
        public int StatusCode { get; init; }
        public TimeSpan Delay { get; init; }
    }

    public TestPortalServer()
    {
        (_listener, var endPoint) = StartListener();
        BaseUrl = new Uri($"http://{endPoint}/api.php");
        _ = AcceptLoop();
    }

    // A free port is released before the listener takes it, and in a full run another test's connection may get it
    // first (HttpListenerException: used by another process), so another port is tried.
    internal static (HttpListener Listener, IPEndPoint EndPoint) StartListener()
    {
        const int maxAttempts = 10;
        for (var attempt = 1; ; attempt++) {
            var endPoint = VhUtils.GetFreeTcpEndPoint(IPAddress.Loopback);
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://{endPoint}/");
            try {
                listener.Start();
                return (listener, endPoint);
            }
            catch (HttpListenerException) {
                listener.Close();
                if (attempt == maxAttempts)
                    throw;
            }
        }
    }

    /// <summary>
    /// Enqueue the next answer for a route: the resource itself, an ErrorScript,
    /// or NoContent. statusCode 0 lets the route decide (POST creates → 201). delay: the time the answer takes, as a
    /// slow portal's; the portal answers one request at a time, so the next waits for it too.
    /// </summary>
    public void Enqueue(string route, object dataOrError, int statusCode = 0, TimeSpan delay = default)
    {
        if (!_scripts.TryGetValue(route, out var queue)) {
            queue = new Queue<Script>();
            _scripts[route] = queue;
        }
        queue.Enqueue(new Script { Value = dataOrError, StatusCode = statusCode, Delay = delay });
    }

    private async Task AcceptLoop()
    {
        while (!_cancellationTokenSource.IsCancellationRequested) {
            HttpListenerContext context;
            try {
                context = await _listener.GetContextAsync();
            }
            catch (Exception) {
                return; // listener stopped
            }

            try {
                await Handle(context, _cancellationTokenSource.Token);
            }
            catch (Exception) {
                try {
                    context.Response.StatusCode = 500;
                    context.Response.Close();
                }
                catch {
                    // the test is tearing down
                }
            }
        }
    }

    private async Task Handle(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var method = context.Request.HttpMethod.ToUpperInvariant();

        // the base url is the endpoint script itself, so the resource is whatever
        // follows it — the same PATH_INFO shape the real portal routes on
        var path = context.Request.Url?.AbsolutePath ?? "";
        if (path.StartsWith("/api.php", StringComparison.Ordinal))
            path = path["/api.php".Length..];

        // The version segment is required, not optional: dropping it would send every call to a
        // resource the portal does not serve. Asserted here and then removed, so the enqueued
        // routes below read as resources instead of repeating the version on every line.
        const string versionPrefix = "/v1";
        if (!path.StartsWith(versionPrefix + "/", StringComparison.Ordinal))
            throw new InvalidOperationException($"The client called {path} without the {versionPrefix} segment.");
        path = path[versionPrefix.Length..];

        var route = $"{method} {path}";

        var bodyText = await new StreamReader(context.Request.InputStream, Encoding.UTF8)
            .ReadToEndAsync(cancellationToken);
        var recordedRequest = new RecordedRequest {
            Route = route,
            Path = path,
            Query = context.Request.Url?.Query,
            Body = string.IsNullOrEmpty(bodyText) ? default : JsonSerializer.Deserialize<JsonElement>(bodyText),
            Authorization = context.Request.Headers["Authorization"],
            PortalToken = context.Request.Headers["X-Portal-Token"],
            AcceptLanguage = context.Request.Headers["Accept-Language"]
        };

        lock (Requests)
            Requests.Add(recordedRequest);

        RequestRecorded?.Invoke(recordedRequest);

        // a protected route without a bearer never reaches its script — the real server rejects
        // before routing, and the enqueued answer must stay queued for the properly-auth'd retry
        if (!AnonymousRoutes.Contains(route) &&
            string.IsNullOrEmpty(context.Request.Headers["Authorization"])) {
            await WriteResponse(context, 401, Problem(401, "unauthorized", "Unauthorized."), isProblem: true,
                cancellationToken);
            return;
        }

        Script? script = null;
        if (_scripts.TryGetValue(route, out var queue) && queue.Count > 0)
            script = queue.Dequeue();

        if (script is { Delay: var delay } && delay > TimeSpan.Zero)
            await Task.Delay(delay, cancellationToken);

        var (statusCode, payload, isProblem) = script switch {
            // as WHMCS, unless a test says otherwise: a portal that has no such call
            null when route == "GET /auth/providers" => (404, Problem(404, "not_found", "No such resource."), true),
            null => (500, Problem(500, "internal_error", $"No scripted response for route: {route}"), true),
            { Value: ErrorScript error } => (error.StatusCode,
                Problem(error.StatusCode, error.Code, error.Detail), true),
            { Value: var value } when ReferenceEquals(value, NoContent) => (204, null, false),
            { Value: var value } => (script.StatusCode != 0 ? script.StatusCode : method == "POST" ? 201 : 200,
                (object?)value, false)
        };

        await WriteResponse(context, statusCode, payload, isProblem, cancellationToken);
    }

    private static async Task WriteResponse(HttpListenerContext context, int statusCode, object? payload,
        bool isProblem, CancellationToken cancellationToken)
    {
        context.Response.StatusCode = statusCode;
        if (payload == null) {
            context.Response.Close();
            return;
        }

        var responseBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        context.Response.ContentType = isProblem ? "application/problem+json" : "application/json";
        await context.Response.OutputStream.WriteAsync(responseBytes, cancellationToken);
        context.Response.Close();
    }

    private static object Problem(int statusCode, string code, string detail)
    {
        return new {
            type = $"https://docs.vpnhood.com/portal-api/errors/{code}",
            title = code,
            status = statusCode,
            code,
            detail
        };
    }

    public void Dispose()
    {
        _cancellationTokenSource.Cancel();
        _listener.Stop();
        _listener.Close();
        _cancellationTokenSource.Dispose();
    }
}
