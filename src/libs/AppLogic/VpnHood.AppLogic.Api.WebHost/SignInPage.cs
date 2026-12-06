using System.Net;
using System.Text.RegularExpressions;

namespace VpnHood.AppLogic.Api.WebHost;

// The page a browser gets from a box with no screen before it signs in: a plain form the browser's password manager
// knows, with nothing of the app's page loaded behind it. Its markup is SignInPage.html, embedded; this fills in the
// app's name, logo and colours, as the page's own loading screen has them, and its words. Every value is encoded and
// put in by one pass over the template, so a word that holds a placeholder's name is never read as one.
internal static partial class SignInPage
{
    private const string TemplateName = "VhSignInPage.html";
    private static readonly Lazy<string> Template = new(ReadTemplate);

    public static string Create(SignInPageWords words, string appName, string logoUrl, string backgroundColor,
        string accentColor, string language, bool isRightToLeft, bool isWrongPassword, string? passwordResetCommand)
    {
        // the colours come parsed from the theme, as #rrggbbaa (WebHostFiles)
        var values = new Dictionary<string, string> {
            ["language"] = Encode(language),
            ["direction"] = isRightToLeft ? "rtl" : "ltr",
            ["appName"] = Encode(appName),
            ["logoUrl"] = Encode(logoUrl),
            ["backgroundColor"] = backgroundColor,
            ["accentColor"] = accentColor,
            ["description"] = Encode(words.Description),
            ["password"] = Encode(words.Password),
            ["continue"] = Encode(words.Continue),
            ["wrongPassword"] = Encode(words.WrongPassword),
            ["wrongPasswordHidden"] = isWrongPassword ? string.Empty : " hidden",
            ["forgotPassword"] = Encode(words.ForgotPassword),
            ["passwordResetCommand"] = Encode(passwordResetCommand ?? string.Empty),
            ["passwordResetCommandHidden"] = passwordResetCommand != null ? string.Empty : " hidden"
        };

        return PlaceholderRegex().Replace(Template.Value, match =>
            values.TryGetValue(match.Groups[1].Value, out var value)
                ? value
                : throw new InvalidOperationException($"The sign-in page has a placeholder with no value: {match.Value}"));
    }

    private static string ReadTemplate()
    {
        using var stream = typeof(SignInPage).Assembly.GetManifestResourceStream(TemplateName) ??
                           throw new InvalidOperationException($"The sign-in page is not embedded: {TemplateName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string Encode(string value)
    {
        return WebUtility.HtmlEncode(value);
    }

    // a name in braces; the style's rules, which hold colons and semicolons, never match
    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex PlaceholderRegex();
}
