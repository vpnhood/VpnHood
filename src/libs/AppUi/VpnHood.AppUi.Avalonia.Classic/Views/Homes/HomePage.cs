using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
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

    private double _headerRise; // how far the header is drawn above its place, on the screen

    public void FocusDefault()
    {
        (ConnectControl as Control)?.LandFocus();
    }

    // How far the page moves down under a bar over its top - a TV's update notice - so the bar covers
    // the header alone, the app's name, and never the circle or the rows. The header's own place, not
    // the padding's, so moving the page changes nothing here.
    public double RoomUnder(double barBottom)
    {
        var headerBottom = TopLine.TranslatePoint(new Point(0, TopLine.Bounds.Height), this)?.Y - Padding.Top + _headerRise;
        return headerBottom is { } bottom ? Math.Max(0, barBottom - bottom) : 0;
    }

    // A notice bar's own row under the header: the page's padding makes the room (MainView), which moves all of it down,
    // and the header is drawn back up by as much, above the bar. A look with more in the header's line starts it under the
    // header while the page has the class "barred". The page's own scale counts, as a page with no room for itself is
    // drawn smaller (FitBox). Returns where the header ends, from the page's top edge.
    public double HoldHeader(double barHeight)
    {
        var scale = TopLine.TransformToVisual(this)?.M22 ?? 1;
        _headerRise = barHeight;
        Classes.Set("barred", barHeight > 0);

        // by a transform, which asks for no layout, and only where it changes, as this runs after each layout
        var offset = -barHeight / scale;
        if (((TopLine.RenderTransform as TranslateTransform)?.Y ?? 0) != offset)
            TopLine.RenderTransform = offset != 0 ? new TranslateTransform(0, offset) : null;

        return TopLine.TranslatePoint(new Point(0, TopLine.Bounds.Height), this)?.Y ?? 0;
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
