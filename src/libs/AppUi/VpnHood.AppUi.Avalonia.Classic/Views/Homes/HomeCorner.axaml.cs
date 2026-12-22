using Avalonia.Interactivity;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

public partial class HomeCorner : HomePart
{
    public HomeCorner()
    {
        InitializeComponent();
    }

    private void OnLanguageClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new LanguageView(Host));
    }

    // The account: signed in, its page; signed out, the sign-in - the dialog wherever the email form
    // is offered, else the store's own.
    private async void OnAccountClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (VhApp.Account != null) {
                Host.Navigate(new AccountView(Host));
                return;
            }

            if (VhApp.HasSignInChoice) {
                await Host.ShowDialog(new SignInDialog(Host), CancellationToken.None);
                return;
            }

            try {
                await ViewModel.SignIn(onPurchase: false, CancellationToken.None);
            }
            catch (Exception ex) {
                await Host.ProcessError(ex, CancellationToken.None);
            }
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }
}
