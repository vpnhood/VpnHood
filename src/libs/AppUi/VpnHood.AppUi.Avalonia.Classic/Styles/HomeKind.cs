namespace VpnHood.AppUi.Avalonia.Classic.Styles;

// The home a look has, by the name its manifest gives it ("home"). Each is a page of its own (Views/Homes) on the same view
// model, with the same ways to the other pages.
public enum HomeKind
{
    // the circle, the button under it, and a row for each thing to choose
    Classic,

    // the world as a flat map, with a line from the person to their server
    Map,

    // the world as a globe, which turns to the server
    Globe,

    // one large switch
    Switch,

    // a tile for each thing, with the speed as it runs
    Cards
}
