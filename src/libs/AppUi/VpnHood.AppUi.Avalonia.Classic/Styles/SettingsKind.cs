namespace VpnHood.AppUi.Avalonia.Classic.Styles;

// How a look's home shows the settings it leads to - the server or the location, the countries and the apps split, the
// protocol - by the name its manifest gives it ("settings"). The pages behind them are the same with all.
public enum SettingsKind
{
    // a row for each
    Rows,

    // a card for the server or the location, and a tile for each of the others
    Buttons,

    // the server or the location alone, and the others in a drawer pulled up from the page's foot. A TV has the rows instead:
    // a remote has nothing to pull
    Drawer
}
