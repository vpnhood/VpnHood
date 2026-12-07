using Avalonia.Controls;
using Avalonia.Interactivity;
using VpnHood.AppUi.Common;
using VpnHood.AppUi.Avalonia.Classic.Helpers;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;

public partial class ViewPremiumCodeDialog : DialogBase
{
    private readonly string _code;

    public ViewPremiumCodeDialog(string code)
    {
        _code = Format.CodeGroups(code);
        InitializeComponent();
        CodeText.Text = _code;
    }

    public override void FocusDefault()
    {
        CopyButton.LandFocus();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        try {
            await Copy(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async Task Copy(CancellationToken cancellationToken)
    {
        if (!await this.CopyText(_code, cancellationToken))
            return;

        CopyGlyph.Text = Mdi.Check;
        await Task.Delay(2000, cancellationToken);
        CopyGlyph.Text = Mdi.ContentCopy;
    }
}
