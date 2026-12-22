using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace VpnHood.AppUi.Avalonia.Classic.Controls;

// Gives its child all the room it has. Where that is lower than the child needs, on a small phone or in a low window, the child
// is laid out as high as it needs and drawn smaller, so nothing of it lies over the rest or beyond the edge.
internal sealed class FitBox : Decorator
{
    // what the child needs beside its own height: room that its parts keep free of each other and do not ask for
    public static readonly StyledProperty<double> HeadroomProperty =
        AvaloniaProperty.Register<FitBox, double>(nameof(Headroom));

    private readonly ScaleTransform _scale = new();

    public double Headroom {
        get => GetValue(HeadroomProperty);
        set => SetValue(HeadroomProperty, value);
    }

    static FitBox()
    {
        AffectsMeasure<FitBox>(HeadroomProperty);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child == null)
            return default;

        Child.Measure(availableSize.WithHeight(double.PositiveInfinity));
        var needed = Child.DesiredSize.Height + Headroom;

        // a window that is hidden may have no height at all, which nothing fits
        var share = availableSize.Height > 0 && availableSize.Height < needed ? availableSize.Height / needed : 1;
        SetShare(Child, share);
        Child.Measure(availableSize / share);
        return Child.DesiredSize * share;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(finalSize / _scale.ScaleX));
        return finalSize;
    }

    private void SetShare(Control child, double share)
    {
        _scale.ScaleX = share;
        _scale.ScaleY = share;
        child.RenderTransformOrigin = RelativePoint.TopLeft;
        child.RenderTransform = share < 1 ? _scale : null;
    }
}
