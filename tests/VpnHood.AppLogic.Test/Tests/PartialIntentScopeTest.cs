using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
public class PartialIntentScopeTest
{
    [TestMethod]
    [DoNotParallelize] // the mark is the process's
    public void A_scope_disposed_twice_leaves_another_scope_running()
    {
        var first = AppUiContext.CreatePartialIntentScope();
        var second = AppUiContext.CreatePartialIntentScope();
        try {
            // the second scope's second dispose: the first one still runs
            second.Dispose();
            second.Dispose();
            Assert.IsTrue(AppUiContext.IsPartialIntentRunning);
        }
        finally {
            first.Dispose();
        }

        Assert.IsFalse(AppUiContext.IsPartialIntentRunning);
    }
}
