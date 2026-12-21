using OpenNTRIP.Core.Ntrip;

namespace OpenNTRIP.Tests;

public class SourcetableTests
{
    [Fact]
    public void FormatRecord_emits_21_fields_and_sanitizes_delimiters()
    {
        var record = new SourcetableRecord
        {
            MountPoint = "BASE1",
            Identifier = "Station;One\r\nInjected",
            Latitude = 48.1173,
            Longitude = -11.5167,
        };

        var line = Sourcetable.FormatRecord(record);

        Assert.EndsWith("\r\n", line);
        Assert.Equal(21, line.TrimEnd('\r', '\n').Split(';').Length);
        Assert.DoesNotContain("Station;One", line);
        Assert.DoesNotContain("\n", line.TrimEnd('\r', '\n'));
        Assert.Equal("48.1173", line.Split(';')[11]);
        Assert.Equal("-11.5167", line.Split(';')[12]);
    }

    [Fact]
    public void Build_appends_end_marker()
    {
        var table = Sourcetable.Build([new SourcetableRecord { MountPoint = "A" }, new SourcetableRecord { MountPoint = "B" }]);

        var lines = table.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("STR;A;", lines[0]);
        Assert.StartsWith("STR;B;", lines[1]);
        Assert.Equal("ENDSOURCETABLE", lines[2]);
    }
}
