using Avalonia.Controls;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

// A part that every home has, each in its own place: it reads the view model of the page it stands on, and leads to the other
// pages through that one's host.
public abstract class HomePart : UserControl
{
    protected MainViewModel ViewModel => DataContext as MainViewModel ??
                                         throw new InvalidOperationException($"A {GetType().Name} stands on no home.");

    protected MainView Host => ViewModel.Host ?? throw new InvalidOperationException("The home has no host yet.");
}
