using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.App.WebHosting;
using VpnHood.Net.Toolkit.Assets;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Graphics;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using WatsonWebserver.Core;

namespace VpnHood.AppLogic.Api.WebHost;

internal class WebHostFiles(WebHostCreateParams createParams)
{
    // Where the UI's files are served, by name, out of the same provider the app's own UI reads.
    internal const string AssetsPrefix = "assets/";

    // The page's loading screen where the theme names no colours: the page's own dark look.
    private const string DefaultBackgroundColor = "#1b1e3a";
    private const string DefaultBarColor = "#ffffff";

    // A file whose name carries a hash of its content: Vite's "name-<8>.ext", the .NET browser build's
    // "name.<10>.ext" (dotnet.native.<hash>.wasm). index.html, main.js and dotnet.js keep their names.
    private static readonly Regex FingerprintRegex = new(@"(-[a-z0-9_-]{8}|\.[a-z0-9]{10})\.[a-z0-9]+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private string? _indexHtml;
    private bool _isIndexHtmlMissing;

    // The sign-in page as made, by its language and whether it says the password was wrong: made again only for a
    // language not seen yet, so a flood of requests reads no files.
    private readonly ConcurrentDictionary<string, string> _signInPages = new();

    // The page a browser that has not signed in gets, in the app's language and look, as index.html is given its name,
    // logo and colours; 401, as it answers a request that lacked the session
    public async Task SendSignInPage(HttpContextBase ctx, bool isWrongPassword)
    {
        var culture = CultureInfo.GetCultureInfo((await createParams.Api.App.GetState(ctx.Token).Vhc()).CurrentUiCultureInfo.Code);
        var key = $"{culture.Name}|{isWrongPassword}";
        var html = _signInPages.TryGetValue(key, out var made)
            ? made
            : _signInPages.GetOrAdd(key, await CreateSignInPage(culture, isWrongPassword, ctx.Token).Vhc());

        ctx.Response.StatusCode = (int)HttpStatusCode.Unauthorized;
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        await ctx.Response.Send(html, ctx.Token).Vhc();
    }

    private async Task<string> CreateSignInPage(CultureInfo culture, bool isWrongPassword,
        CancellationToken cancellationToken)
    {
        using var english = await ReadWords("en", cancellationToken).Vhc();
        using var local = await ReadWords(culture.Name, cancellationToken).Vhc() ??
                          await ReadWords(culture.TwoLetterISOLanguageName, cancellationToken).Vhc();
        var (backgroundColor, accentColor) = await ReadThemeColors(cancellationToken).Vhc();
        return SignInPage.Create(new SignInPageWords {
                Description = Word(local, english, "REMOTE_ACCESS_SIGN_IN_DESC"),
                Password = Word(local, english, "PASSWORD"),
                Continue = Word(local, english, "CONTINUE"),
                WrongPassword = Word(local, english, "WRONG_PASSWORD"),
                ForgotPassword = Word(local, english, "REMOTE_ACCESS_FORGOT_PASSWORD")
            },
            appName: createParams.AppName, logoUrl: LogoUrl, backgroundColor: backgroundColor, accentColor: accentColor,
            language: local != null ? culture.Name : "en",
            isRightToLeft: local != null && culture.TextInfo.IsRightToLeft, isWrongPassword: isWrongPassword,
            passwordResetCommand: createParams.PasswordResetCommand);
    }

    // A culture's words, as the UI reads them from its files (locales/<culture>.json), or null where it has none
    private async Task<JsonDocument?> ReadWords(string cultureName, CancellationToken cancellationToken)
    {
        await using var stream = createParams.UiAssetProvider != null
            ? await createParams.UiAssetProvider.TryOpenReadAsync($"locales/{cultureName}.json", cancellationToken).Vhc()
            : null;
        return stream != null
            ? await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).Vhc()
            : null;
    }

    // the culture's word, else English's, as the UI falls back; the key where neither has it
    private static string Word(JsonDocument? local, JsonDocument? english, string key)
    {
        return ReadWord(local, key) ?? ReadWord(english, key) ?? key;
    }

    private static string? ReadWord(JsonDocument? words, string key)
    {
        return words != null && words.RootElement.TryGetProperty(key, out var value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool IsFingerprinted(string localPath)
    {
        return FingerprintRegex.IsMatch(Path.GetFileName(localPath));
    }

    public async Task Serve(HttpContextBase context)
    {
        // LocalPath is unescaped and normalized (no ".."), and a provider takes it as an asset path
        var localPath = context.Request.Url.Uri.LocalPath.TrimStart('/');

        // The UI's files - images, flags, fonts, documents, the words as locales/<culture>.json - by
        // name, out of the same provider the app's own UI reads; a paired phone's page has nothing
        // placed and fetches them from here. A miss is a miss, never the page: the page's own asset
        // provider takes 404 as "no such asset", which is how it asks for a fallback.
        if (localPath.StartsWith(AssetsPrefix, StringComparison.OrdinalIgnoreCase)) {
            await using var asset = createParams.UiAssetProvider != null
                ? await createParams.UiAssetProvider.TryOpenReadAsync(localPath[AssetsPrefix.Length..], context.Token).Vhc()
                : null;
            if (asset == null) {
                context.Response.StatusCode = (int)HttpStatusCode.NotFound;
                await context.Response.Send(context.Token).Vhc();
                return;
            }

            await Send(context, localPath, asset, isFingerprinted: false).Vhc();
            return;
        }

        // index.html by its name is the page the root gets: the file as it lies is the template, which left the
        // app's name, logo and colours unfilled
        if (localPath.Equals("index.html", StringComparison.OrdinalIgnoreCase)) {
            await SendIndexHtml(context).Vhc();
            return;
        }

        // The page's own file, for this device and a paired one alike; any other path is
        // the UI's to route, and gets index.html.
        await using var file = await createParams.WebRoot.TryOpenReadAsync(localPath, context.Token).Vhc();
        if (file != null) {
            await Send(context, localPath, file, IsFingerprinted(localPath)).Vhc();
            return;
        }

        // the page as published holds its files compressed, as name.gz (_publish.ps1)
        await using var compressed = await createParams.WebRoot.TryOpenReadAsync(localPath + ".gz", context.Token).Vhc();
        if (compressed != null) {
            await SendCompressed(context, localPath, compressed, IsFingerprinted(localPath)).Vhc();
            return;
        }

        await SendIndexHtml(context).Vhc();
    }

    private async Task SendIndexHtml(HttpContextBase context)
    {
        // the charset said here too: a page without its own meta would garble a non-ASCII app name
        context.Response.ContentType = "text/html; charset=utf-8";
        // kept once read: a host bound after its start's unpacking failed reads the page here
        _indexHtml ??= await ReadIndexHtml(context.Token).Vhc();
        await context.Response.Send(_indexHtml, context.Token).Vhc();
    }

    private static async Task Send(HttpContextBase context, string name, Stream stream, bool isFingerprinted)
    {
        context.Response.ContentType = MimeTypeUtils.GetContentType(name);
        // A file whose name carries a hash of its content is a version and can be kept for good; any
        // other name is stable across versions and must be asked for again each time.
        context.Response.Headers["Cache-Control"] = isFingerprinted
            ? "public, max-age=31536000, immutable"
            : "no-cache";
        var memoryStream = new MemoryStream();
        await stream.CopyToAsync(memoryStream, context.Token).Vhc();
        await context.Response.Send(memoryStream.ToArray(), context.Token).Vhc();
    }

    // Sent as it lies, with Content-Encoding, to a browser that takes gzip - every one does, where
    // brotli goes only over HTTPS and this host is plain HTTP - and unpacked here for one that does not.
    private static async Task SendCompressed(HttpContextBase context, string name, Stream gzip, bool isFingerprinted)
    {
        context.Response.Headers["Vary"] = "Accept-Encoding";
        if (AcceptsGzip(context.Request)) {
            context.Response.Headers["Content-Encoding"] = "gzip";
            await Send(context, name, gzip, isFingerprinted).Vhc();
            return;
        }

        await using var unpacked = new GZipStream(gzip, CompressionMode.Decompress);
        await Send(context, name, unpacked, isFingerprinted).Vhc();
    }

    // Gzip where the browser takes it at least as gladly as the plain file. Each by its name, else by "*", which speaks
    // for what is not named: "gzip;q=0" refuses gzip, which the name alone took for a yes, and "*;q=1, identity;q=0"
    // takes gzip and refuses the file unpacked. A plain file nothing names is taken, but last.
    private static bool AcceptsGzip(HttpRequestBase request)
    {
        var acceptEncoding = request.Headers.Get("Accept-Encoding");
        if (acceptEncoding == null)
            return false;

        var encodings = acceptEncoding.Split(',')
            .Select(x => StringWithQualityHeaderValue.TryParse(x.Trim(), out var encoding) ? encoding : null)
            .OfType<StringWithQualityHeaderValue>()
            .ToArray();

        var any = QualityOf(encodings, "*");
        var gzip = QualityOf(encodings, "gzip") ?? any ?? 0;
        var identity = QualityOf(encodings, "identity") ?? any;
        return gzip > 0 && (identity == null || gzip >= identity);
    }

    // an encoding's quality by its name, 1 where it names none, or null where the browser does not name it
    private static double? QualityOf(IEnumerable<StringWithQualityHeaderValue> encodings, string name)
    {
        return encodings.FirstOrDefault(x => x.Value.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } encoding
            ? encoding.Quality ?? 1
            : null;
    }

    public async Task PrepareIndexHtml(CancellationToken cancellationToken)
    {
        if (_indexHtml != null || _isIndexHtmlMissing)
            return;

        try {
            _indexHtml = await ReadIndexHtml(cancellationToken).Vhc();
        }
        catch (AssetNotFoundException ex) {
            // the message names the missing file; the stack would only show the asset provider
            VhLogger.Instance.LogWarning("The web host has no page to serve, only its API. Reason: {Reason}",
                ex.Message);
            _isIndexHtmlMissing = true;
        }
    }

    // The one file every unmatched path falls back to, so the UI can route itself. The page is every
    // app's, so the app's name, logo and colours go into it here ({appName}, {logoUrl},
    // {backgroundColor}, {barColor}): the tab and the loading screen show them before any of the page
    // has run.
    private async Task<string> ReadIndexHtml(CancellationToken cancellationToken)
    {
        await using var stream = await createParams.WebRoot.OpenReadAsync("index.html", cancellationToken).Vhc();
        using var reader = new StreamReader(stream);
        var html = await reader.ReadToEndAsync(cancellationToken).Vhc();
        var (backgroundColor, barColor) = await ReadThemeColors(cancellationToken).Vhc();
        return html
            .Replace("{appName}", WebUtility.HtmlEncode(createParams.AppName))
            .Replace("{logoUrl}", WebUtility.HtmlEncode(LogoUrl))
            .Replace("{backgroundColor}", backgroundColor)
            .Replace("{barColor}", barColor);
    }

    // the app's logo, served from the UI's files
    private string LogoUrl => "/" + AssetsPrefix + string.Join('/',
        createParams.LogoAssetPath.TrimStart('/').Split('/').Select(Uri.EscapeDataString));

    // The loading screen's colours: the theme's window background and progress bar, from
    // themes/<theme>/manifest.json in the UI's files, which ThemeColors reads for the native chrome.
    // A manifest that cannot be read is logged and the page keeps its own look, as the chrome does.
    private async Task<(string Background, string Bar)> ReadThemeColors(CancellationToken cancellationToken)
    {
        try {
            await using var stream = createParams.UiAssetProvider != null
                ? await createParams.UiAssetProvider.TryOpenReadAsync($"themes/{createParams.UiTheme}/manifest.json",
                    cancellationToken).Vhc()
                : null;
            if (stream == null)
                return (DefaultBackgroundColor, DefaultBarColor);

            using var manifest = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).Vhc();
            return (ReadColor(manifest, "windowBackground") ?? DefaultBackgroundColor,
                ReadColor(manifest, "progressBar") ?? DefaultBarColor);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) {
            VhLogger.Instance.LogError(ex, "Could not read the theme's colours for the page's loading screen.");
            return (DefaultBackgroundColor, DefaultBarColor);
        }
    }

    // as CSS, #rrggbbaa, whichever form the manifest gives
    private static string? ReadColor(JsonDocument manifest, string name)
    {
        return manifest.RootElement.TryGetProperty("colors", out var colors) &&
               colors.TryGetProperty(name, out var value) &&
               VhColor.TryParse(value.GetString(), out var color)
            ? $"#{color.R:x2}{color.G:x2}{color.B:x2}{color.A:x2}"
            : null;
    }
}
