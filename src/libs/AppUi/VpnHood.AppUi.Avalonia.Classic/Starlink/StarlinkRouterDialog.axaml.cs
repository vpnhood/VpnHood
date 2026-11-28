using Avalonia.Interactivity;
using VpnHood.AppLogic.Api.Starlink;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;

namespace VpnHood.AppUi.Avalonia.Classic.Starlink;

public partial class StarlinkRouterDialog : DialogBase
{
    // the router picked now, if it is among them, is the one marked and the one the focus lands on
    public StarlinkRouterDialog(IReadOnlyList<MikroTikRouterInfo> routers, MikroTikRouterInfo? pickedRouter)
    {
        InitializeComponent();
        foreach (var router in routers) {
            var row = new OptionRow {
                Title = MikroTikRouterText.Title(router),
                Description = MikroTikRouterText.Description(router),
                IsChecked = MikroTikRouterText.IsSame(router, pickedRouter)
            };
            row.Clicked += (_, _) => {
                SelectedRouter = router;
                Close(true);
            };
            RoutersPanel.Children.Add(row);
        }
    }

    public MikroTikRouterInfo? SelectedRouter { get; private set; }

    public override void FocusDefault()
    {
        var rows = RoutersPanel.Children.OfType<OptionRow>().ToArray();
        if ((rows.FirstOrDefault(x => x.IsChecked) ?? rows.FirstOrDefault()) is { } row)
            row.LandFocus();
        else
            CancelButton.LandFocus();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
