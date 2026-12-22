using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace VpnHood.AppUi.Avalonia.Classic.Controls;

public partial class ConnectSwitch : Button
{
    public static readonly StyledProperty<string> PhaseProperty =
        AvaloniaProperty.Register<ConnectSwitch, string>(nameof(Phase), "none");

    // a premium session's light, in gold rather than green
    public static readonly StyledProperty<bool> IsPremiumProperty =
        AvaloniaProperty.Register<ConnectSwitch, bool>(nameof(IsPremium));

    // how far the knob goes, and from which share of the way a finger that lets go has switched
    private const double Way = 104;
    private const double SwitchedShare = 0.45;

    // a finger that moves less has pressed, not taken the knob along
    private const double TapDistance = 6;

    private readonly TranslateTransform _knobPlace = new();
    private Point? _grip;
    private double _gripShare;
    private double _share;
    private bool _isDropped;

    protected override Type StyleKeyOverride => typeof(Button);

    public string Phase {
        get => GetValue(PhaseProperty);
        set => SetValue(PhaseProperty, value);
    }

    public bool IsPremium {
        get => GetValue(IsPremiumProperty);
        set => SetValue(IsPremiumProperty, value);
    }

    private bool IsUp => Phase is "connected" or "unstable";
    private bool IsBusy => Phase is "connecting" or "waiting" or "disconnecting";

    public ConnectSwitch()
    {
        InitializeComponent();
        Knob.RenderTransform = _knobPlace;
        Rest();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PhaseProperty) {
            Classes.Set("busy", IsBusy);
            Classes.Set("live", IsUp);
            Rest();
        }
        else if (change.Property == IsPremiumProperty) {
            Classes.Set("premium", IsPremium);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _grip = e.GetPosition(this);
        _gripShare = _share;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_grip is { } grip && !IsBusy)
            Place(Math.Clamp(_gripShare + (grip.Y - e.GetPosition(this).Y) / Way, 0, 1));
    }

    // A finger that took the knob past the middle has switched, wherever it lets go: a press that ends off the button is no
    // click of its own. One that brought it back has not, though it ends on the button.
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        var isTaken = _grip is { } grip && Math.Abs(grip.Y - e.GetPosition(this).Y) > TapDistance;
        var hasSwitched = isTaken && Math.Abs(_share - _gripShare) >= SwitchedShare;
        _grip = null;
        _isDropped = isTaken;
        base.OnPointerReleased(e);
        _isDropped = false;
        if (hasSwitched)
            OnClick();

        Rest();
    }

    protected override void OnClick()
    {
        if (!_isDropped)
            base.OnClick();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _grip = null;
        Rest();
    }

    // where the knob stands while nobody holds it
    private void Rest()
    {
        if (_grip == null)
            Place(IsUp ? 1 : IsBusy ? 0.5 : 0);
    }

    private void Place(double share)
    {
        _share = share;
        _knobPlace.Y = Way * (0.5 - share);
    }
}
