using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppLogic.Api.Billing;
using VpnHood.AppLogic.Api.Premium;
using VpnHood.Net.Toolkit.ApiClients;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class PurchaseSubscriptionView : UserControl, IPage
{
    // the store's periods (GooglePlayBillingSubscriptionPeriods)
    private const string OneMonth = "P1M";
    private const string SixMonths = "P6M";
    private const string OneYear = "P1Y";

    private readonly MainView _host;
    private readonly Guid? _vpnProfileId;
    private readonly List<(SubscriptionPlan Plan, ChoiceButton Button)> _planButtons = [];
    private AppPurchaseOptions? _options;
    private string? _optionsUserId; // whose prices the options are: a web plan's follow the signed-in person's currency
    private SubscriptionPlan? _selectedPlan;
    private double _basePrice;

    public PurchaseSubscriptionView(MainView host, Guid? vpnProfileId)
    {
        _host = host;
        _vpnProfileId = vpnProfileId;
        InitializeComponent();
        // on a TV the header holds nothing and would only push the centred page down
        Header.IsVisible = !VhApp.IsTvUi;
        TermsLink.IsVisible = VhApp.Descriptor.Links.TermsOfUse != null;
        PrivacyLink.IsVisible = VhApp.Descriptor.Links.PrivacyPolicy != null;
        LinksDot.IsVisible = TermsLink.IsVisible && PrivacyLink.IsVisible;
        LinksRow.IsVisible = TermsLink.IsVisible || PrivacyLink.IsVisible;
        if (VhApp.IsTvUi)
            AddHandler(KeyDownEvent, OnTvKeyDown);
        _ = LoadOptions(CancellationToken.None);
    }

    // On a TV nothing takes the focus while the catalog loads: the carousel's arrows take none there.
    public void FocusDefault()
    {
        if (PurchaseButton.IsVisible && StorePanel.IsVisible) _planButtons.FirstOrDefault(x => x.Plan == _selectedPlan).Button?.LandFocus();
        else if (RetryButton.IsVisible && StoreErrorCard.IsVisible) RetryButton.LandFocus();
        else if (WebButton.IsVisible) WebButton.LandFocus();
        else if (CodeButton.IsVisible) CodeButton.LandFocus();
        else if (RestoreButton.IsVisible) RestoreButton.LandFocus();
        else Header.FocusBack();
    }

    // A remote's Left and Right slide the carousel wherever they move no focus - the documents'
    // links are the only row here with a neighbour to either side.
    private void OnTvKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right))
            return;

        var direction = e.Key == Key.Left ? NavigationDirection.Left : NavigationDirection.Right;
        if (TopLevel.GetTopLevel(this)?.FocusManager.FindNextElement(direction) != null)
            return;

        Carousel.SlideToward(direction);
        e.Handled = true;
    }

    // The catalog comes from the portal and nothing stands in for it: a failed load is only
    // recoverable by loading again, which the store-unavailable card offers.
    private async Task LoadOptions(CancellationToken cancellationToken)
    {
        LoadingPanel.IsVisible = true;
        OptionsPanel.IsVisible = false;
        try {
            var profileId = _vpnProfileId ?? VhApp.VpnProfileId ?? throw new InvalidOperationException("VPN profile id is required.");
            var userId = VhApp.Account?.UserId;
            _options = await VhApp.Api.VpnProfiles.GetPurchaseOptions(profileId, cancellationToken);
            _optionsUserId = userId;
            ShowOptions(_options);
        }
        catch (Exception ex) {
            await _host.ProcessError(ex, cancellationToken);
        }
        finally {
            LoadingPanel.IsVisible = false;
        }
    }

    private void ShowOptions(AppPurchaseOptions options)
    {
        OptionsPanel.IsVisible = true;
        StorePanel.IsVisible = options.IsStoreAvailable;
        StoreErrorCard.IsVisible = options is { IsStoreAvailable: false, StoreError: not null };
        WebButton.IsVisible = options.PurchaseUrl != null && MainView.IsExternalLinkUsable;
        CodeButton.IsVisible = options.CanGoPremiumByCode;
        RestoreButton.IsVisible = VhApp.Descriptor.IsAccountSupported;
        RestoreText.Text = VhApp.Account != null ? Strings.Current.RestorePurchase : Strings.Current.AlreadyPremium;
        if (options.IsStoreAvailable)
            ShowPlans(options.SubscriptionPlans);
        FocusDefault();
    }

    // The options again, as the person signed in since sees them, with the plan they chose selected; null where it is
    // gone, or the load failed, which the load has shown, its options then the ones before it
    private async Task<SubscriptionPlan?> ReloadPlan(SubscriptionPlan plan, CancellationToken cancellationToken)
    {
        var options = _options;
        await LoadOptions(cancellationToken);
        if (ReferenceEquals(_options, options)) {
            // the load failed, which it has shown: the plans as they were, with their retry, not a blank page
            if (options != null)
                ShowOptions(options);

            return null;
        }

        var reloadedPlan = _options?.SubscriptionPlans.FirstOrDefault(x => x.PlanToken == plan.PlanToken);
        if (reloadedPlan == null)
            return null;

        _selectedPlan = reloadedPlan;
        ShowSelection();
        return reloadedPlan;
    }

    // PurchaseByStore: the monthly plan is the base the others are discounted against
    private void ShowPlans(IReadOnlyList<SubscriptionPlan> plans)
    {
        var oneMonth = plans.FirstOrDefault(x => x.Period == OneMonth);
        _basePrice = oneMonth?.BasePrice ?? 0;
        _selectedPlan = oneMonth ?? plans.FirstOrDefault();

        Plans.Children.Clear();
        _planButtons.Clear();
        foreach (var plan in plans) {
            var button = BuildPlanButton(plan);
            _planButtons.Add((plan, button));
            Plans.Children.Add(button);
        }
        ShowSelection();
    }

    private ChoiceButton BuildPlanButton(SubscriptionPlan plan)
    {
        var s = Strings.Current;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = PlanTitle(plan.Period), VerticalAlignment = VerticalAlignment.Center };
        title.Classes.Add("body-medium");
        titleRow.Children.Add(title);
        var discount = DiscountPercent(plan);
        if (discount > 0) {
            var chip = new Border { Child = new TextBlock { Text = $"-{discount}%" } };
            chip.Classes.Add("chip");
            chip.Classes.Add("flat-enable-premium");
            chip.Classes.Add("comfortable");
            titleRow.Children.Add(chip);
        }
        row.Children.Add(titleRow);

        var priceColumn = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Spacing = 2 };
        if (discount > 0) {
            var basePrice = new TextBlock {
                Text = Format.Price(plan.CurrencySymbol, BasePriceOf(plan.Period)),
                TextDecorations = TextDecorations.Strikethrough,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            basePrice.Classes.Add("body-small");
            basePrice.Classes.Add("disabled");
            priceColumn.Children.Add(basePrice);
        }
        var priceRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        var price = new TextBlock { Text = Format.Price(plan.CurrencySymbol, plan.CurrentPrice), VerticalAlignment = VerticalAlignment.Center };
        price.Classes.Add("body-large");
        var period = new TextBlock { Text = PricePeriod(plan.Period), VerticalAlignment = VerticalAlignment.Center };
        period.Classes.Add("body-small");
        period.Classes.Add("disabled");
        priceRow.Children.Add(price);
        priceRow.Children.Add(period);
        priceColumn.Children.Add(priceRow);
        Grid.SetColumn(priceColumn, 1);
        row.Children.Add(priceColumn);

        var button = new ChoiceButton { Content = row };
        button.Classes.Add("plan");
        button.Click += (_, _) => {
            _selectedPlan = plan;
            ShowSelection();
        };
        _ = s;
        return button;
    }

    private void ShowSelection()
    {
        foreach (var (plan, button) in _planButtons) {
            button.IsChecked = plan == _selectedPlan;
            button.Classes.Set("selected", button.IsChecked);
        }
        if (_selectedPlan is { } selected)
            AutoRenewText.Text = $"{Strings.Current.AutoRenewAt} {Format.Price(selected.CurrencySymbol, selected.BasePrice)}{PricePeriod(selected.Period)}";
        PurchaseButton.IsEnabled = _selectedPlan != null;
    }

    private static string PlanTitle(string period)
    {
        return period switch {
            OneMonth => Strings.Current._1Month,
            SixMonths => Strings.Current._6Months,
            OneYear => Strings.Current._1Year,
            _ => Strings.Current.UnknownError
        };
    }

    private static string PricePeriod(string period)
    {
        return period switch {
            OneMonth => Strings.Current.PerMonth,
            SixMonths => Strings.Current.Per6Months,
            OneYear => Strings.Current.PerYear,
            _ => Strings.Current.UnknownError
        };
    }

    private double BasePriceOf(string period)
    {
        return period switch {
            SixMonths => _basePrice * 6,
            OneYear => _basePrice * 12,
            _ => _basePrice
        };
    }

    // a plan priced above the monthly base shows no discount, and the monthly base none of its own
    private int DiscountPercent(SubscriptionPlan plan)
    {
        if (_basePrice <= 0 || (plan.Period == OneMonth && plan.CurrentPrice.Equals(_basePrice)))
            return 0;
        var basePrice = BasePriceOf(plan.Period);
        return Math.Max(0, (int)Math.Round((basePrice - plan.CurrentPrice) / basePrice * 100));
    }

    // ---- the store purchase ----

    // Is the signed-in account already served - a store subscription, or the code the backend chose
    // for it? Asked after signing in, before the store's sheet: after it the money has moved.
    private static bool IsAccountServed()
    {
        var account = VhApp.Account;
        return account?.Subscription != null || account?.AccessCodeInfo != null;
    }

    private async void OnPurchaseClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (_selectedPlan is not { } plan)
                return;

            try {
                if (VhApp.Account == null) {
                    await _host.ViewModel.SignIn(onPurchase: true, CancellationToken.None);
                    if (IsAccountServed()) {
                        _host.Replace(new AccountView(_host));
                        await _host.ShowError(Strings.Current.HaveActiveSubscription, CancellationToken.None);
                        return;
                    }

                }

                // A web plan's price and checkout follow the signed-in person's currency: a plan read for another, as
                // before a sign-in here or through Restore, opened a checkout in the portal's default one. A load that
                // failed, which it has shown, or a plan gone from it opens nothing: the person sees the plans as they
                // stand
                if (plan.CheckoutUrl != null && VhApp.Account?.UserId != _optionsUserId) {
                    if (await ReloadPlan(plan, CancellationToken.None) is not { } reloadedPlan)
                        return;

                    plan = reloadedPlan;
                }

                // A web plan's checkout is the portal's, which nothing here stops from charging a second time: an account
                // served already, as after a Restore on this page, goes to its account page, as at a sign-in above
                if (plan.CheckoutUrl != null && IsAccountServed()) {
                    _host.Replace(new AccountView(_host));
                    await _host.ShowError(Strings.Current.HaveActiveSubscription, CancellationToken.None);
                    return;
                }

                // a plan sold on the web: its page, opened as any link is - a QR code for the phone on a TV
                if (plan.CheckoutUrl is { } checkoutUrl)
                    await _host.OpenLink(checkoutUrl, Strings.Current.PurchaseViaWeb, CancellationToken.None);
                else
                    await Purchase(new PurchaseParams { PlanToken = plan.PlanToken }, CancellationToken.None);
            }
            catch (Exception ex) {
                await _host.ProcessError(ex, CancellationToken.None);
            }
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async Task Purchase(PurchaseParams purchaseParams, CancellationToken cancellationToken)
    {
        if (!VhApp.Descriptor.IsBillingSupported)
            throw new InvalidOperationException("Billing service is not available.");
        var pending = new PendingDialog();
        _ = _host.ShowDialog(pending, cancellationToken);
        try {
            await VhApp.Api.Billing.Purchase(purchaseParams, cancellationToken);
            await VhApp.LoadAccount(false, cancellationToken);
            await _host.ViewModel.ReloadInfo(cancellationToken);
            pending.Close();

            // Congratulate only what the refreshed account confirms: the store can answer with a
            // stale transaction whose entitlement has since expired.
            if (IsAccountServed())
                await _host.ShowDialog(new PurchaseCompleteDialog(_host), cancellationToken);
            else
                await _host.ShowError(Strings.Current.RestoredPurchaseExpiredMsg, cancellationToken);
        }
        catch (Exception ex) when (ex.ToApiError().TypeName == "AlreadyExistsException") {
            pending.Close();
            _host.Replace(new AccountView(_host));
            await _host.ShowError(Strings.Current.HaveActiveSubscription, cancellationToken);
        }
        finally {
            pending.Close();
        }
    }

    // ---- restoring a premium already owned ----

    private async void OnRestoreClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Account == null && VhApp.HasSignInChoice) {
                // the dialog owns the sign-in; the restore goes on once there is an account
                await _host.ShowDialog(new SignInDialog(_host), CancellationToken.None);
                if (VhApp.Account == null)
                    return;
            }
            await Restore(CancellationToken.None);
        }
        catch (Exception ex) {
            await _host.ProcessError(ex, CancellationToken.None);
        }
    }

    private async Task Restore(CancellationToken cancellationToken)
    {
        var pending = new PendingDialog();
        _ = _host.ShowDialog(pending, cancellationToken);
        try {
            if (VhApp.Account == null) {
                try {
                    await _host.ViewModel.SignIn(onPurchase: true, cancellationToken);
                }
                catch (Exception ex) when (ex.ToApiError().TypeName == "NoCredentialException") {
                    throw new Exception(Strings.Current.GooglePlayLoginNoCredentialError);
                }
            }

            // a build with no store has nothing to ask; signing in and reading the account is the
            // whole of the restore there
            var restored = VhApp.Descriptor.IsBillingSupported
                && await VhApp.Api.Billing.RestorePurchase(cancellationToken);
            await VhApp.LoadAccount(false, cancellationToken);
            await _host.ViewModel.ReloadInfo(cancellationToken);

            // the cards in the signed-in person's currency, as a web plan's checkout will be
            if (VhApp.Account?.UserId != _optionsUserId)
                await LoadOptions(cancellationToken);

            // "am I premium again?" is the question, and the refreshed account the only witness;
            // the wait is over before the answer is shown
            var isServed = IsAccountServed();
            pending.Close();
            if (isServed)
                await _host.ShowDialog(new PurchaseCompleteDialog(_host), cancellationToken);
            else if (restored)
                await _host.ShowError(Strings.Current.RestoredPurchaseExpiredMsg, cancellationToken);
            else
                await _host.ShowError(Strings.Current.NoPurchaseToRestore, cancellationToken);
        }
        finally {
            pending.Close();
        }
    }

    // ---- the rest ----

    private async void OnRetryClick(object? sender, RoutedEventArgs e)
    {
        try {
            await LoadOptions(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnMoreInfoClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (_options?.StoreError is { } error)
                await _host.ShowError(error.Message, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnWebClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (_options?.PurchaseUrl is { } url)
                await _host.OpenLink(url, Strings.Current.PurchaseViaWeb, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnCodeClick(object? sender, RoutedEventArgs e)
    {
        try {
            await _host.ShowDialog(new PremiumCodeDialog(_host), CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnTermsClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Descriptor.Links.TermsOfUse is { } url)
                await _host.OpenLink(url, Strings.Current.TermsOfUse, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnPrivacyClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Descriptor.Links.PrivacyPolicy is { } url)
                await _host.OpenLink(url, Strings.Current.PrivacyPolicy, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }
}
