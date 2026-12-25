using System.ComponentModel;
using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Threading;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;

public partial class UpdateDialog : DialogBase
{
    private readonly MainView _host;
    private UpdateViewModel Update => _host.ViewModel.Update;

    public UpdateDialog(MainView host)
    {
        _host = host;
        InitializeComponent();
        DataContext = Update;
        NoStoreButton.IsVisible = Update.HasStoreLink;
    }

    public override void FocusDefault()
    {
        (ActionButton.IsVisible ? ActionButton : LaterButton).LandFocus();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Update.PropertyChanged += OnUpdateChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Update.PropertyChanged -= OnUpdateChanged;
        base.OnDetachedFromVisualTree(e);
    }

    // The update moves on while this is open, as one a paired phone started: its button goes with its stage, and took a
    // TV's focus with it; and with the update gone there is nothing more to tell
    private void OnUpdateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UpdateViewModel.IsShown) && !Update.IsShown)
            Close();
        else if (e.PropertyName == nameof(UpdateViewModel.Stage) && VhApp.IsTvUi)
            Dispatcher.UIThread.Post(FocusDefault, DispatcherPriority.Loaded);
        else if (e.PropertyName == nameof(UpdateViewModel.HasStoreLink))
            NoStoreButton.IsVisible = Update.HasStoreLink;
    }

    // The details close, as the line tells how the update goes on
    private async void OnActionClick(object? sender, RoutedEventArgs e)
    {
        try {
            Close(true);
            await Update.Act(_host, CancellationToken.None);
        }
        catch (Exception ex) {
            await _host.ReportError(ex, CancellationToken.None);
        }
    }

    private void OnNoStoreClick(object? sender, RoutedEventArgs e)
    {
        NoStoreButton.IsVisible = false;
        AlternativePanel.IsVisible = true;
        AlternativeButton.LandFocus();
    }

    private async void OnAlternativeClick(object? sender, RoutedEventArgs e)
    {
        try {
            Close(true);
            await Update.OpenInstallationPage(_host, CancellationToken.None);
        }
        catch (Exception ex) {
            await _host.ReportError(ex, CancellationToken.None);
        }
    }

    private void OnLaterClick(object? sender, RoutedEventArgs e)
    {
        Close();
        _host.ViewModel.PostponeUpdate();
    }
}
