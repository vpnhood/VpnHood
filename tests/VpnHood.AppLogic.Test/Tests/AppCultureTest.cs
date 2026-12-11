using System.Globalization;
using VpnHood.AppLogic.Abstractions;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.App.Cultures;
using VpnHood.AppLogic.App.Settings;
using VpnHood.AppLogic.App.Utils;
using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.Test.Tests;

// The app's language where the OS keeps it too, as Android's and iOS's settings do: a choice made on
// either side reaches the other.
[TestClass]
[DoNotParallelize] // a resume reaches every app in the process, and these read the language it takes
public class AppCultureTest : TestAppBase
{
    private sealed class OsCultureProvider : IAppCultureProvider
    {
        public string[] SystemCultures { get; set; } = ["en-US"];
        public IReadOnlyList<string> AvailableCultures { get; set; } = ["de", "en", "pt", "pt-BR", "zh"];
        public string[] SelectedCultures { get; set; } = [];
    }

    [TestMethod]
    public async Task A_language_chosen_in_the_OS_survives_the_app_starting()
    {
        var provider = new OsCultureProvider { SelectedCultures = ["de"] };
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.CultureProvider = provider;

        await using var app = TestAppHelper.CreateClientApp(appOptions);

        CollectionAssert.AreEqual(new[] { "de" }, provider.SelectedCultures);
        Assert.AreEqual("de", app.UserSettings.CultureCode);
    }

    [TestMethod]
    public async Task A_language_chosen_in_the_OS_while_the_app_runs_comes_on_resume()
    {
        var provider = new OsCultureProvider();
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.CultureProvider = provider;
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        provider.SelectedCultures = ["de"];
        AppUiContext.NotifyResumed();
        Assert.AreEqual("de", app.UserSettings.CultureCode);

        // and saving any other setting no longer writes the old language over it
        await app.Api.App.SetUserSettings(app.UserSettings, TestCt);
        CollectionAssert.AreEqual(new[] { "de" }, provider.SelectedCultures);
    }

    // Android makes a new activity for it, whose UI configures the app before the resume comes.
    [TestMethod]
    public async Task A_language_chosen_in_the_OS_survives_settings_applying_with_nothing_changed()
    {
        var provider = new OsCultureProvider { SelectedCultures = ["fr"], AvailableCultures = ["de", "en", "fr"] };
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.CultureProvider = provider;
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        provider.SelectedCultures = ["de"];
        app.UpdateUi();

        CollectionAssert.AreEqual(new[] { "de" }, provider.SelectedCultures);
        Assert.AreEqual("de", app.UserSettings.CultureCode);
    }

    [TestMethod]
    public async Task System_default_chosen_in_the_OS_clears_the_language()
    {
        var provider = new OsCultureProvider { SelectedCultures = ["de"] };
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.CultureProvider = provider;
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        provider.SelectedCultures = [];
        AppUiContext.NotifyResumed();

        Assert.IsNull(app.UserSettings.CultureCode);
    }

    [TestMethod]
    public async Task A_language_chosen_in_the_app_reaches_the_OS()
    {
        var provider = new OsCultureProvider();
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.CultureProvider = provider;
        await using var app = TestAppHelper.CreateClientApp(appOptions);

        app.UserSettings.CultureCode = "zh";
        await app.Api.App.SetUserSettings(app.UserSettings, TestCt);
        CollectionAssert.AreEqual(new[] { "zh" }, provider.SelectedCultures);

        app.UserSettings.CultureCode = null;
        await app.Api.App.SetUserSettings(app.UserSettings, TestCt);
        Assert.IsEmpty(provider.SelectedCultures);
    }

    [TestMethod]
    public async Task A_language_as_the_OS_names_it_becomes_the_apps()
    {
        var provider = new OsCultureProvider { SelectedCultures = ["zh-Hans-US"] };
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.CultureProvider = provider;

        await using var app = TestAppHelper.CreateClientApp(appOptions);

        Assert.AreEqual("zh", app.UserSettings.CultureCode);
    }

    [TestMethod]
    public void The_OS_language_reaches_the_settings_in_one_save_and_the_apps_reaches_the_OS()
    {
        var provider = new OsCultureProvider { SelectedCultures = ["de"] };
        var settingsService = CreateSettingsService();
        var saveCount = 0;
        settingsService.BeforeSave += (_, _) => saveCount++;
        var appCulture = new AppCulture(provider, settingsService);

        // the OS's, saved once, and read again with nothing changed saves nothing
        appCulture.ReadOsCulture();
        appCulture.ReadOsCulture();
        Assert.AreEqual("de", settingsService.UserSettings.CultureCode);
        Assert.AreEqual(1, saveCount);
        Assert.AreEqual("de", CultureInfo.CurrentUICulture.Name);
        Assert.AreEqual("de", CultureInfo.DefaultThreadCurrentUICulture?.Name);

        // the app's, to the OS
        settingsService.UserSettings.CultureCode = "pt";
        appCulture.ApplySettings();
        CollectionAssert.AreEqual(new[] { "pt" }, provider.SelectedCultures);
        Assert.AreEqual("pt", CultureInfo.CurrentUICulture.Name);
        Assert.AreEqual("pt", CultureInfo.DefaultThreadCurrentUICulture?.Name);

        // cleared in the app: the OS's choice goes too, and the system's language is the app's
        settingsService.UserSettings.CultureCode = null;
        appCulture.ApplySettings();
        Assert.IsEmpty(provider.SelectedCultures);
        Assert.AreEqual("en", appCulture.SystemUiCulture.Name);
        Assert.AreEqual("en", CultureInfo.DefaultThreadCurrentUICulture?.Name);
    }

    [TestMethod]
    public void Settings_applying_with_nothing_changed_in_the_app_keep_the_OS_language()
    {
        var provider = new OsCultureProvider { SelectedCultures = ["de"] };
        var settingsService = CreateSettingsService();
        var appCulture = new AppCulture(provider, settingsService);
        appCulture.ReadOsCulture();

        // chosen in the OS since the last read, before the resume reads it
        provider.SelectedCultures = ["pt"];
        appCulture.ApplySettings();

        CollectionAssert.AreEqual(new[] { "pt" }, provider.SelectedCultures);
        Assert.AreEqual("pt", settingsService.UserSettings.CultureCode);
    }

    [TestMethod]
    public void The_nearest_language_is_the_one_with_words()
    {
        IAppCultureProvider provider = new OsCultureProvider();

        Assert.AreEqual("zh", provider.ToAvailableCulture(new CultureInfo("zh-Hans-US")).Name);
        Assert.AreEqual("de", provider.ToAvailableCulture(new CultureInfo("de-US")).Name);
        Assert.AreEqual("pt-BR", provider.ToAvailableCulture(new CultureInfo("pt-BR")).Name);
        Assert.AreEqual("pt", provider.ToAvailableCulture(new CultureInfo("pt-PT")).Name);
        Assert.AreEqual("ja-JP", provider.ToAvailableCulture(new CultureInfo("ja-JP")).Name);
    }

    // settings of their own, with no app to apply them
    private AppSettingsService CreateSettingsService()
    {
        var storagePath = Path.Combine(TestAppHelper.WorkingPath, "settings_" + Guid.CreateVersion7());
        Directory.CreateDirectory(storagePath);
        return new AppSettingsService(new Storage(new FileSystemStorageProvider(), storagePath),
            remoteSettingsUrl: null);
    }
}
