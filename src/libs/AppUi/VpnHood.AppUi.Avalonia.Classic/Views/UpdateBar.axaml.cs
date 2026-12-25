using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class UpdateBar : UserControl
{
    private const double LineHeight = 48; // the header's own, which two lines of words need
    private const double GapUnder = 4; // what the home leaves free under its header, which this covers too
    private const double CloseOverhang = 6; // the cross's own air, so the sign itself ends where the header does

    private MainViewModel ViewModel => DataContext as MainViewModel ?? throw new InvalidOperationException("The update bar has no view model.");
    private MainView Host => this.FindAncestorOfType<MainView>() ?? throw new InvalidOperationException("The update bar is in no view.");

    // where the bar ends, from the screen's top
    public double Bottom => Line.Margin.Top + LineHeight + GapUnder;

    public UpdateBar()
    {
        InitializeComponent();
        Line.Height = LineHeight;
    }

    // called once by the view that has it, on its view model
    public void Attach(MainViewModel viewModel)
    {
        DataContext = viewModel;
        viewModel.Update.PropertyChanged += OnUpdateChanged;
    }

    // the room the bar needs beyond a header this high, which a low window draws smaller, as all of its page; and the air
    // that a notice bar under it takes from the page
    public static double RoomBeyond(double headerHeight, bool isBarUnder)
    {
        var headerShare = Math.Min(1, headerHeight / LineHeight);
        return (1 - headerShare) * (LineHeight + GapUnder) + (isBarUnder ? GapUnder : 0);
    }

    // over the home's header, as it stands on the screen
    public void PlaceOver(Rect header)
    {
        var end = CloseButton.IsVisible && !ViewModel.IsTv ? header.X - CloseOverhang : header.X;
        Line.Margin = new Thickness(header.X, header.Y, Math.Max(0, end), GapUnder);
    }

    // the way forward, or what there is while the update runs
    public void FocusDefault()
    {
        Control[] buttons = [ActionButton, CloseButton, DetailsButton];
        buttons.FirstOrDefault(x => x.IsEffectivelyVisible && x.IsEffectivelyEnabled)?.LandFocus();
    }

    // the button pressed may go with the stage it was for, and took a TV's focus with it
    private void OnUpdateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UpdateViewModel.Stage) && VhApp.IsTvUi && IsKeyboardFocusWithin)
            Dispatcher.UIThread.Post(FocusDefault, DispatcherPriority.Loaded);
    }

    private void OnMenuClick(object? sender, RoutedEventArgs e)
    {
        Host.OpenDrawer();
    }

    private void OnDetailsClick(object? sender, RoutedEventArgs e)
    {
        ShowDetails();
    }

    private async void OnActionClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (ViewModel.Update.IsActionExplained)
                ShowDetails();
            else
                await ViewModel.Update.Act(Host, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        ViewModel.PostponeUpdate();
    }

    private void ShowDetails()
    {
        _ = Host.ShowDialog(new UpdateDialog(Host), CancellationToken.None);
    }
}
