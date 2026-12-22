using Avalonia.Controls;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class MenuView : UserControl, IPage
{
    private readonly DrawerView _menu;

    public MenuView(MainView host)
    {
        InitializeComponent();
        _menu = new DrawerView(host);
        _menu.Classes.Add("page");
        Content = _menu;
    }

    public void FocusDefault()
    {
        _menu.FocusDefault();
    }
}
