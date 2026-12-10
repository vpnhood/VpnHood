namespace VpnHood.AppUi.Common;

// The names a UI gives the fonts of the asset store (fonts/, the faces listed in fonts/index.json):
// the text face, Poppins, the faces Persian and Arabic draw their script with, and the icon font, Material
// Design Icons, cut down to the icons the UIs name. Under one scheme, so "fonts:VpnHood#Poppins" in a
// style resolves to the store wherever the store is; the collections themselves are the UI toolkit's to
// register (AppFontCollection in the Avalonia UI).
//
// Persian and Arabic write one script, each in a face of its own: Vazirmatn and Noto Sans Arabic. Those
// faces stand in a collection of their own (ScriptCollectionScheme), and the text family of a language
// names the one it takes after Poppins (TextFamilyOf): in one collection, a character Poppins has no glyph
// for would go to whichever of the two that collection tries first, in either language.
//
// A browser page has a second folder beside it, browser-fonts/, for what an app gets from its OS: no
// browser lends a page a system font, so Russian and Chinese need faces of their own there.

/// <summary>
/// Provides the names a UI gives the fonts of the UI's content store: the text face, Poppins, the faces Persian and
/// Arabic draw their script with, and the icon font.
/// </summary>
public static class AppFonts
{
    // the face each language draws its own script with; a language not here takes Persian's, for the
    // Persian and Arabic words it shows, as the names in the list of languages
    private const string DefaultScriptFamily = "Vazirmatn FD";
    private static readonly Dictionary<string, string> ScriptFamilies = new(StringComparer.OrdinalIgnoreCase) {
        ["fa"] = DefaultScriptFamily,
        ["ar"] = "Noto Sans Arabic"
    };

    /// <summary>The store's folder of fonts.</summary>
    public const string FolderName = "fonts";

    /// <summary>The index of the fonts folder's faces.</summary>
    public const string IndexPath = $"{FolderName}/index.json";

    /// <summary>The store's folder of the faces a browser page needs for what an app gets from its system, as Russian and Chinese.</summary>
    public const string BrowserFolderName = "browser-fonts";

    /// <summary>The index of the browser fonts folder's faces.</summary>
    public const string BrowserIndexPath = $"{BrowserFolderName}/index.json";

    /// <summary>The scheme of the font collection, under which a style names a face.</summary>
    public const string CollectionScheme = "fonts:VpnHood";

    /// <summary>The scheme of the font collection of the faces Persian and Arabic draw their script with.</summary>
    public const string ScriptCollectionScheme = "fonts:VpnHoodScript";

    /// <summary>The text face's family, Poppins.</summary>
    public const string TextFamily = $"{CollectionScheme}#Poppins";
    internal const string IconFamily = $"{CollectionScheme}#Material Design Icons";

    /// <summary>Gets the text family of a language: Poppins, then the face the language draws its own script with.</summary>
    /// <param name="languageName">The language's two-letter name, as <c>fa</c>.</param>
    /// <returns>The family, as a list of the two.</returns>
    public static string TextFamilyOf(string languageName)
    {
        return $"{TextFamily}, {ScriptCollectionScheme}#{ScriptFamilyOf(languageName)}";
    }

    /// <summary>Gets the family of the face a language draws its own script with: Persian's for a language with none of its own.</summary>
    /// <param name="languageName">The language's two-letter name, as <c>fa</c>.</param>
    /// <returns>The family's name, in the script collection (<see cref="ScriptCollectionScheme"/>).</returns>
    public static string ScriptFamilyOf(string languageName)
    {
        return ScriptFamilies.GetValueOrDefault(languageName, DefaultScriptFamily);
    }

    /// <summary>Gets a value indicating whether a family is one Persian or Arabic draws its script with.</summary>
    /// <param name="familyName">The family's name.</param>
    /// <returns><see langword="true"/> for a face of the script collection (<see cref="ScriptCollectionScheme"/>).</returns>
    public static bool IsScriptFamily(string familyName)
    {
        return ScriptFamilies.Values.Contains(familyName, StringComparer.OrdinalIgnoreCase);
    }
}
