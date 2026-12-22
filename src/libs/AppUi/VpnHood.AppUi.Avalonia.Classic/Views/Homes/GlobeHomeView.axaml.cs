using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using VpnHood.AppUi.Avalonia.Classic.Styles;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

public partial class GlobeHomeView : HomePage
{
    protected override Control Backdrop => Ground;
    protected override Control TopLine => Header;
    protected override InputElement ConnectControl => ConnectButton;

    public GlobeHomeView(MainViewModel viewModel) : base(viewModel)
    {
        InitializeComponent();
        LayoutRoot.Classes.Set("buttons", AppTheme.Settings == SettingsKind.Buttons);
    }

    private void OnProtocolClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new ProtocolsView(Host));
    }

    private void OnSplitTunnelingClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new SplitTunnelingView(Host));
    }
}
