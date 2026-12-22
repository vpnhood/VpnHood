using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

public partial class CardsHomeView : HomePage
{
    protected override Control Backdrop => Ground;
    protected override Control TopLine => Header;
    protected override InputElement ConnectControl => ConnectButton;

    public CardsHomeView(MainViewModel viewModel) : base(viewModel)
    {
        InitializeComponent();
    }

    private void OnStatisticsClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new StatisticsView(Host));
    }
}
