namespace VpnHood.AppUi.Avalonia.Classic.Styles;

// Where a look has the app's menu, by the name its manifest gives it ("menu"). A TV has neither: its home leads to a phone.
public enum MenuKind
{
    // behind a button in the home's header, from the start edge
    Drawer,

    // a bar at the foot of the home and of the pages it leads to
    Bottom
}
