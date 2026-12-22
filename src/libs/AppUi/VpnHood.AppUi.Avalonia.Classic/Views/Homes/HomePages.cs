using VpnHood.AppUi.Avalonia.Classic.Styles;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

// the home of the look that is drawn
internal static class HomePages
{
    public static HomePage Create(MainViewModel viewModel)
    {
        return AppTheme.Home switch {
            HomeKind.Classic => new HomeView(viewModel),
            HomeKind.Map => new MapHomeView(viewModel),
            HomeKind.Globe => new GlobeHomeView(viewModel),
            HomeKind.Switch => new SwitchHomeView(viewModel),
            HomeKind.Cards => new CardsHomeView(viewModel),
            _ => throw new NotSupportedException($"This UI has no home of the kind {AppTheme.Home}.")
        };
    }
}
