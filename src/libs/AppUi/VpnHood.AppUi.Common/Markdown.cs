using System.Text;
using System.Text.RegularExpressions;

namespace VpnHood.AppUi.Common;

// The content documents (assets/content/<lang>/*.md) are markdown.
// This renders the subset they use - the front matter's title, paragraphs, headings, bullet and
// numbered lists, bold, links - to the markup RichText draws, so a document reads the same here.

/// <summary>
/// Provides the rendering of the content documents' markdown, the subset they use, to the markup the UI's rich text
/// draws.
/// </summary>
public static partial class Markdown
{
    [GeneratedRegex(@"\*\*(.+?)\*\*", RegexOptions.Compiled)]
    private static partial Regex BoldRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)", RegexOptions.Compiled)]
    private static partial Regex LinkRegex();

    // up to nine digits, as markdown's own rule has it: a number past an int's is no item's
    [GeneratedRegex(@"^\d{1,9}\.\s+", RegexOptions.Compiled)]
    private static partial Regex NumberedRegex();

    /// <summary>
    /// Renders a content document: the front matter's title, paragraphs, headings, bullet and numbered lists, bold and links.
    /// </summary>
    /// <param name="markdown">The document.</param>
    /// <returns>The document's title, and its markup.</returns>
    /// <remarks>Links keep their text only, headings go to four levels, and lists are flat.</remarks>
    public static (string Title, string Markup) Render(string markdown)
    {
        var lines = markdown.Replace("\r", "").Split('\n');
        var title = "";
        var index = 0;

        // the front matter: title: "..." between two --- lines
        if (lines.Length > 0 && lines[0].Trim() == "---") {
            index = 1;
            while (index < lines.Length && lines[index].Trim() != "---") {
                var line = lines[index].Trim();
                if (line.StartsWith("title:", StringComparison.OrdinalIgnoreCase))
                    title = line["title:".Length..].Trim().Trim('"');
                index++;
            }
            index++;
        }

        var markup = new StringBuilder();
        var paragraph = new StringBuilder();
        string? listTag = null;
        var isItemOpen = false; // an item stays open for the lines that continue it

        void CloseParagraph()
        {
            if (paragraph.Length == 0) return;
            markup.Append("<p>").Append(paragraph).Append("</p>");
            paragraph.Clear();
        }

        void CloseList()
        {
            if (isItemOpen) markup.Append("</li>");
            isItemOpen = false;
            if (listTag == null) return;
            markup.Append('<').Append('/').Append(listTag).Append('>');
            listTag = null;
        }

        for (; index < lines.Length; index++) {
            var line = lines[index].TrimEnd();
            var trimmed = line.TrimStart();

            if (trimmed.Length == 0) {
                CloseParagraph();
                CloseList();
                continue;
            }

            if (trimmed.StartsWith('#')) {
                CloseParagraph();
                CloseList();
                var level = Math.Min(4, trimmed.TakeWhile(x => x == '#').Count());
                markup.Append($"<h{level}>").Append(Inline(trimmed.TrimStart('#').Trim())).Append($"</h{level}>");
                continue;
            }

            var isBullet = trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal);
            var isNumbered = NumberedRegex().IsMatch(trimmed);
            if (isBullet || isNumbered) {
                CloseParagraph();
                var tag = isBullet ? "ul" : "ol";
                if (listTag != tag) {
                    CloseList();
                    markup.Append('<').Append(tag);

                    // a numbered list's own first number, where it is not 1, as HTML's start: the items carry none
                    if (isNumbered && ItemNumber(trimmed) is var start and not 1)
                        markup.Append(" start=\"").Append(start).Append('"');

                    markup.Append('>');
                    listTag = tag;
                }
                var item = isBullet ? trimmed[2..] : NumberedRegex().Replace(trimmed, "");
                if (isItemOpen) markup.Append("</li>");
                markup.Append("<li>").Append(Inline(item.Trim()));
                isItemOpen = true;
                continue;
            }

            // a line continues the paragraph or the list item before it
            if (listTag != null && line.StartsWith(' ')) {
                markup.Append(' ').Append(Inline(trimmed));
                continue;
            }
            CloseList();
            if (paragraph.Length > 0) paragraph.Append(' ');
            paragraph.Append(Inline(trimmed));
        }

        CloseParagraph();
        CloseList();
        return (title, markup.ToString());
    }

    // A numbered item's own number, in the digits of any script, as the item's pattern takes them: a Persian or Arabic
    // document's too, which int.Parse does not read
    private static int ItemNumber(string item)
    {
        var number = 0;
        foreach (var digit in item.AsSpan(0, item.IndexOf('.')))
            number = number * 10 + (int)char.GetNumericValue(digit);

        return number;
    }

    private static string Inline(string text)
    {
        var escaped = text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        escaped = LinkRegex().Replace(escaped, "$1");
        return BoldRegex().Replace(escaped, "<strong>$1</strong>");
    }
}
