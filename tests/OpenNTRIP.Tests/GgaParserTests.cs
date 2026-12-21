using OpenNTRIP.Core.Casting;
using OpenNTRIP.Core.Ntrip;

namespace OpenNTRIP.Tests;

public class GgaParserTests
{
    [Theory]
    [InlineData("$GPGGA,123519,4807.038,N,01131.000,E,1,08,0.9,545.4,M,46.9,M,,*47", 48.1173, 11.516667)]
    [InlineData("$GNGGA,123520,3351.520,S,15112.600,W,2,10,0.8,10.0,M,0.0,M,,", -33.858667, -151.21)]
    public void Parses_position_from_gga_with_any_talker(string sentence, double expectedLatitude, double expectedLongitude)
    {
        Assert.True(GgaParser.TryParse(sentence, out var position));
        Assert.Equal(expectedLatitude, position.Latitude, precision: 5);
        Assert.Equal(expectedLongitude, position.Longitude, precision: 5);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("$GPGGA,123519,,,,,0,00,,,M,,M,,*66")]
    [InlineData("$GPRMC,123519,A,4807.038,N,01131.000,E,022.4,084.4,230394,003.1,W*6A")]
    [InlineData("$GPGGA,123519,9999.999,N,01131.000,E,1,08,0.9,545.4,M,46.9,M,,*47")]
    public void Rejects_invalid_or_non_gga_sentences(string sentence)
    {
        Assert.False(GgaParser.TryParse(sentence, out _));
    }

    [Fact]
    public void Selects_closest_base_and_returns_null_for_no_candidates()
    {
        var rover = new GnssPosition(48.1173, 11.5167);
        var bases = new[]
        {
            new BasePosition("FAR", 40.0, -75.0),
            new BasePosition("NEAR", 48.2, 11.6),
            new BasePosition("MID", 47.0, 11.0),
        };

        var nearest = NearestBaseSelector.Select(rover, bases);

        Assert.NotNull(nearest);
        Assert.Equal("NEAR", nearest.MountPoint);
        Assert.Null(NearestBaseSelector.Select(rover, []));
        Assert.InRange(NearestBaseSelector.DistanceMeters(48.0, 11.0, 48.0, 11.001), 70, 80);
    }
}
