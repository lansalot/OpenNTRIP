using System.Globalization;
using System.Text;

namespace OpenNTRIP.Core.Ntrip;

/// <summary>One STR record. The field order matches the NTRIP 2.0 sourcetable layout (21 semicolon-separated fields).</summary>
public sealed record SourcetableRecord
{
    public required string MountPoint { get; init; }
    public string Identifier { get; init; } = "";
    public string Format { get; init; } = "RTCM 3.3";
    public string FormatDetails { get; init; } = "";
    public string Carrier { get; init; } = "2";
    public string NavSystem { get; init; } = "GPS+GLO+GAL+BDS";
    public string Network { get; init; } = "";
    public string Country { get; init; } = "";
    public string Region { get; init; } = "";
    public string City { get; init; } = "";
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public string Nmea { get; init; } = "0";
    public string Solution { get; init; } = "0";
    public string Generator { get; init; } = "OpenNTRIP";
    public string CompressionEncryption { get; init; } = "none";
    public string Authentication { get; init; } = "B";
    public string Fee { get; init; } = "N";
    public string Bitrate { get; init; } = "0";
    public string Misc { get; init; } = "";
}

public static class Sourcetable
{
    public const string EndMarker = "ENDSOURCETABLE\r\n";

    public static string FormatRecord(SourcetableRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        var fields = new[]
        {
            "STR",
            Clean(record.MountPoint),
            Clean(record.Identifier),
            Clean(record.Format),
            Clean(record.FormatDetails),
            Clean(record.Carrier),
            Clean(record.NavSystem),
            Clean(record.Network),
            Clean(record.Country),
            Clean(record.Region),
            Clean(record.City),
            Coordinate(record.Latitude),
            Coordinate(record.Longitude),
            Clean(record.Nmea),
            Clean(record.Solution),
            Clean(record.Generator),
            Clean(record.CompressionEncryption),
            Clean(record.Authentication),
            Clean(record.Fee),
            Clean(record.Bitrate),
            Clean(record.Misc),
        };

        return string.Join(';', fields) + "\r\n";
    }

    public static string Build(IEnumerable<SourcetableRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        var builder = new StringBuilder();
        foreach (var record in records)
        {
            builder.Append(FormatRecord(record));
        }

        builder.Append(EndMarker);
        return builder.ToString();
    }

    /// <summary>Strip characters that would break the semicolon/newline-delimited sourcetable format.</summary>
    private static string Clean(string value) =>
        value.Replace(";", ",", StringComparison.Ordinal)
             .Replace("\r", "", StringComparison.Ordinal)
             .Replace("\n", "", StringComparison.Ordinal)
             .Trim();

    private static string Coordinate(double? value) =>
        value is { } v ? v.ToString("0.0000", CultureInfo.InvariantCulture) : "";
}
