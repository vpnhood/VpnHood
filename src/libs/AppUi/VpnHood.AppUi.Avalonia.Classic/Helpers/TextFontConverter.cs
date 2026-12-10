using System.Collections.Concurrent;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Avalonia.Classic.Helpers;

// Strings.CultureName as the text family of the root view and the menus: Poppins, then the face the
// language draws its own script with (AppFonts.TextFamilyOf), so a Persian word is drawn in Persian's
// face and an Arabic word in Arabic's. Parsed once per language: every reload of the words reaches
// this, and a new family of the same faces would lay out every text again.
public sealed class TextFontConverter : IValueConverter
{
    private static readonly ConcurrentDictionary<string, FontFamily> Families = new(StringComparer.OrdinalIgnoreCase);

    public static TextFontConverter Instance { get; } = new();

    public static FontFamily Of(string cultureName)
    {
        var languageName = CultureInfo.GetCultureInfo(cultureName).TwoLetterISOLanguageName;
        return Families.GetOrAdd(languageName, x => FontFamily.Parse(AppFonts.TextFamilyOf(x)));
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return Of(value as string ?? "");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
