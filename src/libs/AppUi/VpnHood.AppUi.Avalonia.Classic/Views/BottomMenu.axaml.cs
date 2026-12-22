using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using VpnHood.AppUi.Avalonia.Classic.Helpers;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class BottomMenu : UserControl
{
    // what it takes of the page it lies on, above the system's own bar
    public const double TabsHeight = 64;

    private readonly IReadOnlyDictionary<MenuTab, Button> _buttons;

    public BottomMenu()
    {
        InitializeComponent();
        _buttons = new Dictionary<MenuTab, Button> {
            [MenuTab.Home] = HomeTab,
            [MenuTab.Servers] = ServersTab,
            [MenuTab.Settings] = SettingsTab,
            [MenuTab.Menu] = MenuTabButton
        };
    }

    // which of them is open
    public void Select(MenuTab tab)
    {
        foreach (var (key, button) in _buttons) {
            button.Classes.Set("selected", key == tab);
            AutomationProperties.SetItemStatus(button, key == tab ? "selected" : "");
        }
    }

    // the system's bar under it, in logical pixels
    public void ApplySystemBars(Thickness systemBars)
    {
        Tabs.Margin = new Thickness(0, 0, 0, systemBars.Bottom);
    }

    private async void OnTabClick(object? sender, RoutedEventArgs e)
    {
        try {
            this.FindAncestorOfType<MainView>()?.OpenTab(_buttons.First(x => ReferenceEquals(x.Value, sender)).Key);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }
}
