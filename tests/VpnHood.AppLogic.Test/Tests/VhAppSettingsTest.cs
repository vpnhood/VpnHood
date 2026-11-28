using System.Globalization;
using System.Reflection;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.AppUi.Common;

namespace VpnHood.AppLogic.Test.Tests;

// The settings the UI's pages show are the app's: a read of them or a save that failed is read again at the next state,
// as the configuration time a paired browser compares may not move.
[TestClass]
[DoNotParallelize] // VhApp is the process's one UI
public class VhAppSettingsTest : TestAppBase
{
    // the UI on the app, through an app API whose settings' read or save can fail as a lost request does
    private async Task<FailingAppApi> StartUi(VpnHoodApp app)
    {
        var api = app.Api;
        var appApi = FailingAppApi.Create(api.App);
        await VhApp.Init(new VpnHoodApi((IAppApi)appApi, api.VpnProfiles, api.Account, api.Billing, api.Intents,
            api.ProxyEndPoints, api.Starlink), TestCt);
        return appApi;
    }

    // the state took the new configuration time before the settings were read, so a read that failed was never tried
    // again until the configuration moved once more
    [TestMethod]
    public async Task A_failed_read_of_the_settings_is_tried_again_at_the_next_state()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var appApi = await StartUi(app);

        // another UI's change moves the configuration; the first read of it fails, and the state still shows
        app.UserSettings.DropQuic = !app.UserSettings.DropQuic;
        app.SettingsService.Save();
        appApi.IsGetInfoFailing = true;
        var reloads = 0;
        void OnStateReloaded(object? sender, EventArgs e) => reloads++;
        VhApp.StateReloaded += OnStateReloaded;
        try {
            try {
                await VhApp.ReloadState(TestCt);
            }
            catch (HttpRequestException) {
                // the read's failure, which kept the state from showing
            }

            Assert.AreEqual(1, reloads, "The state did not show.");
        }
        finally {
            VhApp.StateReloaded -= OnStateReloaded;
        }

        // the next state, with the same configuration time
        appApi.IsGetInfoFailing = false;
        await VhApp.ReloadState(TestCt);
        Assert.AreEqual(app.UserSettings.DropQuic, VhApp.UserSettings.DropQuic);
    }

    // a page's change went to the UI's copy before its save, so a save that never reached the app left the page
    // showing it, and the next state, whose configuration time had not moved, did not put it back
    [TestMethod]
    public async Task A_failed_save_of_the_settings_shows_the_apps_settings_again()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var appApi = await StartUi(app);
        var dropQuic = app.UserSettings.DropQuic;

        // the page's click, whose save is lost
        appApi.IsSetUserSettingsFailing = true;
        VhApp.UserSettings.DropQuic = !dropQuic;
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            VhApp.SaveUserSettings(VhApp.UserSettings, TestCt));

        appApi.IsSetUserSettingsFailing = false;
        await VhApp.ReloadState(TestCt);
        Assert.AreEqual(dropQuic, VhApp.UserSettings.DropQuic);
        Assert.AreEqual(dropQuic, app.UserSettings.DropQuic);
    }

    // A language picked in the OS's settings went into the app's settings unsaved, so the UI, whose configuration time
    // did not move, kept its older copy, and its next save, of anything, put the old language back, in the OS too
    [TestMethod]
    public async Task A_language_picked_in_the_os_stays_after_a_save_from_the_ui()
    {
        // the process's language, which the app sets, back as it was for the tests after this one
        var uiCulture = CultureInfo.CurrentUICulture;
        var defaultUiCulture = CultureInfo.DefaultThreadCurrentUICulture;
        try {
            var cultureProvider = new TestCultureProvider();
            var appOptions = TestAppHelper.CreateAppOptions();
            appOptions.CultureProvider = cultureProvider;
            await using var app = TestAppHelper.CreateClientApp(appOptions);
            await StartUi(app);

            // the person picks French for the app in the OS's settings, and comes back to it
            cultureProvider.SelectedCultures = ["fr"];
            AppUiContext.NotifyResumed();
            Assert.AreEqual("fr", app.UserSettings.CultureCode);

            // the UI's next beat, then a save of another setting from the UI
            await VhApp.ReloadState(TestCt);
            VhApp.UserSettings.DropQuic = !VhApp.UserSettings.DropQuic;
            await VhApp.SaveUserSettings(VhApp.UserSettings, TestCt);

            Assert.AreEqual("fr", app.UserSettings.CultureCode);
            CollectionAssert.AreEqual(new[] { "fr" }, cultureProvider.SelectedCultures);
        }
        finally {
            CultureInfo.CurrentUICulture = uiCulture;
            CultureInfo.DefaultThreadCurrentUICulture = defaultUiCulture;
        }
    }

    // the app's API, but for a settings' read or save that fails while asked to
    public class FailingAppApi : DispatchProxy
    {
        private IAppApi? _target;
        public bool IsGetInfoFailing { get; set; }
        public bool IsSetUserSettingsFailing { get; set; }

        public static FailingAppApi Create(IAppApi target)
        {
            var proxy = (FailingAppApi)(object)Create<IAppApi, FailingAppApi>();
            proxy._target = target;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (IsGetInfoFailing && targetMethod.Name == nameof(IAppApi.GetInfo))
                return Task.FromException<AppInfo>(new HttpRequestException("The read did not come back."));

            if (IsSetUserSettingsFailing && targetMethod.Name == nameof(IAppApi.SetUserSettings))
                return Task.FromException(new HttpRequestException("The save did not reach the app."));

            try {
                return targetMethod.Invoke(_target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null) {
                throw ex.InnerException;
            }
        }
    }
}
