using VpnHood.AppUi.Avalonia.Classic.Controls;

namespace VpnHood.AppUi.Test.Tests;

// The world that the map and the globe draw.
[TestClass]
public class WorldMapTest
{
    [TestMethod]
    [DataRow(48.8, 2.3, true, DisplayName = "Paris")]
    [DataRow(-23.5, -46.6, true, DisplayName = "Sao Paulo")]
    [DataRow(62.0, 105.0, true, DisplayName = "Siberia")]
    [DataRow(-25.0, 134.0, true, DisplayName = "Australia")]
    [DataRow(0.0, -30.0, false, DisplayName = "the Atlantic")]
    [DataRow(0.0, -150.0, false, DisplayName = "the Pacific")]
    [DataRow(-20.0, 80.0, false, DisplayName = "the Indian Ocean")]
    [DataRow(89.0, 0.0, false, DisplayName = "the North Pole")]
    public void Land_is_where_it_is(double latitude, double longitude, bool expected)
    {
        Assert.AreEqual(expected, WorldMap.IsLand(latitude, longitude));
        Assert.AreEqual(expected, WorldMap.IsLand(latitude, longitude + 360), "Once around the world.");
    }

    [TestMethod]
    [DataRow("DE", 51, 10)]
    [DataRow("de", 51, 10)]
    [DataRow("BR", -12, -50)]
    [DataRow("JP", 36, 138)]
    public void A_country_is_where_it_is(string countryCode, double latitude, double longitude)
    {
        var place = WorldMap.FindCountry(countryCode) ?? throw new InvalidOperationException("The map doesn't know the country.");
        Assert.AreEqual(latitude, place.Latitude, delta: 4);
        Assert.AreEqual(longitude, place.Longitude, delta: 4);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("*")]
    [DataRow("ZZ")]
    public void No_country_has_no_place(string? countryCode)
    {
        Assert.IsNull(WorldMap.FindCountry(countryCode));
    }
}
