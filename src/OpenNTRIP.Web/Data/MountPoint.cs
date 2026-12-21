namespace OpenNTRIP.Web.Data;

/// <summary>
/// A registered NTRIP mount point. A null <see cref="PasswordHash"/> falls back to
/// <see cref="CasterSettings.DefaultPasswordHash"/>. Names are compared case-sensitively (ordinal).
/// </summary>
public sealed class MountPoint
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? PasswordHash { get; set; }

    /// <summary>Base coordinates. Required for a base to participate in nearest-base selection.</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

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
