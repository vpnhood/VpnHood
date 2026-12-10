using Avalonia.Media;
using Avalonia.Media.Fonts;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Avalonia.Classic.Resources;

// The fonts of the asset store, as two Avalonia font collections: the text faces (Poppins) and the icon
// font in one, the faces Persian and Arabic draw their script with in the other (AppFonts), out of the
// store rather than out of this assembly, so the bytes ship once - and as bytes the provider read, since
// the store may be a web server.
//
// Collections rather than paths in the XAML: Avalonia resolves a font family through its asset loader,
// which knows avares:// and nothing of a store chosen at run time - but a collection is named by a URI
// of its own, so "fonts:VpnHood#Poppins" in a style resolves here instead.
//
// FontCollectionBase does the matching. A character the named family has no glyph for goes to the first
// face of the same collection that has one, whatever the language, so Persian's and Arabic's faces
// stand apart: the text family (AppFonts.TextFamilyOf) names Poppins, then the face of the language
// shown, and a Persian or Arabic word Poppins cannot draw finds no face in the first collection and
// goes to that one. A character none of the faces has draws as a box on the paired browser page, where
// no system face stands in: Poppins has "›" (U+203A) but no "→", so the words point with "›".
// _cut-browser-fonts.py fails on such a word; a user's typing, a rare Chinese character or a language
// with no face here, stays a box.
internal sealed class AppFontCollection(string scheme) : FontCollectionBase
{
    public override Uri Key { get; } = new(scheme, UriKind.Absolute);

    // Every face the store lists, each in its collection. A face is read once, into a collection that is
    // never registered, and handed to the one it belongs in; that reader is not disposed, which would
    // dispose the faces it read.
    public static void Register(IReadOnlyList<byte[]> fontFiles)
    {
        if (fontFiles.Count == 0)
            throw new InvalidOperationException("The asset store lists no fonts (fonts/index.json).");

        var reader = new AppFontCollection("fonts:VpnHoodRead");
        var textFaces = new AppFontCollection(AppFonts.CollectionScheme);
        var scriptFaces = new AppFontCollection(AppFonts.ScriptCollectionScheme);
        foreach (var fontFile in fontFiles) {
            using var stream = new MemoryStream(fontFile);
            if (!reader.TryAddGlyphTypeface(stream, out var face))
                throw new InvalidOperationException("A font of the asset store could not be read.");

            var collection = AppFonts.IsScriptFamily(face.FamilyName) || AppFonts.IsScriptFamily(face.TypographicFamilyName)
                ? scriptFaces
                : textFaces;

            collection.TryAddGlyphTypeface(face);
        }

        FontManager.Current.AddFontCollection(textFaces);
        FontManager.Current.AddFontCollection(scriptFaces);
    }
}
