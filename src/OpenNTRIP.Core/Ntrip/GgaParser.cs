using System.Globalization;

namespace OpenNTRIP.Core.Ntrip;

public readonly record struct GnssPosition(double Latitude, double Longitude);

/// <summary>Parses NMEA GGA sentences (any talker: GP, GN, GL, GA, GB, ...) sent by rovers.</summary>
public static class GgaParser
{
    public static bool TryParse(ReadOnlySpan<char> line, out GnssPosition position)
    {
        position = default;

        var start = line.IndexOf('$');
        if (start < 0)
        {
            return false;
        }

        var sentence = line[start..];

        // "$xxGGA," where xx is the two-character talker id.
        if (sentence.Length < 7 || sentence[3] != 'G' || sentence[4] != 'G' || sentence[5] != 'A' || sentence[6] != ',')
        {
            return false;
        }

        // Field 6 is fix quality; 0 means no valid fix.
        var quality = Field(sentence, 6);
        if (quality.IsEmpty || quality[0] == '0')
        {
            return false;
        }

        if (!TryParseNmeaCoordinate(Field(sentence, 2), out var latitude)
            || !TryParseNmeaCoordinate(Field(sentence, 4), out var longitude))
        {
            return false;
        }

        var ns = Field(sentence, 3);
        var ew = Field(sentence, 5);
        if (ns.IsEmpty || ew.IsEmpty)
        {
            return false;
        }

        latitude = ns[0] == 'S' ? -latitude : latitude;
        longitude = ew[0] == 'W' ? -longitude : longitude;
        if (Math.Abs(latitude) > 90 || Math.Abs(longitude) > 180)
        {
            return false;
        }

        position = new GnssPosition(latitude, longitude);
        return true;
    }

    private static bool TryParseNmeaCoordinate(ReadOnlySpan<char> raw, out double degrees)
    {
        degrees = 0;
        if (raw.IsEmpty
            || !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            || value < 0)
        {
            return false;
        }

        // NMEA format is (d)ddmm.mmmm: whole degrees followed by minutes.
        var wholeDegrees = Math.Floor(value / 100);
        var minutes = value - wholeDegrees * 100;
        if (minutes >= 60)
        {
            return false;
        }

        degrees = wholeDegrees + minutes / 60.0;
        return true;
    }

    private static ReadOnlySpan<char> Field(ReadOnlySpan<char> sentence, int index)
    {
        var current = 0;
        var start = 0;
        for (var i = 0; i <= sentence.Length; i++)
        {
            if (i < sentence.Length && sentence[i] != ',' && sentence[i] != '*')
            {
                continue;
            }

            if (current == index)
            {
                return sentence[start..i];
            }

            if (i == sentence.Length || sentence[i] == '*')
            {
                break;
            }

            current++;
            start = i + 1;
        }

        return ReadOnlySpan<char>.Empty;
    }
}
