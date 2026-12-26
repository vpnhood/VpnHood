using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Test.Tests;

// How long a plan runs, as each store and the portal say it
[TestClass]
public class PlanPeriodTest
{
    [TestMethod]
    [DataRow("P1M", 1)]
    [DataRow("P3M", 3)]
    [DataRow("P12M", 12)]
    [DataRow("P1Y", 12)]
    [DataRow("P2Y", 24)]
    [DataRow("P120M", 120)]
    [DataRow("P1W", null, DisplayName = "None of whole months")]
    [DataRow("P0M", null)]
    [DataRow("P1Y6M", null)]
    [DataRow("", null)]
    [DataRow(null, null)]
    public void The_months_of_a_period_are_found(string? period, int? months)
    {
        Assert.AreEqual(months, PlanPeriod.FindMonths(period));
    }
}
