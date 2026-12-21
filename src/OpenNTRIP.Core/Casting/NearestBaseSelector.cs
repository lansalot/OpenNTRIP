using OpenNTRIP.Core.Ntrip;

namespace OpenNTRIP.Core.Casting;

public sealed record BasePosition(string MountPoint, double Latitude, double Longitude);

public static class NearestBaseSelector
{
    private const double EarthRadiusMeters = 6_371_000;

    /// <summary>
    /// Distance in metres by which another base must beat the currently selected base before the
    /// rover switches to it. Prevents flapping when the rover sits roughly equidistant between bases.
    /// </summary>
    public const double DefaultSwitchBufferMeters = 2000;

    /// <summary>
    /// Returns the base to use for the rover. Without a <paramref name="current"/> selection this is
    /// simply the closest candidate (ties go to the first candidate). With a <paramref name="current"/>
    /// selection that is still among the candidates, the selection is kept unless another base is
    /// closer by more than <paramref name="switchBufferMeters"/>; if the current base is no longer
    /// available (offline), the closest remaining candidate is returned immediately.
    /// </summary>
    public static BasePosition? Select(
        GnssPosition rover,
        IEnumerable<BasePosition> bases,
        BasePosition? current = null,
        double switchBufferMeters = DefaultSwitchBufferMeters)
    {
        ArgumentNullException.ThrowIfNull(bases);

        BasePosition? best = null;
        var bestDistance = double.MaxValue;
        BasePosition? currentCandidate = null;
        var currentDistance = double.MaxValue;
        foreach (var candidate in bases)
        {
            var distance = DistanceMeters(rover.Latitude, rover.Longitude, candidate.Latitude, candidate.Longitude);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }

            if (current is not null
                && currentCandidate is null
                && string.Equals(candidate.MountPoint, current.MountPoint, StringComparison.Ordinal))
            {
                currentCandidate = candidate;
                currentDistance = distance;
            }
        }

        if (currentCandidate is not null && best is not null
            && !string.Equals(best.MountPoint, currentCandidate.MountPoint, StringComparison.Ordinal)
            && currentDistance - bestDistance <= switchBufferMeters)
        {
            return currentCandidate;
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
