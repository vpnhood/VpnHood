using System.ComponentModel;
using Avalonia;
using Avalonia.Interactivity;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

public partial class HomeStatus : HomePart
{
    public HomeStatus()
    {
        InitializeComponent();
    }

    // The view model lives with the view, and so does its home, which the pages over it take out of the tree: heard only
    // while the home is on the screen, and read as it comes back.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        UpdateCountdownColor();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.CountdownKind) or "")
            UpdateCountdownColor();
    }

    // the countdown's colour steps down as the time does (CountDown.getCountdownColor)
    private void UpdateCountdownColor()
    {
        CountdownChip.Classes.Set("normal", ViewModel.CountdownKind == "normal");
        CountdownChip.Classes.Set("alert", ViewModel.CountdownKind == "alert");
        CountdownChip.Classes.Set("warning-time", ViewModel.CountdownKind == "warning");
    }

    private void OnGoPremiumClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new PurchaseSubscriptionView(Host, null));
    }

    private void OnExtendClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new ExtendSessionView(Host));
    }

    // The premium mark opens the account page signed in or not: signed out, it is where a premium
    // code is changed or removed.
    private void OnYouArePremiumClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new AccountView(Host));
    }

    private async void OnBadgeClick(object? sender, RoutedEventArgs e)
    {
        try {
            await Host.ShowDialog(new BadgeDialog(Host, ViewModel.Badges), CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }
}
