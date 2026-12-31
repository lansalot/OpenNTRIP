using System.Text;
using OpenNTRIP.Core.Ntrip;

namespace OpenNTRIP.Tests;

public class HeadRequestTests
{
    private const string UptimeRobotHead =
        "HEAD / HTTP/1.1\r\n" +
        "Host: ntripaog.mywire.org:2101\r\n" +
        "User-Agent: Mozilla/5.0+(compatible; UptimeRobot/2.0; http://www.uptimerobot.com/)\r\n" +
        "Accept: text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8\r\n" +
        "Accept-Encoding: gzip, deflate, br\r\n" +
        "Accept-Language: en-US,en;q=0.8\r\n" +
        "Cache-Control: no-cache\r\n" +
        "Connection: close\r\n" +
        "Referer: http://ntripaog.mywire.org:2101\r\n\r\n";

    [Fact]
    public void UptimeRobot_head_root_request_parses_as_a_head_probe()
    {
        Assert.True(NtripRequestParser.TryParse(UptimeRobotHead, null, out var result));

        Assert.Equal("HEAD", result.Request.Method);
        Assert.True(result.Request.IsHeadRequest);
        Assert.True(result.Request.IsSourcetableRequest);
        Assert.False(result.Request.IsBasePush);
        Assert.Equal(NtripVersion.V1, result.Request.Version);
    }

    [Fact]
    public async Task ReadWithErrorAsync_accepts_head_request_without_error()
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(UptimeRobotHead));

        var outcome = await NtripRequestParser.ReadWithErrorAsync(stream);

        Assert.NotNull(outcome.Result);
        Assert.Null(outcome.Error);
        Assert.True(outcome.Result!.Request.IsHeadRequest);
    }

    [Fact]
    public void Head_to_a_mount_point_is_not_a_sourcetable_request()
    {
        Assert.True(NtripRequestParser.TryParse("HEAD /BASE1 HTTP/1.1\r\n\r\n", null, out var result));

        Assert.True(result.Request.IsHeadRequest);
        Assert.False(result.Request.IsSourcetableRequest);
        Assert.Equal("BASE1", result.Request.MountPoint);
    }

    [Fact]
    public void Other_non_ntrip_methods_are_still_rejected()
    {
        Assert.False(NtripRequestParser.TryParse("OPTIONS / HTTP/1.1\r\n\r\n", null, out _));
        Assert.False(NtripRequestParser.TryParse("PUT /BASE1 HTTP/1.1\r\n\r\n", null, out _));
    }

    [Fact]
    public async Task Head_response_is_valid_http_200_with_content_length_and_no_body()
    {
        const string table = "STR;BASE1;Station;RTCM 3.3;1005,1077;2;GPS;NET;FRA;;;48.1173;-11.5167;0;0;OpenNTRIP;none;B;N;0;\r\nENDSOURCETABLE\r\n";
        using var stream = new MemoryStream();

        await NtripResponseWriter.WriteBrowserSourcetableHeadAsync(stream, table, CancellationToken.None);

        var response = Encoding.UTF8.GetString(stream.ToArray());
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", response);
        Assert.Contains("Content-Type: text/plain; charset=utf-8\r\n", response);
        Assert.Contains($"Content-Length: {Encoding.UTF8.GetByteCount(table)}\r\n", response);
        Assert.EndsWith("Connection: close\r\n\r\n", response);
        Assert.DoesNotContain("STR;BASE1", response);
    }
}
