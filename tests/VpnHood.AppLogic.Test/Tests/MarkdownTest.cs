using VpnHood.AppUi.Common;

namespace VpnHood.AppLogic.Test.Tests;

// A list item's line that a document wraps onto an indented line of its own stays in the item.
[TestClass]
public class MarkdownTest
{
    // the item closed at its first line, so its second went after it, outside every item
    [TestMethod]
    [DataRow("- ", "ul")]
    [DataRow("1. ", "ol")]
    public void A_list_items_indented_line_stays_in_the_item(string marker, string tag)
    {
        var (_, markup) = Markdown.Render($"{marker}First item,\n  wrapped.\n{marker}Second item.\n\nA paragraph.");

        Assert.AreEqual(
            $"<{tag}><li>First item, wrapped.</li><li>Second item.</li></{tag}><p>A paragraph.</p>", markup);
    }
}
