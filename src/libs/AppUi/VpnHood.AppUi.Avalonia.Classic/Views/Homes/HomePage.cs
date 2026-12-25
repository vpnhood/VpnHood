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

    public void FocusDefault()
    {
        (ConnectControl as Control)?.LandFocus();
    }

    // the header's height on the screen: smaller than its own where the page is drawn smaller to fit (FitBox)
    public double HeaderHeight => TopLine.Bounds.Height * HeaderScale;
    private double HeaderScale => TopLine.TransformToVisual(this)?.M22 ?? 1;

    // The bars' own room under the header: the page's padding makes it (MainView), which moves all of the page down, and the
    // header is drawn back up by as much, above them. A look with more in the header's line starts it under the header while
    // the page has the class "barred". A header that the update's line covers takes no input. Returns where the header is,
    // from the page's top edge.
    public Rect HoldHeader(double room, bool isCovered)
    {
        Classes.Set("barred", room > 0 || isCovered);
        TopLine.IsEnabled = !isCovered;

        // by a transform, which asks for no layout, and only where it changes, as this runs after each layout
        var offset = -room / HeaderScale;
        if (((TopLine.RenderTransform as TranslateTransform)?.Y ?? 0) != offset)
            TopLine.RenderTransform = offset != 0 ? new TranslateTransform(0, offset) : null;

        return new Rect(TopLine.Bounds.Size).TransformToAABB(TopLine.TransformToVisual(this) ?? Matrix.Identity);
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
