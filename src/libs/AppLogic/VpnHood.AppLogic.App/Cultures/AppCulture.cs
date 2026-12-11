using System.Globalization;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.App.Settings;
using VpnHood.AppLogic.App.Utils;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Cultures;

// The app's language where the OS keeps one for the app too, as Android's and iOS's settings do: a choice made on
// either side reaches the other. The OS's is read at the start and at each resume; the app's goes to the OS as the
// settings apply.
internal sealed class AppCulture(IAppCultureProvider cultureProvider, AppSettingsService settingsService)
{
    private CultureInfo? _systemUiCulture;
    private string? _osCultureCode; // as last read from the OS: a setting that differs was changed in the app

    // read at each use: a UI's save puts new ones in place
    private UserSettings UserSettings => settingsService.UserSettings;

    public CultureInfo SystemUiCulture =>
        _systemUiCulture ??
        new CultureInfo(cultureProvider.SystemCultures.FirstOrDefault() ?? CultureInfo.InstalledUICulture.Name);

    public void ReadOsCulture()
    {
        var cultureCode = UserSettings.CultureCode;
        VhInvoker.TryInvoke("read the language the OS has for the app", LogLevel.Warning, Init);

        // A language chosen in the OS's settings is saved, so the configuration moves and every UI reads the settings
        // again: one that saved its older copy put the old language back, and in the OS's settings too
        if (UserSettings.CultureCode != cultureCode)
            VhInvoker.TryInvoke("save the language the OS has for the app", LogLevel.Warning, settingsService.Save);
    }

    public void ApplySettings()
    {
        // sync culture to app settings: only a change made here, as settings also apply with nothing
        // changed, for one each time Android makes a new activity, and that must not undo the OS's
        if (UserSettings.CultureCode != _osCultureCode)
            cultureProvider.SelectedCultures = UserSettings.CultureCode != null ? [UserSettings.CultureCode] : [];

        Init();
    }

    private void Init()
    {
        // find the first available culture that matches with the system culture
        _systemUiCulture = cultureProvider.GetBestCultureInfo();

        // set default culture
        var firstSelected = cultureProvider.SelectedCultures.FirstOrDefault();
        var selectedCulture = firstSelected != null
            ? cultureProvider.ToAvailableCulture(new CultureInfo(firstSelected))
            : null;

        CultureInfo.CurrentUICulture = selectedCulture ?? _systemUiCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture;

        // sync UserSettings from the System App Settings
        _osCultureCode = selectedCulture?.Name;
        UserSettings.CultureCode = _osCultureCode;
    }
}
