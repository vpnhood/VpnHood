using Avalonia.Controls;
using Avalonia.Controls.Documents;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Test.Tests;

// The marks a string's markup puts on a text block
[TestClass]
public class RichTextTest : UiTestBase
{
    // A content document's numbered list was drawn with bullets, its numbers gone: the document's renderer takes them out
    // of the text. A list's numbers run from its own first one, in the digits of any script, and each list starts again
    [TestMethod]
    [DataRow("3. Third\n4. Fourth\n\n- Point\n\n1. First", "3. Third\n4. Fourth\n\n• Point\n\n1. First")]
    [DataRow("۳. Third", "3. Third")]
    public Task A_numbered_lists_items_carry_their_numbers(string markdown, string expected)
    {
        return RunUi(() => {
            var block = new TextBlock();
            RichText.Apply(block, Markdown.Render(markdown).Markup);

            var text = string.Concat(block.Inlines?.Select(x => x is Run run ? run.Text : "\n") ?? []);
            Assert.AreEqual(expected, text);
            return Task.CompletedTask;
        });
    }
}
