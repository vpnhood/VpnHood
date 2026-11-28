using VpnHood.AppLogic.Abstractions;

namespace VpnHood.AppLogic.Test.Providers;

// The OS's languages for the app, where a test plays the person who picks one in the OS's settings
internal class TestCultureProvider : IAppCultureProvider
{
    public string[] SystemCultures { get; init; } = ["en"];
    public IReadOnlyList<string> AvailableCultures { get; set; } = ["en", "fr", "de"];
    public string[] SelectedCultures { get; set; } = [];
}
