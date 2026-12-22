using Avalonia.Controls;
using Avalonia.Input;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;
using VpnHood.AppUi.Avalonia.Classic.Views.Homes;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class HomeView : HomePage
{
    protected override Control Backdrop => BodyBg;
    protected override Control TopLine => Header;
    protected override InputElement ConnectControl => ConnectButton;

    public HomeView(MainViewModel viewModel) : base(viewModel)
    {
        InitializeComponent();
    }
}
