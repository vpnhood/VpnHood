using System.Globalization;
using System.Text;

namespace VpnHood.Core.Server.ProbeResistance;

// A download's Content-Disposition as ASP.NET Core writes it for a file result's download name
// (ContentDispositionHeaderValue.SetHttpFileName): a probe that knows a file's name compares the header byte for byte.
// The name in ASCII, each other character as '_', in quotes where it is no token; then its UTF-8 form, which browsers
// take first
internal static class AspNetContentDisposition
{
    public static string Attachment(string fileName)
    {
        return $"attachment; filename={QuotedWhereNeeded(AsciiName(fileName))}; filename*=UTF-8''{Utf8Name(fileName)}";
    }

    private static string AsciiName(string fileName)
    {
        var builder = new StringBuilder(fileName.Length);
        foreach (var c in fileName)
            builder.Append(c is > '\x7f' or < '\x20' ? '_' : c);

        return builder.ToString();
    }

    // a name in quotes keeps them, and one with other than token characters gets them; a backslash or a quote inside
    // is escaped
    private static string QuotedWhereNeeded(string name)
    {
        var isQuoted = name.Length > 1 && name[0] == '"' && name[^1] == '"';
        if (isQuoted)
            name = name[1..^1];
        else if (name.All(IsTokenChar))
            return name;

        return "\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    // RFC 5987: each byte of the UTF-8 form that is no token character, or is '*', ''' or '%', as %XX
    private static string Utf8Name(string fileName)
    {
        var builder = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(fileName)) {
            var c = (char)b;
            if (b < 0x80 && IsTokenChar(c) && c is not ('*' or '\'' or '%'))
                builder.Append(c);
            else
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    // RFC 9110's tchar
    private static bool IsTokenChar(char c)
    {
        return char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c);
    }
}
