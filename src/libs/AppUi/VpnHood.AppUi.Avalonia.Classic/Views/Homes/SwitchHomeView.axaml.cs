using Avalonia.Controls;
using Avalonia.Input;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

public partial class SwitchHomeView : HomePage
{
    protected override Control Backdrop => Ground;
    protected override Control TopLine => Header;
    protected override InputElement ConnectControl => ConnectButton;

    public SwitchHomeView(MainViewModel viewModel) : base(viewModel)
    {
        InitializeComponent();
    }
}
