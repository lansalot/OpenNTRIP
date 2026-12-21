using OpenNTRIP.Core.Ntrip;

namespace OpenNTRIP.Tests;

public class Rtcm3StationPositionParserTests
{
    private const double SemiMajorAxis = 6378137.0;
    private const double Flattening = 1.0 / 298.257223563;

    [Fact]
    public void Parses_1005_station_position_from_split_chunks()
    {
        var (x, y, z) = GeodeticToEcef(48.1173, 11.5167, 545.4);
        var frame = BuildFrame(1005, BuildStationPayload(1005, x, y, z));
        var parser = new Rtcm3StationPositionParser();

        GnssPosition? parsed = null;
        foreach (var b in frame)
        {
            if (parser.TryAppend([b], out var position))
            {
                parsed = position;
            }
        }

        Assert.NotNull(parsed);
        Assert.Equal(48.1173, parsed.Value.Latitude, precision: 6);
        Assert.Equal(11.5167, parsed.Value.Longitude, precision: 6);
    }

    [Fact]
    public void Parses_1006_after_garbage_and_other_messages()
    {
        var (x, y, z) = GeodeticToEcef(-33.858667, -151.21, 10.0);
        var otherMessage = BuildFrame(1004, new byte[19]);
        var valid = BuildFrame(1006, BuildStationPayload(1006, x, y, z));
        var stream = new byte[] { 0x00, 0x01, 0x02 }.Concat(otherMessage).Concat(valid).ToArray();
        var parser = new Rtcm3StationPositionParser();

        Assert.True(parser.TryAppend(stream, out var parsed));
        Assert.Equal(-33.858667, parsed.Latitude, precision: 6);
        Assert.Equal(-151.21, parsed.Longitude, precision: 6);
    }

    [Fact]
    public void Skips_frame_with_bad_crc_and_finds_next_valid_frame()
    {
        var (x, y, z) = GeodeticToEcef(40.0, -75.0, 100.0);
        var corrupted = BuildFrame(1005, BuildStationPayload(1005, x, y, z));
        corrupted[^1] ^= 0xFF;
        var valid = BuildFrame(1005, BuildStationPayload(1005, x, y, z));
        var parser = new Rtcm3StationPositionParser();

        Assert.True(parser.TryAppend(corrupted.Concat(valid).ToArray(), out var parsed));
        Assert.Equal(40.0, parsed.Latitude, precision: 6);
        Assert.Equal(-75.0, parsed.Longitude, precision: 6);
    }

    [Fact]
    public void Parses_standard_1005_vector_with_negative_x()
    {
        // Reference frame from the RTCM 1005 example: station 42,
        // X = -2700000.1234 m, Y = 4300000.5678 m, Z = 3850000.0001 m, CRC-24Q 0xF632B5.
        var frame = Convert.FromHexString("D300133ED02A03B9B6ACAD2E8A0300042E08F6C76101F632B5");
        Assert.Equal(0xF632B5u, ComputeCrc24Q(frame.AsSpan(0, frame.Length - 3)));

        var parser = new Rtcm3StationPositionParser();
        Assert.True(parser.TryAppend(frame, out var parsed));

        // Round-trip check against the ECEF-to-geodetic conversion of those coordinates.
        Assert.Equal(37.3571, parsed.Latitude, precision: 3);
        Assert.Equal(122.1250, parsed.Longitude, precision: 3);
    }

    [Fact]
    public void Rejects_zero_coordinates()
    {
        var frame = BuildFrame(1005, BuildStationPayload(1005, 0, 0, 0));
        var parser = new Rtcm3StationPositionParser();

        Assert.False(parser.TryAppend(frame, out _));
    }

    private static byte[] BuildStationPayload(int messageNumber, double x, double y, double z)
    {
        var payload = new byte[messageNumber == 1006 ? 21 : 19];
        var bit = 0;
        WriteBits(payload, ref bit, (ulong)messageNumber, 12);
        WriteBits(payload, ref bit, 1, 12); // station id
        WriteBits(payload, ref bit, 14, 6); // ITRF realization year
        WriteBits(payload, ref bit, 0, 4); // indicator flags
        WriteSignedBits(payload, ref bit, (long)Math.Round(x / 0.0001), 38);
        WriteBits(payload, ref bit, 0, 2); // DF142 single receiver oscillator + reserved
        WriteSignedBits(payload, ref bit, (long)Math.Round(y / 0.0001), 38);
        WriteBits(payload, ref bit, 0, 2); // DF364 quarter-cycle alignment indicator
        WriteSignedBits(payload, ref bit, (long)Math.Round(z / 0.0001), 38);
        if (messageNumber == 1006)
        {
            WriteBits(payload, ref bit, 0, 16); // antenna height
        }

        return payload;
    }

    private static byte[] BuildFrame(int messageNumber, byte[] payload)
    {
        var frame = new byte[3 + payload.Length + 3];
        frame[0] = 0xD3;
        frame[1] = (byte)(payload.Length >> 8);
        frame[2] = (byte)payload.Length;
        payload.CopyTo(frame, 3);

        var crc = ComputeCrc24Q(frame.AsSpan(0, frame.Length - 3));
        frame[^3] = (byte)(crc >> 16);
        frame[^2] = (byte)(crc >> 8);
        frame[^1] = (byte)crc;
        return frame;
    }

    private static uint ComputeCrc24Q(ReadOnlySpan<byte> data)
    {
        uint crc = 0;
        foreach (var b in data)
        {
            crc ^= (uint)b << 16;
            for (var i = 0; i < 8; i++)
            {
                crc <<= 1;
                if ((crc & 0x1000000) != 0)
                {
                    crc ^= 0x1864CFB;
                }
            }
        }

        return crc & 0xFFFFFF;
    }

    private static void WriteBits(byte[] buffer, ref int bit, ulong value, int count)
    {
        for (var i = count - 1; i >= 0; i--)
        {
            if (((value >> i) & 1) != 0)
            {
                buffer[bit >> 3] |= (byte)(1 << (7 - (bit & 7)));
            }

            bit++;
        }
    }

    private static void WriteSignedBits(byte[] buffer, ref int bit, long value, int count)
    {
        var mask = (1UL << count) - 1;
        WriteBits(buffer, ref bit, (ulong)value & mask, count);
    }

    private static (double X, double Y, double Z) GeodeticToEcef(double latitudeDegrees, double longitudeDegrees, double height)
    {
        var latitude = latitudeDegrees * Math.PI / 180.0;
        var longitude = longitudeDegrees * Math.PI / 180.0;
        var e2 = Flattening * (2 - Flattening);
        var sinLat = Math.Sin(latitude);
        var cosLat = Math.Cos(latitude);
        var n = SemiMajorAxis / Math.Sqrt(1 - e2 * sinLat * sinLat);

        var x = (n + height) * cosLat * Math.Cos(longitude);
        var y = (n + height) * cosLat * Math.Sin(longitude);
        var z = (n * (1 - e2) + height) * sinLat;
        return (x, y, z);
    }
}
