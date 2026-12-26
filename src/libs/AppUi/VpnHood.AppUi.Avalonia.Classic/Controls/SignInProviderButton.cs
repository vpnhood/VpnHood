using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using VpnHood.AppLogic.Api.Accounts;
using VpnHood.AppUi.Avalonia.Classic.Resources;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Avalonia.Classic.Controls;

// The sign-in of one identity provider. Google and Apple require their own mark on it and forbid recolouring; any other
// provider's has the app's colour.
public class SignInProviderButton : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    public string ProviderId { get; }

    public SignInProviderButton(string providerId)
    {
        ProviderId = providerId;
        Classes.AddRange(["pill", "block"]);
        Height = 44;

        switch (providerId.ToLowerInvariant()) {
            case AuthProviders.Google:
                SetBrand(BrandMarks.Google(), 48, Strings.Current.SignInWithGoogle, Color.Parse("#1F1F1F"), Color.Parse("#747775"));
                break;

            case AuthProviders.Apple:
                SetBrand(BrandMarks.Apple(Colors.Black), 24, Strings.Current.SignInWithApple, Colors.Black, null);
                break;

            default:
                Content = CreateText(Strings.Current.SignIn);
                if (Application.Current?.TryFindResource("HighlightBrush", out var value) == true && value is IBrush highlight)
                    Background = highlight;
                break;
        }
    }

    // the providers with a button of their own here
    public static bool IsKnown(string providerId)
    {
        return providerId is AuthProviders.Google or AuthProviders.Apple;
    }

    // the mark's own size, of the paths it is drawn with
    private void SetBrand(IEnumerable<Control> mark, double size, string text, Color foreground, Color? border)
    {
        var canvas = new Canvas { Width = size, Height = size };
        canvas.Children.AddRange(mark);
        var label = CreateText(text);
        label.Foreground = new SolidColorBrush(foreground);
        Content = new StackPanel {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = {
                // a brand's mark is never mirrored, whichever way the words run
                new Viewbox {
                    Width = 18,
                    Height = 18,
                    VerticalAlignment = VerticalAlignment.Center,
                    FlowDirection = FlowDirection.LeftToRight,
                    Child = canvas
                },
                label
            }
        };

        Background = Brushes.White;
        Classes.Add("light"); // the white ring would not show on a white button
        if (border is { } borderColor) {
            BorderBrush = new SolidColorBrush(borderColor);
            BorderThickness = new Thickness(1);
        }
    }

    private static TextBlock CreateText(string text)
    {
        return new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
    }
}
