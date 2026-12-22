using Avalonia;
using Avalonia.Controls;

namespace VpnHood.AppUi.Avalonia.Classic.Controls;

public partial class PowerButton : Button
{
    public static readonly StyledProperty<string> PhaseProperty =
        AvaloniaProperty.Register<PowerButton, string>(nameof(Phase), "none");

    // a premium session's light, in gold rather than green
    public static readonly StyledProperty<bool> IsPremiumProperty =
        AvaloniaProperty.Register<PowerButton, bool>(nameof(IsPremium));

    protected override Type StyleKeyOverride => typeof(Button);

    public string Phase {
        get => GetValue(PhaseProperty);
        set => SetValue(PhaseProperty, value);
    }

    public bool IsPremium {
        get => GetValue(IsPremiumProperty);
        set => SetValue(IsPremiumProperty, value);
    }

    public PowerButton()
    {
        InitializeComponent();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PhaseProperty) {
            Classes.Set("busy", Phase is "connecting" or "waiting" or "disconnecting");
            Classes.Set("live", Phase is "connected" or "unstable");
        }
        else if (change.Property == IsPremiumProperty) {
            Classes.Set("premium", IsPremium);
        }
    }
}
