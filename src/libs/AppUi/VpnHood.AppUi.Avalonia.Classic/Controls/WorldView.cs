using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using VpnHood.AppUi.Avalonia.Classic.Animation;

namespace VpnHood.AppUi.Avalonia.Classic.Controls;

// The world with the person on it, their server, and the way between them: what the flat map and the globe have in common.
// It moves only while something happens, as it goes to another country or as the app connects; at rest it is a picture, and
// costs a phone nothing.
internal abstract class WorldView : Control
{
    public static readonly StyledProperty<string?> PersonCountryProperty =
        AvaloniaProperty.Register<WorldView, string?>(nameof(PersonCountry));

    public static readonly StyledProperty<string?> ServerCountryProperty =
        AvaloniaProperty.Register<WorldView, string?>(nameof(ServerCountry));

    public static readonly StyledProperty<string> PhaseProperty =
        AvaloniaProperty.Register<WorldView, string>(nameof(Phase), "none");

    // the land's dots, the person's own mark, the server's while nothing is connected, and the way to it once it is
    public static readonly StyledProperty<IBrush?> LandBrushProperty =
        AvaloniaProperty.Register<WorldView, IBrush?>(nameof(LandBrush));

    public static readonly StyledProperty<IBrush?> PersonBrushProperty =
        AvaloniaProperty.Register<WorldView, IBrush?>(nameof(PersonBrush), Brushes.White);

    public static readonly StyledProperty<IBrush?> ServerBrushProperty =
        AvaloniaProperty.Register<WorldView, IBrush?>(nameof(ServerBrush));

    public static readonly StyledProperty<IBrush?> LiveBrushProperty =
        AvaloniaProperty.Register<WorldView, IBrush?>(nameof(LiveBrush));

    // how long the view takes to another place, a ring to spread from a mark, and the marks to calm down after a connect
    private static readonly TimeSpan MoveTime = TimeSpan.FromSeconds(1.1);
    private static readonly TimeSpan PulseTime = TimeSpan.FromSeconds(1.6);
    private static readonly TimeSpan ArrivalTime = TimeSpan.FromSeconds(4.8);
    private static readonly Easing MoveEase = new CubicEaseInOut();

    private IDisposable? _frames;
    private long _frameAt;
    private long _movedAt;
    private long _startedAt;
    private bool _isMoving;

    public string? PersonCountry {
        get => GetValue(PersonCountryProperty);
        set => SetValue(PersonCountryProperty, value);
    }

    public string? ServerCountry {
        get => GetValue(ServerCountryProperty);
        set => SetValue(ServerCountryProperty, value);
    }

    public string Phase {
        get => GetValue(PhaseProperty);
        set => SetValue(PhaseProperty, value);
    }

    public IBrush? LandBrush {
        get => GetValue(LandBrushProperty);
        set => SetValue(LandBrushProperty, value);
    }

    public IBrush? PersonBrush {
        get => GetValue(PersonBrushProperty);
        set => SetValue(PersonBrushProperty, value);
    }

    public IBrush? ServerBrush {
        get => GetValue(ServerBrushProperty);
        set => SetValue(ServerBrushProperty, value);
    }

    public IBrush? LiveBrush {
        get => GetValue(LiveBrushProperty);
        set => SetValue(LiveBrushProperty, value);
    }

    protected GeoPoint? Person => WorldMap.FindCountry(PersonCountry);
    protected GeoPoint? Server => WorldMap.FindCountry(ServerCountry);
    protected bool IsLive => Phase is "connected" or "unstable";
    protected bool IsBusy => Phase is "connecting" or "waiting" or "disconnecting";

    // the seconds since the phase began, for whatever goes on while it lasts
    protected double PhaseSeconds => Stopwatch.GetElapsedTime(_startedAt).TotalSeconds;

    // how far a ring has spread from its mark, from 0 to 1; none at rest
    protected double? Pulse => _frames != null && (IsBusy || IsLive) ? PhaseSeconds / PulseTime.TotalSeconds % 1 : null;

    // anything of a subclass's own that needs the frames
    protected virtual bool NeedsFrames => false;

    static WorldView()
    {
        AffectsRender<WorldView>(PersonCountryProperty, ServerCountryProperty, PhaseProperty, LandBrushProperty, PersonBrushProperty,
            ServerBrushProperty, LiveBrushProperty);
    }

    protected WorldView()
    {
        // the world is the same way round in every language
        FlowDirection = FlowDirection.LeftToRight;
    }

    // The view as it goes to another place: where it is now becomes its start, and share is how far it has come.
    protected abstract void BeginMove();
    protected abstract void MoveTo(double share);

    // more of a phase's own motion than the marks'
    protected virtual void OnFrame(TimeSpan elapsed)
    {
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // a page that comes back is where it has to be, and shows no connect that nobody saw
        _startedAt = 0;
        BeginMove();
        MoveTo(1);
        UpdateFrames();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopFrames();
        _isMoving = false;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (!this.IsAttachedToVisualTree())
            return;

        if (change.Property == PhaseProperty)
            _startedAt = Stopwatch.GetTimestamp();
        else if (change.Property != PersonCountryProperty && change.Property != ServerCountryProperty)
            return;

        StartMove();
    }

    protected void StartMove()
    {
        BeginMove();
        _movedAt = Stopwatch.GetTimestamp();
        _isMoving = true;
        UpdateFrames();
    }

    protected void UpdateFrames()
    {
        var isNeeded = _isMoving || IsBusy || NeedsFrames || (IsLive && _startedAt != 0 && PhaseSeconds < ArrivalTime.TotalSeconds);
        if (!isNeeded) {
            StopFrames();
            return;
        }

        if (_frames != null)
            return;

        _frameAt = Stopwatch.GetTimestamp();
        _frames = FrameClock.OnFrame(Tick);
    }

    private void Tick()
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_frameAt, now);
        _frameAt = now;
        if (_isMoving) {
            var share = Math.Min(1, Stopwatch.GetElapsedTime(_movedAt, now) / MoveTime);
            MoveTo(MoveEase.Ease(share));
            _isMoving = share < 1;
        }

        OnFrame(elapsed);
        InvalidateVisual();
        UpdateFrames();
    }

    private void StopFrames()
    {
        _frames?.Dispose();
        _frames = null;
        InvalidateVisual();
    }

    // A mark on the world: a dot with a ring around it, and at times one that spreads.
    protected static void DrawMark(DrawingContext context, Point place, double size, IBrush? brush, double? pulse)
    {
        if (brush == null)
            return;

        if (pulse is { } share)
            using (context.PushOpacity(0.55 * (1 - share)))
                context.DrawEllipse(brush, null, place, size * (1 + 3.4 * share), size * (1 + 3.4 * share));

        using (context.PushOpacity(0.28))
            context.DrawEllipse(brush, null, place, size * 2, size * 2);

        context.DrawEllipse(brush, null, place, size, size);
    }
}
