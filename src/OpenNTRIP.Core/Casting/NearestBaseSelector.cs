using OpenNTRIP.Core.Ntrip;

namespace OpenNTRIP.Core.Casting;

public sealed record BasePosition(string MountPoint, double Latitude, double Longitude);

public static class NearestBaseSelector
{
    private const double EarthRadiusMeters = 6_371_000;

    /// <summary>Returns the closest candidate, or null when there are no candidates. Ties go to the first candidate.</summary>
    public static BasePosition? Select(GnssPosition rover, IEnumerable<BasePosition> bases)
    {
        ArgumentNullException.ThrowIfNull(bases);

        BasePosition? best = null;
        var bestDistance = double.MaxValue;
        foreach (var candidate in bases)
        {
            var distance = DistanceMeters(rover.Latitude, rover.Longitude, candidate.Latitude, candidate.Longitude);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }

        return best;
    }

    /// <summary>Great-circle distance in meters (haversine).</summary>
    public static double DistanceMeters(double latitude1, double longitude1, double latitude2, double longitude2)
    {
        var deltaLatitude = ToRadians(latitude2 - latitude1);
        var deltaLongitude = ToRadians(longitude2 - longitude1);
        var a = Math.Sin(deltaLatitude / 2) * Math.Sin(deltaLatitude / 2)
            + Math.Cos(ToRadians(latitude1)) * Math.Cos(ToRadians(latitude2))
            * Math.Sin(deltaLongitude / 2) * Math.Sin(deltaLongitude / 2);
        return EarthRadiusMeters * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    private static double ToRadians(double degrees) => degrees * Math.PI / 180.0;
}
