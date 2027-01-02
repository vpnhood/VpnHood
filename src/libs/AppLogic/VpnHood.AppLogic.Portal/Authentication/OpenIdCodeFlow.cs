using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.Portal.Authentication;

/// <summary>
/// One sign-in at an OpenID Connect issuer, by the authorization code flow with PKCE, for an app, which can keep no
/// secret: the address of the issuer's page, what the page answers, and the ID token that the answer is good for.
/// </summary>
/// <remarks>
/// Another app may claim this one's callback address, so what comes back proves nothing by itself: the code is worth
/// nothing without the verifier that never left the app, and an answer to no question of this sign-in's is refused.
/// </remarks>
internal sealed class OpenIdCodeFlow(OpenIdCodeFlowState flowState)
{
    private const string DiscoveryPath = ".well-known/openid-configuration";

    // It keeps nothing of an issuer, and takes a code nowhere but where the issuer said.
    private static readonly HttpClient HttpClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    /// <summary>
    /// How long a person has on the page: a new one makes an account there, and waits for the mail with its code.
    /// </summary>
    public static TimeSpan Timeout { get; } = TimeSpan.FromMinutes(30);

    /// <summary>What the app keeps to go on with the sign-in, in this process or in the next one.</summary>
    public OpenIdCodeFlowState FlowState => flowState;

    /// <summary>Whether it began too long ago to be any good; a clock that went back makes no sign-in endless.</summary>
    public bool IsOver => (DateTime.UtcNow - flowState.StartTime).Duration() > Timeout;

    /// <summary>A new sign-in at an issuer, with secrets of its own.</summary>
    public static OpenIdCodeFlow Create(ExternalSignInOptions signInOptions, Uri callbackUri)
    {
        return new OpenIdCodeFlow(new OpenIdCodeFlowState {
            Issuer = signInOptions.Issuer ?? throw new NotSupportedException("The portal's sign-in page has no issuer."),
            ClientId = signInOptions.ClientId ?? throw new NotSupportedException("The portal's sign-in page doesn't know the app."),
            Scope = signInOptions.Scope ?? "openid",
            CallbackUrl = callbackUri.OriginalString,
            Verifier = CreateRandom(),
            State = CreateRandom(),
            Nonce = CreateRandom(),
            StartTime = DateTime.UtcNow
        });
    }

    /// <summary>The page's address, for this sign-in.</summary>
    /// <param name="signInOptions">What the person chose: the page itself, one of its identity providers, or a new account.</param>
    /// <param name="deviceAddress">
    /// Where this device is in its network, as <c>192.168.1.23:51234</c>, for a page in the browser of another one, or
    /// <see langword="null"/>.
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    public async Task<Uri> CreatePageUri(ExternalSignInOptions signInOptions, string? deviceAddress,
        CancellationToken cancellationToken)
    {
        // a device's verifier goes there too (GetDeviceProof)
        if (deviceAddress != null && !flowState.CallbackUrl.StartsWith($"{flowState.Issuer.TrimEnd('/')}/", StringComparison.Ordinal))
            throw new AuthenticationException("The sign-in's address for a device is another issuer's.");

        // both addresses are looked at first: a person never signs in at an issuer whose code could not be redeemed
        var configuration = await GetConfiguration(cancellationToken).Vhc();
        var endpoint = GetEndpoint(configuration, "authorization_endpoint");
        GetEndpoint(configuration, "token_endpoint");

        var parameters = new Dictionary<string, string> {
            ["client_id"] = flowState.ClientId,
            ["redirect_uri"] = flowState.CallbackUrl,
            ["response_type"] = "code",
            ["scope"] = flowState.Scope,
            ["state"] = flowState.State,
            ["nonce"] = flowState.Nonce,
            ["code_challenge"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(flowState.Verifier))),
            ["code_challenge_method"] = "S256"
        };

        // the page is in the app's language, whatever the browser's is; the invariant culture names none
        if (CultureInfo.CurrentUICulture.Name is { Length: > 0 } language)
            parameters["ui_locales"] = language;

        // whose button the person pressed, also where the browser has another account of theirs signed in
        if (signInOptions.ProviderId != AuthProviders.OpenId) {
            parameters["idp_hint"] = signInOptions.ProviderId;
            parameters["prompt"] = "select_account";
        }
        else if (signInOptions.HidesIdentityProviders)
            parameters["idp_hint"] = "none";

        if (signInOptions.IsSignUp)
            parameters["prompt"] = "create";

        if (deviceAddress != null)
            parameters["device"] = deviceAddress;

        // an endpoint may have a query of its own, which stays
        var query = string.Join('&', parameters.Select(x => $"{x.Key}={Uri.EscapeDataString(x.Value)}"));
        return new UriBuilder(endpoint) { Query = endpoint.Query.Length > 1 ? $"{endpoint.Query}&{query}" : query }.Uri;
    }

    /// <summary>
    /// Whether an address that came to the app is this sign-in's, by the word that the page alone was given. Anybody may open
    /// the app's callback address.
    /// </summary>
    public bool IsAnswer(Uri answer)
    {
        var state = HttpUtility.ParseQueryString(answer.Query)["state"];
        return state != null &&
               CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(flowState.State));
    }

    /// <summary>The ID token that the page's answer is good for.</summary>
    public async Task<string> Redeem(Uri answer, CancellationToken cancellationToken)
    {
        var code = ReadCode(answer);
        var configuration = await GetConfiguration(cancellationToken).Vhc();
        var idToken = await Redeem(GetEndpoint(configuration, "token_endpoint"), code, cancellationToken).Vhc();
        ThrowIfOfAnother(idToken);
        return idToken;
    }

    /// <summary>
    /// The ID token of a sign-in in the browser of another device, which brings no answer here: the issuer keeps it for whoever
    /// has the verifier, and takes the sign-in's own state in the place of a code. It keeps none for a person who said no.
    /// </summary>
    public async Task<string> RedeemOnDevice(CancellationToken cancellationToken)
    {
        var configuration = await GetConfiguration(cancellationToken).Vhc();
        var idToken = await Redeem(GetEndpoint(configuration, "token_endpoint"), flowState.State, cancellationToken).Vhc();
        ThrowIfOfAnother(idToken);
        return idToken;
    }

    /// <summary>
    /// What a browser on another device goes on with at the page, for the challenge that it brought here: that it is at this device,
    /// which alone has the verifier.
    /// </summary>
    public async Task<string> GetDeviceProof(string challenge, CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string> {
            ["challenge"] = challenge,
            ["code_verifier"] = flowState.Verifier
        });

        using var response = await HttpClient
            .PostAsync(CreateSecureUri($"{flowState.CallbackUrl}/proof"), content, cancellationToken).Vhc();

        if (!response.IsSuccessStatusCode)
            throw new AuthenticationException($"The browser could not go on with the sign-in. StatusCode: {(int)response.StatusCode}");

        var answer = await ReadJson(response, cancellationToken).Vhc();
        return answer.GetProperty("device_proof").GetString() ?? throw new AuthenticationException("The sign-in's page gave no proof.");
    }

    private async Task<JsonElement> GetConfiguration(CancellationToken cancellationToken)
    {
        var uri = CreateSecureUri($"{flowState.Issuer.TrimEnd('/')}/{DiscoveryPath}");
        using var response = await HttpClient.GetAsync(uri, cancellationToken).Vhc();
        response.EnsureSuccessStatusCode();
        var configuration = await ReadJson(response, cancellationToken).Vhc();
        return configuration.GetProperty("issuer").GetString() == flowState.Issuer
            ? configuration
            : throw new AuthenticationException("The sign-in's address is another issuer's.");
    }

    private static Uri GetEndpoint(JsonElement configuration, string name)
    {
        return CreateSecureUri(configuration.GetProperty(name).GetString());
    }

    // The issuer's address, or one that its configuration names: the person signs in there, so over https alone, but on a
    // developer's own machine.
    private static Uri CreateSecureUri(string? address)
    {
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            ? uri
            : throw new AuthenticationException("The sign-in's address is not https.");
    }

    private string ReadCode(Uri answer)
    {
        var parameters = HttpUtility.ParseQueryString(answer.Query);
        if (!IsAnswer(answer) || (parameters["iss"] is { } issuer && issuer != flowState.Issuer))
            throw new AuthenticationException("The browser brought the answer of another sign-in.");

        return parameters["error"] switch {
            null => parameters["code"] ?? throw new AuthenticationException("The sign-in's answer has no code."),
            "access_denied" => throw new UserCanceledException("The person did not let the app know their account."),
            var error => throw new AuthenticationException($"The sign-in was refused: {error}.")
        };
    }

    private async Task<string> Redeem(Uri endpoint, string code, CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string> {
            ["grant_type"] = "authorization_code",
            ["client_id"] = flowState.ClientId,
            ["redirect_uri"] = flowState.CallbackUrl,
            ["code"] = code,
            ["code_verifier"] = flowState.Verifier
        });

        using var response = await HttpClient.PostAsync(endpoint, content, cancellationToken).Vhc();
        if (code == flowState.State && await IsNothingThere(response, cancellationToken).Vhc())
            throw new UserCanceledException("The person did not let the app know their account.");

        if (!response.IsSuccessStatusCode)
            throw new AuthenticationException($"The sign-in could not be completed. StatusCode: {(int)response.StatusCode}");

        var answer = await ReadJson(response, cancellationToken).Vhc();
        return answer.GetProperty("id_token").GetString() ?? throw new AuthenticationException("The sign-in gave no ID token.");
    }

    // what the issuer says to a device whose person said no, and else only to one that comes too late
    private static async Task<bool> IsNothingThere(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        return response.StatusCode == HttpStatusCode.BadRequest &&
               response.Content.Headers.ContentType?.MediaType == "application/json" &&
               (await ReadJson(response, cancellationToken).Vhc()).TryGetProperty("error", out var error) &&
               error.GetString() == "invalid_grant";
    }

    // Its signature and its times are the portal's to check, which has the issuer's keys and a clock that is right. That it
    // is the answer to this very sign-in only the app knows.
    private void ThrowIfOfAnother(string idToken)
    {
        if (idToken.Split('.') is not [_, var payload, _])
            throw new AuthenticationException("The sign-in's ID token can't be read.");

        using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(payload));
        if (document.RootElement.GetProperty("iss").GetString() != flowState.Issuer ||
            !document.RootElement.TryGetProperty("nonce", out var nonce) || nonce.GetString() != flowState.Nonce)
            throw new AuthenticationException("The ID token is of another sign-in.");
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).Vhc();
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).Vhc();
        return document.RootElement.Clone();
    }

    private static string CreateRandom()
    {
        return Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
    }
}
