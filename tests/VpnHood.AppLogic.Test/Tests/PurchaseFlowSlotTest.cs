using VpnHood.AppLogic.Stores.GooglePlay.Billing;

namespace VpnHood.AppLogic.Test.Tests;

// Play billing's purchase flow, whose native half needs Play: a flow abandoned at its limit was never finished, and
// every later purchase was refused as one in progress, until the app was restarted.
[TestClass]
public class PurchaseFlowSlotTest : TestAppBase
{
    // The next purchase begins, on a new client, and the abandoned client's late answer settles nothing of it, before
    // or after the new one's
    [TestMethod]
    public void An_abandoned_purchase_does_not_block_the_next_client()
    {
        var slot = new PurchaseFlowSlot<object, string>();
        var abandonedClient = new object();
        var abandonedFlow = slot.Begin(abandonedClient);
        slot.Abandon(abandonedFlow);
        Assert.IsTrue(abandonedFlow.Task.IsCanceled);

        var nextClient = new object();
        var nextFlow = slot.Begin(nextClient);
        Assert.IsNull(slot.Find(abandonedClient), "The abandoned client's answer would settle the next purchase.");
        Assert.AreSame(nextFlow, slot.Find(nextClient));

        // one flow at a time still
        Assert.ThrowsExactly<InvalidOperationException>(() => slot.Begin(new object()));
    }
}
