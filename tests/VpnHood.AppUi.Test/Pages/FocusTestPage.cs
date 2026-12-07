using Avalonia.Controls;
using Avalonia.Input;
using VpnHood.AppUi.Avalonia.Classic.Views;

namespace VpnHood.AppUi.Test.Pages;

// A page of two buttons whose default is the first, for a test of where the focus goes.
public sealed class FocusTestPage : UserControl, IPage
{
    public Button First { get; } = new() { Content = "First" };
    public Button Second { get; } = new() { Content = "Second" };

    public FocusTestPage()
    {
        Content = new StackPanel { Children = { First, Second } };
    }

    public void FocusDefault()
    {
        First.Focus(NavigationMethod.Directional);
    }
}
