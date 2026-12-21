namespace OpenNTRIP.Core.Ntrip;

/// <summary>
/// Streaming scanner for RTCM 3.x message types 1005 and 1006 (station coordinates). Base correction
/// streams carry the base station's antenna reference point in these messages, so the caster can
/// learn a base position when the mount point has no configured latitude/longitude.
/// Feed arbitrary byte chunks; frames may be split across reads or interleaved with framing bytes.
/// Only complete frames with a valid CRC-24Q are accepted.
/// </summary>
public sealed class Rtcm3StationPositionParser
{
    private const int MaxBufferBytes = 4096;
    private const double Wgs84SemiMajorAxis = 6378137.0;
    private const double Wgs84Flattening = 1.0 / 298.257223563;

    private readonly List<byte> _pending = new();

    /// <summary>
    /// Appends bytes to the scanner. Returns true when a complete 1005/1006 message yielded a position.
    /// The caller should keep feeding the remaining bytes regardless of the result.
    /// </summary>
    public bool TryAppend(ReadOnlySpan<byte> data, out GnssPosition position)
    {
        position = default;
        foreach (var b in data)
        {
            _pending.Add(b);
        }

        while (true)
        {
            var start = _pending.IndexOf(0xD3);
            if (start < 0)
            {
                _pending.Clear();
                break;
            }

            if (start > 0)
            {
                _pending.RemoveRange(0, start);
            }

            if (_pending.Count < 3)
            {
                break;
            }

            // Preamble is followed by 6 reserved zero bits and a 10-bit payload length.
            if ((_pending[1] & 0xFC) != 0)
            {
                _pending.RemoveAt(0);
                continue;
            }

            var payloadLength = ((_pending[1] & 0x03) << 8) | _pending[2];
            var frameLength = 3 + payloadLength + 3;
            if (_pending.Count < frameLength)
            {
                break;
            }

            var frame = _pending.GetRange(0, frameLength).ToArray();
            if (!HasValidCrc(frame))
            {
                _pending.RemoveAt(0);
                continue;
            }

            var payload = frame.AsSpan(3, payloadLength);
            if (payload.Length >= 2)
            {
                var messageNumber = (payload[0] << 4) | (payload[1] >> 4);
                if (messageNumber is 1005 or 1006 && TryParseStationPosition(payload, out var parsed))
                {
                    _pending.RemoveRange(0, frameLength);
                    position = parsed;
                    return true;
                }
            }

            _pending.RemoveRange(0, frameLength);
        }

        if (_pending.Count > MaxBufferBytes)
        {
            _pending.RemoveRange(0, _pending.Count - 3);
        }

        return false;
    }

    private static bool HasValidCrc(byte[] frame)
    {
        var expected = (uint)(frame[^3] << 16 | frame[^2] << 8 | frame[^1]);
        return ComputeCrc24Q(frame.AsSpan(0, frame.Length - 3)) == expected;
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

    private static bool TryParseStationPosition(ReadOnlySpan<byte> payload, out GnssPosition position)
    {
        position = default;

        // Message layout (after the 12-bit message number): station ID (12), ITRF year (6),
        // four indicator flags (4), then ECEF X (38), oscillator + reserved bits (2),
        // ECEF Y (38), quarter-cycle alignment bits (2), ECEF Z (38). Signed, 0.1 mm units.
        if (payload.Length < 19)
        {
            return false;
        }

        var x = ReadSignedBits(payload, 34, 38) * 0.0001;
        var y = ReadSignedBits(payload, 74, 38) * 0.0001;
        var z = ReadSignedBits(payload, 114, 38) * 0.0001;
        if (x == 0 && y == 0 && z == 0)
        {
            return false;
        }

        if (!TryEcefToGeodetic(x, y, z, out var latitude, out var longitude))
        {
            return false;
        }

        if (Math.Abs(latitude) > 90 || Math.Abs(longitude) > 180)
        {
            return false;
        }

        position = new GnssPosition(latitude, longitude);
        return true;
    }

    private static long ReadSignedBits(ReadOnlySpan<byte> payload, int bitOffset, int bitCount)
    {
        ulong raw = 0;
        for (var i = 0; i < bitCount; i++)
        {
            var bitIndex = bitOffset + i;
            var bit = ((payload[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
            raw = (raw << 1) | (bit ? 1UL : 0UL);
        }

        if ((raw & (1UL << (bitCount - 1))) != 0)
        {
            raw |= ulong.MaxValue << bitCount;
        }

        return (long)raw;
    }

    private static bool TryEcefToGeodetic(double x, double y, double z, out double latitude, out double longitude)
    {
        latitude = 0;
        longitude = 0;

        var p = Math.Sqrt(x * x + y * y);
        if (p < 1e-9)
        {
            if (Math.Abs(z) < 1e-9)
            {
                return false;
            }

            latitude = z > 0 ? 90 : -90;
            longitude = 0;
            return true;
        }

        var e2 = Wgs84Flattening * (2 - Wgs84Flattening);
        longitude = Math.Atan2(y, x);
        var lat = Math.Atan2(z, p * (1 - e2));
        for (var i = 0; i < 10; i++)
        {
            var sinLat = Math.Sin(lat);
            var n = Wgs84SemiMajorAxis / Math.Sqrt(1 - e2 * sinLat * sinLat);
            var next = Math.Atan2(z + e2 * n * sinLat, p);
            if (Math.Abs(next - lat) < 1e-12)
            {
                lat = next;
                break;
            }

            lat = next;
        }

        latitude = lat * 180.0 / Math.PI;
        longitude *= 180.0 / Math.PI;
        return double.IsFinite(latitude) && double.IsFinite(longitude);
    }
}
