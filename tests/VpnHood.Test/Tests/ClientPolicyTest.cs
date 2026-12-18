using VpnHood.Core.Common.Tokens;

namespace VpnHood.Test.Tests;

[TestClass]
public class ClientPolicyTest : TestBase
{
    // the client and the access manager pick a client's policy by this one rule, so both apply the same terms
    [TestMethod]
    public void A_policy_is_found_by_country_then_store()
    {
        var any = new ClientPolicy { ClientCountries = ["*"], Normal = 1 };
        var anyForPlay = new ClientPolicy { ClientCountries = ["*"], ClientStores = ["googleplay"], Normal = 2 };
        var ru = new ClientPolicy { ClientCountries = ["RU"], ClientStores = [], Normal = 3 };
        var ruForPlay = new ClientPolicy { ClientCountries = ["RU"], ClientStores = ["GooglePlay", "web"], Normal = 4 };
        var cnForGalaxy = new ClientPolicy { ClientCountries = ["CN"], ClientStores = ["galaxystore"], Normal = 5 };
        IReadOnlyList<ClientPolicy> policies = [any, anyForPlay, ru, ruForPlay, cnForGalaxy];

        // the country with the store, before the country with any store, before * with the store, before * alone
        Assert.AreSame(ruForPlay, policies.FindFor("ru", "googleplay"), "a store is matched whatever its case");
        Assert.AreSame(ru, policies.FindFor("RU", "appstore"), "an empty list is for any store");
        Assert.AreSame(ru, policies.FindFor("RU", null), "an app that names no store takes a policy for any store");
        Assert.AreSame(anyForPlay, policies.FindFor("CN", "googleplay"), "a policy for another store never fits");
        Assert.AreSame(any, policies.FindFor("CN", "galaxy"), "a store's name must match whole");
        Assert.AreSame(anyForPlay, policies.FindFor(null, "googleplay"), "a region with no country takes *");

        // nothing fits: none for the country and no *
        Assert.IsNull(new[] { cnForGalaxy }.FindFor("CN", null));
        Assert.IsNull(((IReadOnlyList<ClientPolicy>?)null).FindFor("CN", "googleplay"));
    }
}
