using Avalonia.Controls;
using Avalonia.Interactivity;
using VpnHood.AppUi.Avalonia.Classic.Helpers;

namespace VpnHood.AppUi.Avalonia.Classic.Controls;

public partial class PromoteRow : UserControl
{
    private readonly Func<Task> _action;

    public PromoteRow(string title, string? description, string buttonText, Func<Task> action, string? icon = null,
        bool isFree = false)
    {
        _action = action;
        InitializeComponent();
        Icon.Text = icon;
        Icon.IsVisible = icon != null;
        TitleText.Text = title;
        DescriptionText.Text = description;
        DescriptionText.IsVisible = description != null;
        ButtonText.Text = buttonText;
        Chip.Classes.Add(isFree ? "flat-btn2" : "flat-premium");
    }

    public void LandFocus()
    {
        Row.LandFocus();
    }

    private async void OnClick(object? sender, RoutedEventArgs e)
    {
        try {
            await _action();
        }
        catch (Exception ex) {
            var host = this.FindHost();
            if (host != null)
                await host.ProcessError(ex, CancellationToken.None);
        }
    }
}
