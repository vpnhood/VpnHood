using Avalonia;

namespace VpnHood.AppUi.Avalonia.Classic.Controls;

// The shortest way over a globe between two places on it, higher over the ground the farther they are.
internal sealed class GlobeWay(Vector3D start, Vector3D end)
{
    private const double MaxHeight = 0.32; // of the globe's radius

    // as seen from the globe's middle
    public double Angle { get; } = Math.Acos(Math.Clamp(Vector3D.Dot(start, end), -1, 1));

    public Vector3D GetPlace(double share)
    {
        // two places right across from each other have every way between them: the smallest angle off that has one
        var angle = Math.Min(Angle, Math.PI - 0.001);
        var ground = start * (Math.Sin((1 - share) * angle) / Math.Sin(angle)) + end * (Math.Sin(share * angle) / Math.Sin(angle));
        return ground * (1 + MaxHeight * Math.Sin(angle / 2) * Math.Sin(Math.PI * share));
    }
}
