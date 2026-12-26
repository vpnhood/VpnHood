using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;

namespace VpnHood.AppLogic.Test.Providers;

/// <summary>
/// An OpenID Connect issuer on a loopback HttpListener, at a path of its host, as a portal's sign-in beside its shop: its
/// discovery document and its token endpoint, which holds the app to PKCE as a real one does. Its page is
/// <see cref="TestWebAuthenticationProvider"/>'s to answer.
/// </summary>
public sealed class TestOpenIdIssuer : IDisposable
{
    private readonly HttpListener _listener;
    private readonly Dictionary<string, string> _challenges = [];

    /// <summary>What a code was made for, by the code.</summary>
    private readonly Dictionary<string, string> _nonces = [];

    public string Issuer { get; }

    /// <summary>The issuer its discovery document names, where that is another than its own.</summary>
    public string? OtherIssuer { get; set; }

    /// <summary>The page that its discovery document names, where that is another than its own.</summary>
    public string? OtherPage { get; set; }

    /// <summary>The token endpoint that its discovery document names, where that is another than its own.</summary>
    public string? OtherTokenEndpoint { get; set; }

    /// <summary>The nonce its next ID token has, where that is another than the request's.</summary>
    public string? OtherNonce { get; set; }

    /// <summary>What was asked of the token endpoint, the last time.</summary>
    public IReadOnlyDictionary<string, string> LastTokenRequest { get; private set; } = new Dictionary<string, string>();

    public TestOpenIdIssuer()
    {
        (_listener, var endPoint) = TestPortalServer.StartListener();
        Issuer = $"http://{endPoint}/signin";
        _ = AcceptLoop();
    }

    /// <summary>The page's yes: a code for what the app asked.</summary>
    public string CreateCode(Uri pageUri)
    {
        var parameters = HttpUtility.ParseQueryString(pageUri.Query);
        Assert.AreEqual($"{Issuer}/connect/authorize", pageUri.GetLeftPart(UriPartial.Path));
        Assert.AreEqual("code", parameters["response_type"]);
        Assert.AreEqual("S256", parameters["code_challenge_method"]);
        var code = Guid.NewGuid().ToString("N");
        _challenges[code] = parameters["code_challenge"] ?? "";
        _nonces[code] = parameters["nonce"] ?? "";
        return code;
    }

    public static string ReadNonce(string idToken)
    {
        using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(idToken.Split('.')[1]));
        return document.RootElement.GetProperty("nonce").GetString() ?? "";
    }

    private async Task AcceptLoop()
    {
        while (true) {
            try {
                var context = await _listener.GetContextAsync();
                var (statusCode, answer) = await Answer(context.Request);
                context.Response.StatusCode = statusCode;
                context.Response.ContentType = "application/json";
                await context.Response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(answer));
                context.Response.Close();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) {
                return; // the test is over
            }
        }
    }

    private async Task<(int StatusCode, object Answer)> Answer(HttpListenerRequest request)
    {
        switch (request.Url?.AbsolutePath) {
            case "/signin/.well-known/openid-configuration":
                return (200, new Dictionary<string, string> {
                    ["issuer"] = OtherIssuer ?? Issuer,
                    ["authorization_endpoint"] = OtherPage ?? $"{Issuer}/connect/authorize",
                    ["token_endpoint"] = OtherTokenEndpoint ?? $"{Issuer}/connect/token"
                });

            case "/signin/connect/token":
                var form = HttpUtility.ParseQueryString(await new StreamReader(request.InputStream).ReadToEndAsync());
                LastTokenRequest = form.AllKeys.OfType<string>().ToDictionary(x => x, x => form[x] ?? "");
                var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"] ?? "")));
                if (!_challenges.Remove(form["code"] ?? "", out var askedChallenge) || askedChallenge != challenge)
                    return (400, new Dictionary<string, string> { ["error"] = "invalid_grant" });

                var claims = new Dictionary<string, string> { ["iss"] = Issuer, ["nonce"] = OtherNonce ?? _nonces[form["code"] ?? ""] };
                return (200, new Dictionary<string, string> { ["id_token"] = $"e30.{Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims))}.sig" });

            default:
                return (404, new Dictionary<string, string>());
        }
    }

    public void Dispose()
    {
        _listener.Close();
    }
}
