using Avalonia;
using Avalonia.Input;
using Avalonia.Media;

namespace VpnHood.AppUi.Avalonia.Classic.Controls;

// The world as a globe of dots. It turns to the server, spins while the app connects, and follows a finger.
internal sealed class GlobeView : WorldView
{
    // the dots: as many over the whole globe, evenly spread, of which the land's are kept
    private const int DotCount = 5200;
    private const double DotSize = 0.012; // of the globe's radius
    private const int Shades = 5;

    // what the globe leaves of its room to its light, and how far it leans, so that the north is a little nearer
    private const double RadiusShare = 0.86;
    private const double GlowEnd = 0.97;
    private const double Lean = 14;
    private const double MaxTilt = 62;

    // degrees a second while the app connects, and of how many lines the way to the server is made
    private const double SpinSpeed = 62;
    private const int WaySteps = 48;

    // how long a globe that a finger turned stays so
    private static readonly TimeSpan HeldTime = TimeSpan.FromSeconds(3.5);
    private static readonly IReadOnlyList<Vector3D> Dots = CreateDots();

    private double _longitude;
    private double _latitude = Lean;
    private double _fromLongitude;
    private double _fromLatitude = Lean;
    private Point? _grip;
    private double _heldSeconds;
    private bool _isHeld;

    protected override bool NeedsFrames => _isHeld;

    private double Radius => Math.Min(Bounds.Width, Bounds.Height) / 2 * RadiusShare;
    private Point Middle => new(Bounds.Width / 2, Bounds.Height / 2);

    protected override void BeginMove()
    {
        _fromLongitude = _longitude;
        _fromLatitude = _latitude;
    }

    protected override void MoveTo(double share)
    {
        if (_isHeld || (Phase == "connecting" && Server == null))
            return;

        var target = FindTarget();

        // on the way it was going: a connect goes on turning until the server is in front
        var way = Turn(target.Longitude - _fromLongitude);
        if (IsLive && way > 0)
            way -= 360;

        _longitude = _fromLongitude + way * share;
        _latitude = _fromLatitude + (target.Latitude - _fromLatitude) * share;
    }

    protected override void OnFrame(TimeSpan elapsed)
    {
        if (_isHeld && _grip == null) {
            _heldSeconds -= elapsed.TotalSeconds;
            if (_heldSeconds <= 0) {
                _isHeld = false;
                StartMove();
            }
        }
        else if (Phase == "connecting" && !_isHeld && PhaseSeconds > 0.4)
            _longitude -= SpinSpeed * elapsed.TotalSeconds * Math.Min(1, PhaseSeconds - 0.4);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var place = e.GetPosition(this);
        if (Distance(place, Middle) > Radius)
            return;

        _grip = place;
        _isHeld = true;
        e.Pointer.Capture(this);
        e.Handled = true;
        UpdateFrames();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_grip is not { } grip)
            return;

        var place = e.GetPosition(this);
        var degrees = 180 / Math.PI / Radius;
        _longitude -= (place.X - grip.X) * degrees;
        _latitude = Math.Clamp(_latitude + (place.Y - grip.Y) * degrees, -MaxTilt, MaxTilt);
        _grip = place;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _grip = null;
        _heldSeconds = HeldTime.TotalSeconds;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
    }

    public override void Render(DrawingContext context)
    {
        var radius = Radius;
        if (radius <= 0 || LandBrush == null)
            return;

        DrawBody(context, radius);
        DrawLand(context, radius);
        if (Person is { } person && Server is { } server && (IsLive || IsBusy))
            DrawWay(context, radius, person, server);

        if (Person is { } personPlace)
            DrawPlace(context, radius, personPlace, 4, PersonBrush, Server == null && IsBusy ? Pulse : null);

        if (Server is { } serverPlace)
            DrawPlace(context, radius, serverPlace, 5.5, IsLive ? LiveBrush : ServerBrush, Pulse);
    }

    // the server, and beside it as much of the person's side as can be seen with it
    private GeoPoint FindTarget()
    {
        if ((Server ?? Person) is not { } main)
            return new GeoPoint(Lean, 10);

        var latitude = Math.Clamp(main.Latitude * 0.65 + Lean * 0.35, -35, 48);
        return Person is { } person && Server is { } server
            ? new GeoPoint(latitude, server.Longitude + Math.Clamp(Turn(person.Longitude - server.Longitude) * 0.4, -38, 38))
            : new GeoPoint(latitude, main.Longitude);
    }

    // the ball: lighter where the light falls on it, with a rim, and its glow once the app is connected
    private void DrawBody(DrawingContext context, double radius)
    {
        var middle = Middle;
        var light = (IsLive ? LiveBrush : ServerBrush) as ISolidColorBrush;
        if (light != null) {
            // a little wider than what is drawn of it: some pixels at a gradient's very end came out in its full colour
            const double glowShare = RadiusShare * GlowEnd;
            var glow = new RadialGradientBrush {
                RadiusX = new RelativeScalar(0.5 / GlowEnd, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.5 / GlowEnd, RelativeUnit.Relative),
                GradientStops = [
                    new GradientStop(WithOpacity(light.Color, 0), glowShare * 0.78),
                    new GradientStop(WithOpacity(light.Color, IsLive ? 0.5 : 0.2), glowShare),
                    new GradientStop(WithOpacity(light.Color, 0), GlowEnd)
                ]
            };
            context.DrawEllipse(glow, null, middle, radius / RadiusShare, radius / RadiusShare);
        }

        var body = new RadialGradientBrush {
            Center = new RelativePoint(0.36, 0.3, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.36, 0.3, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.78, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.78, RelativeUnit.Relative),
            GradientStops = [new GradientStop(Color.Parse("#24ffffff"), 0), new GradientStop(Color.Parse("#0affffff"), 0.55), new GradientStop(Color.Parse("#30000000"), 1)]
        };
        context.DrawEllipse(body, null, middle, radius, radius);
        using (context.PushOpacity(0.35))
            context.DrawEllipse(null, new Pen(light ?? Brushes.White), middle, radius, radius);
    }

    // The land's dots of the half that is in front, in a few shades, fainter toward the rim: one shape for each shade, as a
    // dot alone would be a stroke of its own.
    private void DrawLand(DrawingContext context, double radius)
    {
        var turn = CreateTurn();
        var shapes = new StreamGeometry[Shades];
        var paths = new StreamGeometryContext[Shades];
        for (var i = 0; i < Shades; i++) {
            shapes[i] = new StreamGeometry();
            paths[i] = shapes[i].Open();
        }

        var middle = Middle;
        var size = Math.Max(0.9, radius * DotSize);
        foreach (var dot in Dots) {
            var place = turn.Apply(dot);
            if (place.Z <= 0.02)
                continue;

            // flat toward the rim, as a spot on a ball is seen from the side
            var path = paths[Math.Min(Shades - 1, (int)(place.Z * Shades))];
            var (x, y) = (middle.X + place.X * radius, middle.Y - place.Y * radius);
            path.BeginFigure(new Point(x - size, y), true);
            path.LineTo(new Point(x, y - size));
            path.LineTo(new Point(x + size, y));
            path.LineTo(new Point(x, y + size));
            path.EndFigure(true);
        }

        for (var i = 0; i < Shades; i++) {
            paths[i].Dispose();
            using (context.PushOpacity(0.35 + 0.65 * (i + 0.6) / Shades))
                context.DrawGeometry(LandBrush, null, shapes[i]);
        }
    }

    // over the ground from the person to the server, higher the farther they are, with a light that runs along it
    private void DrawWay(DrawingContext context, double radius, GeoPoint person, GeoPoint server)
    {
        var way = new GlobeWay(ToVector(person), ToVector(server));
        if (way.Angle < 0.02)
            return;

        var turn = CreateTurn();
        var pen = new Pen(IsLive ? LiveBrush : ServerBrush, 2, lineCap: PenLineCap.Round);
        var before = turn.Apply(way.GetPlace(0));
        for (var i = 1; i <= WaySteps; i++) {
            var next = turn.Apply(way.GetPlace(i / (double)WaySteps));
            if (IsSeen(before) && IsSeen(next))
                using (context.PushOpacity(IsLive ? 0.95 : 0.45))
                    context.DrawLine(pen, ToPoint(before, radius), ToPoint(next, radius));

            before = next;
        }

        if (Pulse is not { } share)
            return;

        var light = turn.Apply(way.GetPlace(share));
        if (IsSeen(light))
            context.DrawEllipse(Brushes.White, null, ToPoint(light, radius), 2.8, 2.8);
    }

    // in front of the globe, or beside it
    private static bool IsSeen(Vector3D place) => place.Z > 0 || place.X * place.X + place.Y * place.Y > 1;

    private void DrawPlace(DrawingContext context, double radius, GeoPoint place, double size, IBrush? brush, double? pulse)
    {
        var seen = CreateTurn().Apply(ToVector(place));
        if (seen.Z <= 0.05)
            return;

        using (context.PushOpacity(Math.Min(1, 0.4 + seen.Z)))
            DrawMark(context, ToPoint(seen, radius), size, brush, pulse);
    }

    private Point ToPoint(Vector3D place, double radius)
    {
        return new Point(Middle.X + place.X * radius, Middle.Y - place.Y * radius);
    }

    private GlobeTurn CreateTurn()
    {
        return new GlobeTurn(_latitude, _longitude);
    }

    // on the ball of radius 1: east, north, and toward the one who looks, before any turn
    private static Vector3D ToVector(GeoPoint place)
    {
        var (latitude, longitude) = (place.Latitude * Math.PI / 180, place.Longitude * Math.PI / 180);
        return new Vector3D(Math.Cos(latitude) * Math.Sin(longitude), Math.Sin(latitude), Math.Cos(latitude) * Math.Cos(longitude));
    }

    // evenly over the ball, as a sunflower's seeds are over its head
    private static IReadOnlyList<Vector3D> CreateDots()
    {
        var goldenTurn = 180 * (3 - Math.Sqrt(5));
        return Enumerable.Range(0, DotCount)
            .Select(i => new GeoPoint(Math.Asin(1 - 2 * (i + 0.5) / DotCount) * 180 / Math.PI, Turn(i * goldenTurn)))
            .Where(x => WorldMap.IsLand(x.Latitude, x.Longitude))
            .Select(ToVector)
            .ToArray();
    }

    // an angle as the shorter turn it is, from -180 to 180
    private static double Turn(double degrees) => degrees - Math.Round(degrees / 360) * 360;
    private static double Distance(Point first, Point second) => Math.Sqrt(Math.Pow(first.X - second.X, 2) + Math.Pow(first.Y - second.Y, 2));
    private static Color WithOpacity(Color color, double opacity) => new((byte)(255 * opacity), color.R, color.G, color.B);
}
