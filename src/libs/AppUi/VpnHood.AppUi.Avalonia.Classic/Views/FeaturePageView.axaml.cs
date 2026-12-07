using Avalonia.Controls;
using Avalonia.Interactivity;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Resources;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class FeaturePageView : UserControl, IPage
{
    private readonly MainView _host;
    private readonly Func<CancellationToken, Task>? _action;
    private readonly Func<bool, CancellationToken, Task>? _switchAction;
    private readonly List<(FeaturePageChoice Choice, OptionRow Row)> _choiceRows = [];

    public FeaturePageView(MainView host, FeaturePageOptions options)
    {
        _host = host;
        _action = options.Action;
        _switchAction = options.SwitchAction;
        InitializeComponent();

        Header.SetLargeTitle(TitleText, options.Title);
        DescriptionText.Text = options.Description;
        DescriptionText.IsVisible = options.Description != null;
        AppImage.SetSource(FeatureImage, AppAssets.ImagePath(options.Image));
        // shorter on a TV: 240px of art above the controls is a third of a 720 panel; and shorter on a Choice page,
        // whose levels would otherwise start below a phone's first screen
        FeatureImage.MaxHeight = options.Kind == FeaturePageKind.Choice ? 120 : VhApp.IsTvUi ? 140 : 240;

        switch (options.Kind) {
            case FeaturePageKind.CloakMode:
                CloakCard.IsVisible = true;
                OkButton.IsVisible = options.IsPrompt;
                Header.IsBackVisible = !options.IsPrompt;
                RichText.Apply(CloakText1, Strings.Current.CloakModeDesc1);
                break;

            case FeaturePageKind.Switch when !options.IsPremium || VhApp.IsPremiumUser:
                SwitchItem.IsVisible = true;
                SwitchItem.Title = options.SwitchTitle ?? "";
                SwitchItem.Description = options.SwitchDescription;
                SwitchItem.IsOn = options.IsSwitchOn;
                break;

            case FeaturePageKind.Choice when !options.IsPremium || VhApp.IsPremiumUser:
                ChoiceCard.IsVisible = true;
                foreach (var choice in options.Choices) {
                    var row = new OptionRow {
                        Title = choice.Title,
                        Description = choice.Description,
                        IsChecked = choice.IsChosen
                    };
                    row.Clicked += (_, _) => Choose(choice, CancellationToken.None).Forget("Could not apply the choice.");
                    _choiceRows.Add((choice, row));
                    ChoiceRows.Children.Add(row);
                }
                ChoiceNoteText.Text = options.ChoiceNote;
                ChoiceNoteText.IsVisible = options.ChoiceNote != null;
                break;

            case FeaturePageKind.Switch or FeaturePageKind.Choice:
                PremiumCard.IsVisible = true;
                break;

            case FeaturePageKind.PrivateDnsError when !VhApp.IsPremiumUser:
                PrivateDnsCard.IsVisible = true;
                var isCustomized = VhApp.IsPrivateDnsCustomized(VhApp.State);
                TurnOffButton.IsVisible = isCustomized;
                OrRow.IsVisible = isCustomized;
                break;

            default:
                if (!options.IsPremium || VhApp.IsPremiumUser) {
                    StepsCard.IsVisible = options.Steps.Count > 0 || options.IsActionAvailable || options.ShowSkip;
                    var number = 1;
                    foreach (var step in options.Steps) {
                        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                        var index = new TextBlock { Text = $"{number++}." };
                        index.Classes.Add("step-number");
                        var text = new TextBlock();
                        text.Classes.Add("step");
                        RichText.Apply(text, step);
                        Grid.SetColumn(text, 1);
                        row.Children.Add(index);
                        row.Children.Add(text);
                        Steps.Children.Add(row);
                    }
                    ActionButton.IsVisible = options.IsActionAvailable;
                    ActionButton.Content = options.ButtonText;
                    SkipButton.IsVisible = options.ShowSkip;
                }
                else {
                    PremiumCard.IsVisible = true;
                }
                break;
        }
    }

    public void FocusDefault()
    {
        if (ActionButton.IsVisible) ActionButton.LandFocus();
        else if (SwitchItem.IsVisible) SwitchItem.FindFirstButton()?.LandFocus();
        else if (ChoiceCard.IsVisible && _choiceRows.Count > 0)
            (_choiceRows.FirstOrDefault(x => x.Row.IsChecked).Row ?? _choiceRows[0].Row).LandFocus();
        else if (OkButton.IsVisible && CloakCard.IsVisible) OkButton.LandFocus();
        else if (PremiumButton.IsVisible && PremiumCard.IsVisible) PremiumButton.LandFocus();
        else if (TurnOffButton.IsVisible && PrivateDnsCard.IsVisible) TurnOffButton.LandFocus();
        else if (SkipButton.IsVisible) SkipButton.LandFocus();
        else Header.FocusBack();
    }

    private async void OnActionClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (_action == null)
                return;
            try {
                await _action(CancellationToken.None);
            }
            catch (Exception ex) {
                await _host.ProcessError(ex, CancellationToken.None);
            }
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    // the setting follows the switch; one that could not be written puts the switch back
    private async void OnSwitchToggled(object? sender, EventArgs e)
    {
        try {
            await Toggle(SwitchItem, _switchAction, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    // the mark follows the setting; a level that could not be written leaves the marks as they were
    private async Task Choose(FeaturePageChoice choice, CancellationToken cancellationToken)
    {
        try {
            try {
                await choice.Action(cancellationToken);
            }
            catch (Exception ex) {
                await _host.ProcessError(ex, cancellationToken);
                return;
            }

            foreach (var (rowChoice, row) in _choiceRows)
                row.IsChecked = ReferenceEquals(rowChoice, choice);
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
        }
    }

    private async Task Toggle(SettingsToggleItem switchItem, Func<bool, CancellationToken, Task>? switchAction,
        CancellationToken cancellationToken)
    {
        if (switchAction == null)
            return;
        try {
            await switchAction(switchItem.IsOn, cancellationToken);
        }
        catch (Exception ex) {
            switchItem.IsOn = !switchItem.IsOn;
            await _host.ProcessError(ex, cancellationToken);
        }
    }

    private void OnSkipClick(object? sender, RoutedEventArgs e)
    {
        _host.GoBack();
    }

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        _host.GoBack();
    }

    private void OnPremiumClick(object? sender, RoutedEventArgs e)
    {
        _host.Navigate(new PurchaseSubscriptionView(_host, null));
    }

    private void OnTurnOffClick(object? sender, RoutedEventArgs e)
    {
        _host.Navigate(new TurnOffPrivateDnsView(_host));
    }
}
