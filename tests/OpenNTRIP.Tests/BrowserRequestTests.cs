using System.Text;
using OpenNTRIP.Core.Ntrip;

namespace OpenNTRIP.Tests;

public class BrowserRequestTests
{
    private static NtripRequest Parse(string headerText)
    {
        Assert.True(NtripRequestParser.TryParse(headerText, null, out var result));
        return result.Request;
    }

    [Fact]
    public void Chrome_root_request_is_a_browser_sourcetable_request()
    {
        var request = Parse(
            "GET / HTTP/1.1\r\n" +
            "Host: caster.example.com:2101\r\n" +
            "User-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0 Safari/537.36\r\n" +
            "Accept: text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8\r\n" +
            "Accept-Encoding: gzip, deflate\r\n" +
            "Connection: keep-alive\r\n\r\n");

        Assert.True(request.IsSourcetableRequest);
        Assert.True(request.IsBrowserRequest);
        Assert.Equal(NtripVersion.V1, request.Version);
    }

    [Fact]
    public void Ntrip_v1_client_root_request_is_not_a_browser_request()
    {
        var request = Parse(
            "GET / HTTP/1.0\r\n" +
            "User-Agent: NTRIP RTKLIB/2.4.2\r\n\r\n");

        Assert.True(request.IsSourcetableRequest);
        Assert.False(request.IsBrowserRequest);
        Assert.Equal(NtripVersion.V1, request.Version);
    }

    [Fact]
    public void Ntrip_v2_request_is_never_a_browser_request()
    {
        var request = Parse(
            "GET / HTTP/1.1\r\n" +
            "Ntrip-Version: Ntrip/2.0\r\n" +
            "User-Agent: Mozilla/5.0\r\n" +
            "Accept: text/html\r\n\r\n");

        Assert.True(request.IsSourcetableRequest);
        Assert.False(request.IsBrowserRequest);
        Assert.Equal(NtripVersion.V2, request.Version);
    }

    [Fact]
    public void Mozilla_user_agent_alone_marks_a_browser_request()
    {
        var request = Parse("GET / HTTP/1.1\r\nUser-Agent: Mozilla/5.0\r\n\r\n");

        Assert.True(request.IsBrowserRequest);
    }

    [Fact]
    public void Sec_fetch_header_alone_marks_a_browser_request()
    {
        var request = Parse("GET /favicon.ico HTTP/1.1\r\nSec-Fetch-Mode: no-cors\r\nSec-Fetch-Dest: image\r\n\r\n");

        Assert.False(request.IsSourcetableRequest);
        Assert.True(request.IsBrowserRequest);
    }

    [Fact]
    public void Non_browser_get_for_a_mount_point_is_not_a_browser_request()
    {
        var request = Parse("GET /BASE1 HTTP/1.1\r\nUser-Agent: curl/8.0\r\nAccept: */*\r\n\r\n");

        Assert.False(request.IsBrowserRequest);
    }

    [Fact]
    public async Task Browser_sourcetable_response_is_valid_http_plain_text()
    {
        const string table = "STR;BASE1;Station;RTCM 3.3;1005,1077;2;GPS;NET;FRA;;;48.1173;-11.5167;0;0;OpenNTRIP;none;B;N;0;\r\nENDSOURCETABLE\r\n";
        using var stream = new MemoryStream();

        await NtripResponseWriter.WriteBrowserSourcetableAsync(stream, table, CancellationToken.None);

        var response = Encoding.UTF8.GetString(stream.ToArray());
        var separator = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        Assert.True(separator > 0);
        var head = response[..separator];
        var body = response[(separator + 4)..];

        Assert.StartsWith("HTTP/1.1 200 OK\r\n", head);
        Assert.Contains("Content-Type: text/plain; charset=utf-8\r\n", head);
        Assert.Contains($"Content-Length: {Encoding.UTF8.GetByteCount(table)}\r\n", head);
        Assert.EndsWith("Connection: close", head);
        Assert.Equal(table, body);
    }

    [Fact]
    public async Task Browser_not_found_response_is_valid_http_404()
    {
        using var stream = new MemoryStream();

        await NtripResponseWriter.WriteBrowserNotFoundAsync(stream, CancellationToken.None);

        var response = Encoding.ASCII.GetString(stream.ToArray());
        Assert.StartsWith("HTTP/1.1 404 Not Found\r\n", response);
        Assert.EndsWith("\r\n\r\n", response);
    }
}
