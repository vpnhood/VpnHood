using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Test.Tests;

// Persian and Arabic write one script, each in a face of its own: the words of the language shown are drawn in its
// face, whichever of the two the store lists first, and the face follows a language chosen while the page shows.
[TestClass]
public class TextFontTest : UiTestBase
{
    // with both faces in the one collection, Poppins' fallback took the store's first for either language, so Persian
    // was drawn in Arabic's face once Vazirmatn came after Noto Sans Arabic
    [TestMethod]
    public Task Persian_and_Arabic_words_are_drawn_in_their_own_faces()
    {
        return RunUi(async () => {
            var app = CreateApp();
            app.UserSettings.CultureCode = "fa";
            var host = await StartUi();
            await AssertDrawnIn("fa", host);

            // Arabic chosen while the page shows, as from a paired phone
            app.UserSettings.CultureCode = "ar";
            app.SettingsService.Save();
            await host.ViewModel.ReloadInfo(TestCt);
            await AssertDrawnIn("ar", host);
            Assert.AreNotEqual(AppFonts.ScriptFamilyOf("fa"), AppFonts.ScriptFamilyOf("ar"));
        });
    }

    // Waits for the words drawn, not for the language's name: the name is new a moment before the views are told.
    private Task AssertDrawnIn(string languageName, Visual root)
    {
        return SettleUntil(() => ScriptFaces(root) is [var face] && face == AppFonts.ScriptFamilyOf(languageName),
            $"The words are not all in {AppFonts.ScriptFamilyOf(languageName)}, the face of {languageName}.");
    }

    // the families of the faces the view's Persian or Arabic letters are drawn in
    private static string[] ScriptFaces(Visual root)
    {
        return root.GetVisualDescendants()
            .OfType<TextBlock>()
            .Where(x => x.IsEffectivelyVisible)
            .SelectMany(x => x.TextLayout.TextLines)
            .SelectMany(x => x.TextRuns)
            .OfType<ShapedTextRun>()
            .Where(x => x.Text.Span.ContainsAnyInRange('؀', 'ۿ'))
            .Select(x => FamilyOf(x.GlyphRun.GlyphTypeface))
            .Distinct()
            .ToArray();
    }

    // a face's family: the typographic one where the face has it, as Noto Sans Arabic Medium's is Noto Sans Arabic
    private static string FamilyOf(GlyphTypeface face)
    {
        return string.IsNullOrEmpty(face.TypographicFamilyName) ? face.FamilyName : face.TypographicFamilyName;
    }
}
