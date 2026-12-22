using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

// The page the app opens on. A look lays it out its own way (HomeKind): each is a page of its own, made of the parts that all
// of them have (HomePart), and this is what is the same in all.
public abstract class HomePage : UserControl, IPage
{
    protected MainViewModel ViewModel { get; }
    protected MainView Host => ViewModel.Host ?? throw new InvalidOperationException("The home has no host yet.");

    protected HomePage(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = viewModel;
    }

    // what stands behind everything and reaches under the system bars; the line with the app's name; and the button that
    // connects, where the input starts
    protected abstract Control Backdrop { get; }
    protected abstract Control TopLine { get; }
    protected abstract InputElement ConnectControl { get; }

    public void FocusDefault()
    {
        (ConnectControl as Control)?.LandFocus();
    }

    // How far the page moves down under a bar over its top - a TV's update notice - so the bar covers
    // the header alone, the app's name, and never the circle or the rows. The header's own place, not
    // the padding's, so moving the page changes nothing here.
    public double RoomUnder(double barBottom)
    {
        var headerBottom = TopLine.TranslatePoint(new Point(0, TopLine.Bounds.Height), this)?.Y - Padding.Top;
        return headerBottom is { } bottom ? Math.Max(0, barBottom - bottom) : 0;
    }

    // The backdrop is the page's background as much as the gradient is, so it reaches under the system
    // bars as well, by the padding the host gives the page for them (MainView.ApplySystemBars).
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PaddingProperty)
            Backdrop.Margin = new Thickness(-Padding.Left, -Padding.Top, -Padding.Right, -Padding.Bottom);
    }

    protected async void OnConnectClick(object? sender, RoutedEventArgs e)
    {
        try {
            await ViewModel.ToggleConnect(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }
}
