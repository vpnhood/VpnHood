using Avalonia.Input;
using Avalonia.Interactivity;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

public partial class HomeDrawer : HomePart
{
    public HomeDrawer()
    {
        InitializeComponent();
    }

    private void OnDrawerClick(object? sender, RoutedEventArgs e)
    {
        Host.OpenSettingsDrawer();
    }

    private void OnSwipe(object? sender, SwipeGestureEventArgs e)
    {
        if (e.SwipeDirection != SwipeDirection.Up)
            return;

        e.Handled = true;
        Host.OpenSettingsDrawer();
    }
}
