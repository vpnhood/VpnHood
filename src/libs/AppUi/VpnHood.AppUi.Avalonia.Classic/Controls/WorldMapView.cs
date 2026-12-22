using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace VpnHood.AppUi.Avalonia.Classic.Controls;

// The world as a flat map of dots. It goes to where the person and their server are, as close as both fit.
internal sealed class WorldMapView : WorldView
{
    // What the page has over the map at its edges, words or a card, in pixels: the two places are shown in the room between.
    public static readonly StyledProperty<Thickness> CoveredProperty =
        AvaloniaProperty.Register<WorldMapView, Thickness>(nameof(Covered));

    // the map as it is drawn: Miller's projection, which gives Europe more room than a plain grid does, over one turn of the
    // world
    private const double WorldWidth = 2 * Math.PI;
    private static readonly double MapTop = Project(WorldMap.Top);
    private static readonly double MapBottom = Project(WorldMap.Bottom);
    private static readonly double MapHeight = MapTop - MapBottom;

    // the dots' distance at the closest, and how sharp their picture is: they are faint, and a dense screen does with less
    private const double DotPitch = 5.4;
    private const double DotShare = 0.29;
    private const double PictureScale = 1.5;

    // how much of the free room the two places may take, the way's height over a straight line, and how much more than the
    // view's height the map has
    private const double PairShare = 0.68;
    private const double WayLift = 0.24;
    private const double CoverShare = 1.12;

    private RenderTargetBitmap? _land;
    private double _landWidth;
    private IBrush? _landBrush;
    private View _view = new(0, 0, 1);
    private View _from = new(0, 0, 1);

    // the world's width in pixels, and the place in the middle: in turns of the world to the east, and north of the equator
    private readonly record struct View(double X, double Y, double Width);

    public Thickness Covered {
        get => GetValue(CoveredProperty);
        set => SetValue(CoveredProperty, value);
    }

    // the middle of the room that is free
    private Point Middle => new((Bounds.Width + Covered.Left - Covered.Right) / 2, (Bounds.Height + Covered.Top - Covered.Bottom) / 2);

    static WorldMapView()
    {
        AffectsArrange<WorldMapView>(CoveredProperty);
    }

    public WorldMapView()
    {
        ClipToBounds = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _land?.Dispose();
        _land = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        _view = FindView(finalSize);
        _from = _view;
        return size;
    }

    protected override void BeginMove()
    {
        _from = _view;
    }

    protected override void MoveTo(double share)
    {
        var to = FindView(Bounds.Size);

        // by the shorter way around the world
        var fromX = _from.X + Math.Round(to.X - _from.X);
        _view = new View(Mix(fromX, to.X, share), Mix(_from.Y, to.Y, share), Mix(_from.Width, to.Width, share));
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0 || LandBrush == null)
            return;

        DrawLand(context, size);
        var person = PlaceOf(Person, near: null);
        var server = PlaceOf(Server, near: person);
        if (person is { } start && server is { } end && (IsLive || IsBusy))
            DrawWay(context, start, end);

        if (person is { } personPlace)
            DrawMark(context, personPlace, 4, PersonBrush, server == null && IsBusy ? Pulse : null);

        if (server is { } serverPlace)
            DrawMark(context, serverPlace, 5.5, IsLive ? LiveBrush : ServerBrush, Pulse);
    }

    // where the two of them are in the middle, and as large as both fit
    private View FindView(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0)
            return _view;

        var largest = GetLargestWidth(size);
        if ((Server ?? Person) is not { } main)
            return new View(0.02, Project(25), Math.Max(size.Width, largest * 0.6));

        var (x, y) = (TurnOf(main), Project(main.Latitude));
        if (Person is not { } person || Server is not { } server)
            return new View(x, y, largest);

        var acrossX = Shortest(TurnOf(person) - TurnOf(server));
        var acrossY = Project(person.Latitude) - y;
        var room = size.Deflate(Covered) * PairShare;
        var width = Math.Min(room.Width / Math.Max(0.001, Math.Abs(acrossX)), room.Height / Math.Max(0.001, Math.Abs(acrossY)) * WorldWidth);
        return new View(x + acrossX / 2, y + acrossY / 2, Math.Clamp(width, size.Width * 0.8, largest));
    }

    // at the closest, the map is a little higher than the view
    private static double GetLargestWidth(Size size)
    {
        return Math.Max(size.Height * CoverShare / MapHeight * WorldWidth, size.Width);
    }

    private void DrawLand(DrawingContext context, Size size)
    {
        var land = GetLand(size);
        var height = _view.Width * MapHeight / WorldWidth;
        var top = Middle.Y - (MapTop - _view.Y) / WorldWidth * _view.Width;

        // the world again on each side, as the view may stand at its edge
        var left = Middle.X - (_view.X + 0.5) * _view.Width;
        left -= Math.Ceiling(left / _view.Width) * _view.Width;
        using var options = context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.MediumQuality });
        for (; left < size.Width; left += _view.Width)
            context.DrawImage(land, new Rect(land.Size), new Rect(left, top, _view.Width, height));
    }

    // The dots as a picture, drawn once for a size: a view that moves draws one picture instead of thousands of dots.
    private RenderTargetBitmap GetLand(Size size)
    {
        var width = Math.Round(GetLargestWidth(size));
        if (_land != null && Math.Abs(_landWidth - width) < 1 && ReferenceEquals(_landBrush, LandBrush))
            return _land;

        _land?.Dispose();
        _landWidth = width;
        _landBrush = LandBrush;
        var columns = (int)(width / DotPitch);
        var pitch = width / columns;
        var rows = (int)(width * MapHeight / WorldWidth / pitch);
        var pixels = new PixelSize((int)(width * PictureScale), (int)(width * MapHeight / WorldWidth * PictureScale));
        _land = new RenderTargetBitmap(pixels);
        using var context = _land.CreateDrawingContext();
        using var scale = context.PushTransform(Matrix.CreateScale(PictureScale, PictureScale));
        for (var row = 0; row < rows; row++)
        for (var column = 0; column < columns; column++) {
            var place = new Point((column + 0.5) * pitch, (row + 0.5) * pitch);
            var latitude = Unproject(MapTop - place.Y / width * WorldWidth);
            if (WorldMap.IsLand(latitude, place.X / width * 360 - 180))
                context.DrawEllipse(LandBrush, null, place, pitch * DotShare, pitch * DotShare);
        }

        return _land;
    }

    // from the person to the server, bent as a ball is thrown; while the app connects, a light runs along it
    private void DrawWay(DrawingContext context, Point start, Point end)
    {
        var length = Math.Sqrt(Math.Pow(end.X - start.X, 2) + Math.Pow(end.Y - start.Y, 2));
        var bend = new Point((start.X + end.X) / 2, Math.Min(start.Y, end.Y) - Math.Clamp(length * WayLift, 14, 110));
        var brush = IsLive ? LiveBrush : ServerBrush;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open()) {
            path.BeginFigure(start, false);
            path.QuadraticBezierTo(bend, end);
            path.EndFigure(false);
        }

        using (context.PushOpacity(IsLive ? 0.95 : 0.4))
            context.DrawGeometry(null, new Pen(brush, 2, lineCap: PenLineCap.Round), geometry);

        if (Pulse is not { } share)
            return;

        // the light, with a tail that fades
        for (var i = 0; i < 9; i++) {
            var at = share - i * 0.018;
            if (at < 0)
                break;

            using (context.PushOpacity(1 - i / 9d))
                context.DrawEllipse(Brushes.White, null, Bezier(start, bend, end, at), 2.6 - i * 0.2, 2.6 - i * 0.2);
        }
    }

    // on the view, and of the world's turns the one nearest to the other place
    private Point? PlaceOf(GeoPoint? place, Point? near)
    {
        if (place is not { } point)
            return null;

        var x = Middle.X + Shortest(TurnOf(point) - _view.X) * _view.Width;
        if (near is { } other)
            x += Math.Round((other.X - x) / _view.Width) * _view.Width;

        return new Point(x, Middle.Y - (Project(point.Latitude) - _view.Y) / WorldWidth * _view.Width);
    }

    private static Point Bezier(Point start, Point bend, Point end, double share)
    {
        var rest = 1 - share;
        return start * (rest * rest) + bend * (2 * rest * share) + end * (share * share);
    }

    private static double TurnOf(GeoPoint place) => place.Longitude / 360;
    private static double Shortest(double turns) => turns - Math.Round(turns);
    private static double Mix(double from, double to, double share) => from + (to - from) * share;

    private static double Project(double latitude)
    {
        return 1.25 * Math.Log(Math.Tan(Math.PI / 4 + 0.4 * latitude * Math.PI / 180));
    }

    private static double Unproject(double y)
    {
        return (Math.Atan(Math.Exp(0.8 * y)) - Math.PI / 4) / 0.4 * 180 / Math.PI;
    }
}
