using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

public partial class MapHomeView : HomePage
{
    protected override Control Backdrop => Map;
    protected override Control TopLine => Header;
    protected override InputElement ConnectControl => ConnectButton;

    public MapHomeView(MainViewModel viewModel) : base(viewModel)
    {
        InitializeComponent();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != PaddingProperty)
            return;

        SheetFoot.Height = Padding.Bottom;
        SheetFoot.Margin = new Thickness(-Padding.Left, 0, -Padding.Right, -Padding.Bottom);
    }
}
