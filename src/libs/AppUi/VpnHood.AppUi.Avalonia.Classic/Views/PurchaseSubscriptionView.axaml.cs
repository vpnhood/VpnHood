using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using VpnHood.AppUi.Common;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppLogic.Api.Billing;
using VpnHood.AppLogic.Api.Premium;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class PurchaseSubscriptionView : UserControl, IPage, IDisposable
{
    private readonly MainView _host;
    private readonly Guid? _vpnProfileId;
    private readonly List<(SubscriptionPlan Plan, ChoiceButton Button)> _planButtons = [];

    // the page's own work: a page left ends what has not reached the store's sheet yet
    private readonly CancellationTokenSource _lifetimeCancellationTokenSource = new();
    private bool _disposed;
    private AppPurchaseOptions? _options; // the catalog shown, as its load accepted it
    private int _optionsLoadCount; // the loads begun: only the newest shows its answer
    private bool _isLoading; // the newest load is under way
    private ApiError? _storeError; // why the store cannot sell, as the card's More info tells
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
        _ = LoadOptions(_lifetimeCancellationTokenSource.Token);
    }

    // The state's news only while the page is shown: one covered by another page, or dropped without its Dispose, as
    // under a view made again, follows nothing. Shown again, it looks once at the account, which may have changed
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_disposed)
            return;

        VhApp.StateReloaded += VhApp_StateReloaded;
        FollowAccountShown();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        VhApp.StateReloaded -= VhApp_StateReloaded;
        base.OnDetachedFromVisualTree(e);
    }

    private void VhApp_StateReloaded(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
            FollowAccountShown();
        else
            Dispatcher.UIThread.Post(FollowAccountShown);
    }

    // The account the page shows, followed, as a sign-in on another UI changes it: web plans priced for another account
    // go at once, never shown at the wrong price, and the catalog is loaded again, one load at a time. A store's plans
    // stay, priced by the store
    private void FollowAccountShown()
    {
        if (_disposed || _isLoading || _options is not { } options || IsPricedForAccountShown(options) ||
            options.SubscriptionPlans.All(x => x.CheckoutUrl == null))
            return;

        _ = LoadOptions(_lifetimeCancellationTokenSource.Token);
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

    // The catalog comes from the portal and nothing stands in for it: a failed load is only recoverable by loading
    // again, which the store-unavailable card offers. The catalog this load showed, or null where it failed, which it
    // has shown, or a newer load took over
    private async Task<AppPurchaseOptions?> LoadOptions(CancellationToken cancellationToken)
    {
        var loadNumber = ++_optionsLoadCount;
        _isLoading = true;
        LoadingPanel.IsVisible = true;
        OptionsPanel.IsVisible = false;
        try {
            var options = await LoadPricedOptions(loadNumber, cancellationToken);
            if (options != null) {
                _options = options;
                ShowOptions(options);
            }

            return options;
        }
        catch (Exception ex) {
            // a newer load shows the page, its failure included
            if (loadNumber != _optionsLoadCount)
                return null;

            // the plans shown before, with their retry, not a blank page; never another account's, whose place the
            // card takes, with its Retry
            if (_options is { } options && IsPricedForAccountShown(options))
                ShowOptions(options);
            else
                ShowLoadFailure(ex);

            await _host.ProcessError(ex, cancellationToken);
            return null;
        }
        finally {
            if (loadNumber == _optionsLoadCount) {
                _isLoading = false;
                LoadingPanel.IsVisible = false;
            }
        }
    }

    // The catalog of this load, priced for the account the page shows, or null where a newer load took over. One priced
    // for another is kept once the page has read the account, which may be behind the app's; else the load fails, as
    // after a sign-in in the moment of the ask, a rare race the card's Retry answers
    private async Task<AppPurchaseOptions?> LoadPricedOptions(int loadNumber, CancellationToken cancellationToken)
    {
        var profileId = _vpnProfileId ?? VhApp.VpnProfileId ??
                        throw new InvalidOperationException("VPN profile id is required.");

        var options = await VhApp.Api.VpnProfiles.GetPurchaseOptions(profileId, cancellationToken);
        if (loadNumber != _optionsLoadCount)
            return null;

        if (IsPricedForAccountShown(options))
            return options;

        await VhApp.LoadAccount(false, cancellationToken);
        if (loadNumber != _optionsLoadCount)
            return null;

        if (!IsPricedForAccountShown(options))
            throw new InvalidOperationException("The signed-in account changed while the plans were priced.");

        return options;
    }

    // a catalog with no plans holds nobody's prices
    private static bool IsPricedForAccountShown(AppPurchaseOptions options)
    {
        return options.SubscriptionPlans.Count == 0 || options.UserId == VhApp.Account?.UserId;
    }

    private void ShowOptions(AppPurchaseOptions options)
    {
        _storeError = options.StoreError;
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

    // A failed load with no catalog of the account shown to stand in: the store-unavailable card, with its Retry, and
    // no plans or selection
    private void ShowLoadFailure(Exception ex)
    {
        _options = null;
        _storeError = ex.ToApiError();
        Plans.Children.Clear();
        _planButtons.Clear();
        _selectedPlan = null;
        ShowSelection();
        OptionsPanel.IsVisible = true;
        StorePanel.IsVisible = false;
        StoreErrorCard.IsVisible = true;
        WebButton.IsVisible = false;
        CodeButton.IsVisible = false;
        RestoreButton.IsVisible = VhApp.Descriptor.IsAccountSupported;
        RestoreText.Text = VhApp.Account != null ? Strings.Current.RestorePurchase : Strings.Current.AlreadyPremium;
        FocusDefault();
    }

    // The plan again, from its own load's catalog, as the person signed in since sees it, selected; null where it is
    // gone, the load failed, which it has shown, or a newer load took over
    private async Task<SubscriptionPlan?> ReloadPlan(SubscriptionPlan plan, CancellationToken cancellationToken)
    {
        var options = await LoadOptions(cancellationToken);
        if (FindPlan(options, plan) is not { } reloadedPlan)
            return null;

        _selectedPlan = reloadedPlan;
        ShowSelection();
        return reloadedPlan;
    }

    // The plan chosen, as a catalog loaded since holds it: by its token and its period, as a catalog changed under a
    // token used again must not send a monthly choice to a yearly checkout
    private static SubscriptionPlan? FindPlan(AppPurchaseOptions? options, SubscriptionPlan plan)
    {
        return options?.SubscriptionPlans.FirstOrDefault(x => x.PlanToken == plan.PlanToken && x.Period == plan.Period);
    }

    // PurchaseByStore: the monthly plan is the base the others are discounted against
    private void ShowPlans(IReadOnlyList<SubscriptionPlan> plans)
    {
        var oneMonth = plans.FirstOrDefault(x => PlanPeriod.FindMonths(x.Period) == 1);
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
        if (_selectedPlan is { } selected) {
            // a store's words: a plan that is bought on a page of its own renews as that page says
            AutoRenewText.IsVisible = CancelText.IsVisible = selected.CheckoutUrl == null;
            AutoRenewText.Text = $"{Strings.Current.AutoRenewAt} {Format.Price(selected.CurrencySymbol, selected.BasePrice)}{PricePeriod(selected.Period)}";
        }
        PurchaseButton.IsEnabled = _selectedPlan != null;
    }

    private static string PlanTitle(string period)
    {
        return PlanPeriod.FindMonths(period) is { } months ? Format.PlanLength(months) : Strings.Current.UnknownError;
    }

    private static string PricePeriod(string period)
    {
        return PlanPeriod.FindMonths(period) is { } months ? Format.PricePeriod(months) : Strings.Current.UnknownError;
    }

    private double BasePriceOf(string period)
    {
        return _basePrice * (PlanPeriod.FindMonths(period) ?? 1);
    }

    // a plan priced above the monthly base shows no discount, and the monthly base none of its own
    private int DiscountPercent(SubscriptionPlan plan)
    {
        if (_basePrice <= 0 || (PlanPeriod.FindMonths(plan.Period) == 1 && plan.CurrentPrice.Equals(_basePrice)))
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
                    // a build whose only sign-in is the portal's password, as the website's, has its form in the dialog
                    if (VhApp.PrimaryProviderId == null && VhApp.HasPasswordSignIn) {
                        await _host.ShowDialog(new SignInDialog(_host), CancellationToken.None);
                        if (VhApp.Account == null)
                            return;
                    }
                    else
                        await _host.ViewModel.SignIn(onPurchase: true, CancellationToken.None);

                    if (IsAccountServed()) {
                        _host.Replace(new AccountView(_host));
                        await _host.ShowError(Strings.Current.HaveActiveSubscription, CancellationToken.None);
                        return;
                    }

                    // the catalog may have been loaded again during the sign-in: the plan as it stands in the one
                    // shown now, or nothing
                    if (FindPlan(_options, plan) is not { } currentPlan)
                        return;

                    plan = currentPlan;
                }

                // A web plan's price and checkout follow the signed-in person's currency: a plan read for another, as
                // before a sign-in here or through Restore, opened a checkout in the portal's default one. A load that
                // failed, which it has shown, or a plan gone from it opens nothing: the person sees the plans as they
                // stand
                if (plan.CheckoutUrl != null && VhApp.Account?.UserId != _options?.UserId) {
                    if (await ReloadPlan(plan, _lifetimeCancellationTokenSource.Token) is not { } reloadedPlan)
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

                // A plan sold on the web: its page, opened as any link is - a QR code for the phone on a TV - and only
                // from a page still shown. The store's purchase by the page's own token: a page left ends a purchase
                // that has not reached the store's sheet
                if (plan.CheckoutUrl is { } checkoutUrl) {
                    if (!_disposed)
                        await _host.OpenLink(checkoutUrl, Strings.Current.PurchaseViaWeb, CancellationToken.None);
                }
                else
                    await Purchase(new PurchaseParams { PlanToken = plan.PlanToken },
                        _lifetimeCancellationTokenSource.Token);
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
            // the message on the page that takes this one's place, whose leaving ends this one's token
            pending.Close();
            _host.Replace(new AccountView(_host));
            await _host.ShowError(Strings.Current.HaveActiveSubscription, CancellationToken.None);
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
            if (VhApp.Account?.UserId != _options?.UserId)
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
            await LoadOptions(_lifetimeCancellationTokenSource.Token);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnMoreInfoClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (_storeError is { } error)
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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        VhApp.StateReloaded -= VhApp_StateReloaded;
        _lifetimeCancellationTokenSource.TryCancel();
        _lifetimeCancellationTokenSource.Dispose();
    }
}
