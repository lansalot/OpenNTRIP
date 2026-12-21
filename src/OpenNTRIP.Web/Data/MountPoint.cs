namespace OpenNTRIP.Web.Data;

/// <summary>
/// A registered NTRIP mount point. A null <see cref="PasswordHash"/> means no password can be accepted.
/// Names are compared case-sensitively (ordinal).
/// </summary>
public sealed class MountPoint
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? PasswordHash { get; set; }

    /// <summary>Base coordinates. Used for map position and nearest-base selection unless <see cref="UseStreamPosition"/> is set.</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    /// <summary>
    /// When true, the base location shown on the map (and used for nearest-base selection) is learned
    /// from RTCM 1005/1006 station coordinates in the base stream, ignoring <see cref="Latitude"/> and <see cref="Longitude"/>.
    /// </summary>
    public bool UseStreamPosition { get; set; }

    /// <summary>
    /// Virtual mount point. It accepts no base pushes; rovers sending NMEA GGA are routed to the
    /// nearest connected base that has coordinates.
    /// </summary>
    public bool SelectNearestBase { get; set; }

    public string Format { get; set; } = "RTCM 3.3";
    public string Identifier { get; set; } = "";
    public string Country { get; set; } = "";
    public string Region { get; set; } = "";
    public string City { get; set; } = "";
}
