using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Resources;
using VpnHood.AppUi.Avalonia.Classic.Styles;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class DrawerView : UserControl, IDrawer
{
    internal const string EngineUrl = "https://github.com/vpnhood/VpnHood";

    private readonly MainView _host;

    public bool IsFromFoot => false;

    public DrawerView(MainView host)
    {
        _host = host;
        InitializeComponent();

        var features = VhApp.Descriptor;
        var state = VhApp.State;
        // the product's logo, by the store path the head named; not the look's to choose
        AppImage.SetSource(Logo, features.LogoAssetPath);
        AppNameText.Text = features.AppName;
        // app.major.minor.build
        VersionText.Text = features.Version.ToString(3);

        PremiumItem.IsVisible = !VhApp.IsPremiumUser && VhApp.IsPremiumSupported && VhApp.CanGoPremium;
        AccountItem.IsVisible = features.IsAccountSupported;
        var account = VhApp.Account;
        AccountTitle.Text = account != null ? Strings.Current.Account : SignInLabel();
        AccountEmail.Text = account?.Email;
        AccountEmail.IsVisible = account?.Email != null;
        SettingsItem.IsVisible = AppTheme.Menu == MenuKind.Drawer; // the bar at the foot has it beside this menu
        DiagnoseItem.IsEnabled = state.CanDiagnose;
        // the updater is the capability signal: null exactly when no updater was configured
        UpdateItem.IsVisible = state.UpdaterStatus != null;
        // the product's links, each shown only where the app names it
        var links = features.Links;
        WhatsNewItem.IsVisible = links.WhatsNew != null;
        FeedbackItem.IsVisible = links.Feedback != null;
        PersonalServerItem.IsVisible = features.IsAddAccessKeySupported && links.PersonalServer != null; // one you add the key of
        WebsiteItem.IsVisible = links.Website != null;
        WebsiteText.Text = links.Website is { } websiteUrl ? GetWebsiteLabel(websiteUrl) : null;
        PrivacyItem.IsVisible = links.PrivacyPolicy != null;
        LinkedInItem.IsVisible = links.LinkedIn != null;
        FacebookItem.IsVisible = links.Facebook != null;
        InstagramItem.IsVisible = links.Instagram != null;
        XItem.IsVisible = links.X != null;
        SocialsRow.IsVisible = LinkedInItem.IsVisible || FacebookItem.IsVisible || InstagramItem.IsVisible || XItem.IsVisible;
        PoweredByItem.IsVisible = features.ShowPoweredBy;
        // the engine's name opens its page; a product's own words lead nowhere
        var isEngine = features.PoweredByText == null;
        PoweredByName.Text = features.PoweredByText ?? Strings.Current.VpnhoodEngine;
        PoweredByLinkMark.IsVisible = isEngine;
        PoweredByItem.IsHitTestVisible = isEngine;
        PoweredByItem.Focusable = isEngine;
        Foot.IsVisible = SocialsRow.IsVisible || PoweredByItem.IsVisible;
    }

    // The drawer reaches under the system bars as the pages do (MainView.ApplySystemBars): the header's
    // colour fills the status bar, the drawer's own the navigation bar, and what it holds keeps clear
    // of both. The heights in logical pixels.
    public void ApplySystemBars(Thickness systemBars)
    {
        HeaderContent.Margin = new Thickness(0, systemBars.Top, 0, 0);
        LayoutRoot.Margin = new Thickness(0, 0, 0, systemBars.Bottom);
    }

    // the website as people write it: its host, without "www."
    private static string GetWebsiteLabel(Uri websiteUrl)
    {
        var host = websiteUrl.Host;
        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    }

    // "Sign in with Google" for the one store method, plain "Sign in" with a chooser or none
    private static string SignInLabel()
    {
        var providerId = VhApp.PrimaryProviderId;
        if (providerId == null || VhApp.HasSignInChoice)
            return Strings.Current.SignIn;
        return providerId.ToLowerInvariant() switch {
            "google" => Strings.Current.SignInWithGoogle,
            "apple" => Strings.Current.SignInWithApple,
            _ => Strings.Current.SignIn
        };
    }

    public void FocusDefault()
    {
        var first = Items.Children.OfType<Button>().FirstOrDefault(x => x is { IsVisible: true, IsEnabled: true });
        first?.LandFocus();
    }

    private void OnPremiumClick(object? sender, RoutedEventArgs e)
    {
        _host.OpenFromMenu(new PurchaseSubscriptionView(_host, null));
    }

    private async void OnAccountClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Account != null) {
                _host.OpenFromMenu(new AccountView(_host));
                return;
            }

            _host.CloseDrawer();

            // The same rule the home and the paywall follow: where there is a choice of methods -
            // or only the portal's password, which is a choice of one - the dialog owns the sign
            // in. ViewModel.SignIn is the store's own method, and asking it of a build that has
            // none only ever produced "This build reports no sign-in method".
            if (VhApp.HasSignInChoice) {
                await _host.ShowDialog(new SignInDialog(_host), CancellationToken.None);
                return;
            }

            await _host.ViewModel.SignIn(onPurchase: false, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        _host.OpenFromMenu(new SettingsView(_host));
    }

    private async void OnDiagnoseClick(object? sender, RoutedEventArgs e)
    {
        try {
            _host.LeaveMenu();
            await _host.ViewModel.Diagnose(vpnProfileId: null, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnUpdateClick(object? sender, RoutedEventArgs e)
    {
        try {
            UpdateIcon.Text = Mdi.Loading;
            UpdateIcon.Classes.Add("spinner");
            UpdateItem.IsEnabled = false;
            try {
                await _host.ViewModel.CheckForUpdate(CancellationToken.None);
            }
            catch (Exception ex) {
                await _host.ProcessError(ex, CancellationToken.None);
            }
            finally {
                _host.LeaveMenu();
            }
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnWhatsNewClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Descriptor.Links.WhatsNew is { } url)
                await Open(url.AbsoluteUri, Strings.Current.WhatsNew, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnFeedbackClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Descriptor.Links.Feedback is { } url)
                await Open(url.AbsoluteUri, Strings.Current.SendFeedback, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnPersonalServerClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Descriptor.Links.PersonalServer is { } url)
                await Open(url.AbsoluteUri, Strings.Current.CreatePersonalServer, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnWebsiteClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Descriptor.Links.Website is { } url)
                await Open(url.AbsoluteUri, GetWebsiteLabel(url), CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnPrivacyClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Descriptor.Links.PrivacyPolicy is { } url)
                await Open(url.AbsoluteUri, Strings.Current.PrivacyPolicy, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private void OnCreditsClick(object? sender, RoutedEventArgs e)
    {
        _host.OpenFromMenu(new CreditsView(_host));
    }

    private async void OnLinkedInClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Descriptor.Links.LinkedIn is { } url)
                await Open(url.AbsoluteUri, "LinkedIn", CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnFacebookClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Descriptor.Links.Facebook is { } url)
                await Open(url.AbsoluteUri, "Facebook", CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnInstagramClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Descriptor.Links.Instagram is { } url)
                await Open(url.AbsoluteUri, "Instagram", CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnXClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Descriptor.Links.X is { } url)
                await Open(url.AbsoluteUri, "X", CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnPoweredByClick(object? sender, RoutedEventArgs e)
    {
        try {
            await Open(EngineUrl, Strings.Current.VpnhoodEngine, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async Task Open(string url, string title, CancellationToken cancellationToken)
    {
        _host.CloseDrawer();
        await _host.OpenLink(new Uri(url), title, cancellationToken);
    }
}
