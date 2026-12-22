using Avalonia;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

// What the host's drawer layer brings over the page (MainView.OpenDrawer): from the start edge, or from the page's foot.
public interface IDrawer
{
    bool IsFromFoot { get; }

    // the bars that it reaches under, in logical pixels
    void ApplySystemBars(Thickness systemBars);

    void FocusDefault();
}
