using System.Diagnostics;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

public partial class HomeHeader : HomePart
{
    // five taps, each within two seconds of the one before: an unhurried finger gets there, and a
    // pause starts over. A limit from the first tap made the fifth a race.
    private static readonly TimeSpan DebugTapGap = TimeSpan.FromSeconds(2);
    private const int DebugTapCount = 5;

    private long _lastDebugTap;
    private int _debugTaps;

    public HomeHeader()
    {
        InitializeComponent();
    }

    private void OnMenuClick(object? sender, RoutedEventArgs e)
    {
        Host.OpenDrawer();
    }

    // A press beside the chip; one on the chip is its click, which the chip has handled by then.
    private void OnVersionAreaPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        e.Handled = true;
        CountVersionTap();
    }

    private void OnVersionClick(object? sender, RoutedEventArgs e)
    {
        CountVersionTap();
    }

    // The developer page, opened by the fifth
    // tap of a run, or the first when a debug field is already set.
    private void CountVersionTap()
    {
        if (_debugTaps > 0 && Stopwatch.GetElapsedTime(_lastDebugTap) > DebugTapGap)
            _debugTaps = 0;

        _lastDebugTap = Stopwatch.GetTimestamp();
        _debugTaps++;
        if (!ViewModel.HasDebugData && _debugTaps < DebugTapCount) {
            LightVersion();
            return;
        }

        _debugTaps = 0;
        Host.Navigate(new DeveloperView(Host));
    }

    // Each tap before the fifth lights the version, so it shows the taps count. The class runs the
    // style's light, white at once and then fading; set again, it starts over for a tap that comes
    // while the last one's light still fades.
    private void LightVersion()
    {
        VersionChip.Classes.Remove("counted");
        VersionChip.Classes.Add("counted");
    }
}
