using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using VpnHood.AppUi.Avalonia.Classic.Helpers;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class SettingsDrawer : UserControl, IDrawer
{
    private readonly MainView _host;

    public bool IsFromFoot => true;

    public SettingsDrawer(MainView host)
    {
        _host = host;
        DataContext = host.ViewModel;
        InitializeComponent();
    }

    // its colour fills the system's bar at the foot, and its rows keep clear of it
    public void ApplySystemBars(Thickness systemBars)
    {
        LayoutRoot.Margin = new Thickness(0, 0, 0, systemBars.Bottom);
    }

    public void FocusDefault()
    {
        Location.FindDescendantOfType<Button>()?.LandFocus();
    }

    private void OnDrawerClick(object? sender, RoutedEventArgs e)
    {
        _host.CloseDrawer();
    }

    private void OnSwipe(object? sender, SwipeGestureEventArgs e)
    {
        e.Handled = true;
        _host.DragDrawer(-e.Delta.Y);
    }

    private void OnSwipeEnded(object? sender, SwipeGestureEndedEventArgs e)
    {
        e.Handled = true;
        _host.DropDrawer(-e.Velocity.Y);
    }
}
