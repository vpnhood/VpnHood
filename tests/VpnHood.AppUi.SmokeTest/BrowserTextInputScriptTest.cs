using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace VpnHood.AppUi.SmokeTest;

// The paired page's own text input (BrowserTextInput.js), run in Edge on a blank page: a box that takes Enter but does
// not wrap got a textarea that wrapped a long line all the same.
[TestClass]
[TestCategory(UiPageWalkTest.Category)]
public class BrowserTextInputScriptTest
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    public required TestContext TestContext { get; set; }
    private CancellationToken TestCt => TestContext.CancellationToken;

    // its lines are made at Enter alone, so a long line stays one, scrolled
    private const string LongLineInput =
        """
        (() => {
            const input = globalThis.vhTextInput.create(true, true, false, () => {}, () => {}, () => {});
            input.style.width = '120px';
            input.style.height = '60px';
            document.body.appendChild(input);
            globalThis.vhTextInput.setText(input, 'a'.repeat(300));
            return { wrap: input.wrap, whiteSpace: getComputedStyle(input).whiteSpace,
                isScrolled: input.scrollWidth > input.clientWidth };
        })()
        """;

    // a box that wraps keeps wrapping its long line
    private const string WrappedInput =
        """
        (() => {
            const input = globalThis.vhTextInput.create(true, true, true, () => {}, () => {}, () => {});
            input.style.width = '120px';
            input.style.height = '60px';
            document.body.appendChild(input);
            globalThis.vhTextInput.setText(input, 'a '.repeat(150));
            return input.scrollWidth > input.clientWidth;
        })()
        """;

    [TestMethod]
    public async Task A_box_that_takes_enter_but_does_not_wrap_keeps_a_long_line_whole()
    {
        var edgePath = HeadlessEdge.FindExecutable()
                       ?? throw new AssertInconclusiveException("Microsoft Edge is not installed.");

        await using var edge = await HeadlessEdge.StartAsync(edgePath, new Uri("about:blank"), TestCt);
        await ImportScript(edge);

        var longLine = await edge.EvaluateAsync(LongLineInput, TestCt);
        Assert.AreEqual("off", longLine.GetProperty("wrap").GetString());
        Assert.AreEqual("pre", longLine.GetProperty("whiteSpace").GetString());
        Assert.IsTrue(longLine.GetProperty("isScrolled").GetBoolean(), "the long line was wrapped");

        var wrapped = await edge.EvaluateAsync(WrappedInput, TestCt);
        Assert.IsFalse(wrapped.GetBoolean(), "a box that wraps scrolled sideways");
    }

    // the module as the page imports it, from the script itself
    private async Task ImportScript(HeadlessEdge edge)
    {
        var assembly = typeof(BrowserTextInputScriptTest).Assembly;
        await using var stream = assembly.GetManifestResourceStream("BrowserTextInput.js") ??
                                 throw new InvalidOperationException("The test carries no BrowserTextInput.js.");

        using var reader = new StreamReader(stream);
        var script = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(await reader.ReadToEndAsync(TestCt)));
        await edge.EvaluateAsync(
            $"import('data:text/javascript;base64,{script}').then(m => {{ globalThis.vhTextInput = m; }}); 0", TestCt);

        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < Wait) {
            var isImported = await edge.EvaluateAsync("typeof globalThis.vhTextInput === 'object'", TestCt);
            if (isImported.ValueKind == JsonValueKind.True)
                return;

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestCt);
        }

        throw new TimeoutException("Edge did not import the script.");
    }
}
