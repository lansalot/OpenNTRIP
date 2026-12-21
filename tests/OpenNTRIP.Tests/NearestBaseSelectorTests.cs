using OpenNTRIP.Core.Casting;
using OpenNTRIP.Core.Ntrip;

namespace OpenNTRIP.Tests;

public class NearestBaseSelectorTests
{
    private static readonly BasePosition BaseA = new("A", 0.0, 0.0);
    private static readonly BasePosition BaseB = new("B", 0.0, 0.04); // ~4.45 km east of A

    [Fact]
    public void Keeps_current_base_when_other_base_is_only_slightly_closer()
    {
        var rover = new GnssPosition(0.0, 0.025); // B is ~1.1 km closer, inside the 2 km buffer
        var result = NearestBaseSelector.Select(rover, [BaseA, BaseB], BaseA);

        Assert.Equal("A", result?.MountPoint);
    }

    [Fact]
    public void Switches_when_another_base_is_more_than_buffer_closer()
    {
        var rover = new GnssPosition(0.0, 0.039); // B is ~4.2 km closer, outside the 2 km buffer
        var result = NearestBaseSelector.Select(rover, [BaseA, BaseB], BaseA);

        Assert.Equal("B", result?.MountPoint);
    }

    [Fact]
    public void Switches_to_nearest_remaining_base_when_current_base_is_offline()
    {
        var rover = new GnssPosition(0.0, 0.01); // A would be closer, but it is offline and removed from candidates
        var result = NearestBaseSelector.Select(rover, [BaseB], BaseA);

        Assert.Equal("B", result?.MountPoint);
    }
}
