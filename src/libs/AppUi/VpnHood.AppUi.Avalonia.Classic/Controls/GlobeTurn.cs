using Avalonia;

namespace VpnHood.AppUi.Avalonia.Classic.Controls;

// how a globe stands with a place of it in front
internal readonly struct GlobeTurn(double latitude, double longitude)
{
    private readonly double _sinLatitude = Math.Sin(latitude * Math.PI / 180);
    private readonly double _cosLatitude = Math.Cos(latitude * Math.PI / 180);
    private readonly double _sinLongitude = Math.Sin(longitude * Math.PI / 180);
    private readonly double _cosLongitude = Math.Cos(longitude * Math.PI / 180);

    // first around the axis, then toward the one who looks
    public Vector3D Apply(Vector3D place)
    {
        var x = place.X * _cosLongitude - place.Z * _sinLongitude;
        var z = place.X * _sinLongitude + place.Z * _cosLongitude;
        return new Vector3D(x, place.Y * _cosLatitude - z * _sinLatitude, place.Y * _sinLatitude + z * _cosLatitude);
    }
}
