using VpnHood.AppLogic.Api.Starlink;

namespace VpnHood.AppUi.Avalonia.Classic.Starlink;

// A router as the page and its dialog name it: "Identity · Board" over "IP · interface · version", its MAC where it has
// no name or no address. Router data, which reads left to right in every language.
internal static class MikroTikRouterText
{
    public static string Title(MikroTikRouterInfo router)
    {
        var title = Join(router.Identity, router.Board);
        return title.Length > 0 ? title : router.MacAddress;
    }

    public static string Description(MikroTikRouterInfo router)
    {
        return Join(router.IpAddress?.ToString() ?? router.MacAddress, router.InterfaceName, router.Version);
    }

    public static bool IsSame(MikroTikRouterInfo router, MikroTikRouterInfo? other)
    {
        return other != null && string.Equals(router.MacAddress, other.MacAddress, StringComparison.OrdinalIgnoreCase);
    }

    private static string Join(params string?[] parts)
    {
        return string.Join(" · ", parts.Where(x => !string.IsNullOrEmpty(x)));
    }
}
