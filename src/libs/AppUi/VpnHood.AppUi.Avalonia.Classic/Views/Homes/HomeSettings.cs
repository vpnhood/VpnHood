using VpnHood.AppUi.Avalonia.Classic.Styles;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

// The settings that the home leads to, as the look has them (SettingsKind).
public class HomeSettings : HomePart
{
    public HomeSettings()
    {
        Content = AppTheme.Settings switch {
            SettingsKind.Buttons => new HomeButtons(),
            SettingsKind.Drawer when !VhApp.IsTvUi => new HomeDrawer(),
            SettingsKind.Rows or SettingsKind.Drawer => new HomeRows(),
            _ => throw new NotSupportedException($"This UI has no settings of the kind {AppTheme.Settings}.")
        };
    }
}
