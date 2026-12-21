using System.Text;
using OpenNTRIP.Core.Ntrip;

namespace OpenNTRIP.Tests;

public class NtripRequestParserTests
{
    [Fact]
    public async Task Reads_v2_rover_request_and_preserves_leftover_bytes()
    {
        var raw = Encoding.ASCII.GetBytes(
            "GET /BASE1 HTTP/1.1\r\n" +
            "Host: caster.example.com:2101\r\n" +
            "Ntrip-Version: Ntrip/2.0\r\n" +
            "User-Agent: NTRIP test/1.0\r\n" +
            "Authorization: Basic dXNlcjpzZWNyZXQ=\r\n\r\n" +
            "PAYLOAD");
        using var stream = new MemoryStream(raw);

        var result = await NtripRequestParser.ReadAsync(stream);

        Assert.NotNull(result);
        Assert.Equal("GET", result.Request.Method);
        Assert.Equal("BASE1", result.Request.MountPoint);
        Assert.Equal(NtripVersion.V2, result.Request.Version);
        Assert.False(result.Request.IsBasePush);
        Assert.False(result.Request.IsSourcetableRequest);
        Assert.Equal("PAYLOAD", Encoding.ASCII.GetString(result.Leftover));
        Assert.True(NtripRequestParser.TryGetBasicPassword(result.Request, out var password));
        Assert.Equal("secret", password);
    }

    [Fact]
    public async Task Treats_http_1_1_without_ntrip_version_header_as_v1()
    {
        var raw = Encoding.ASCII.GetBytes("GET /MOUNT HTTP/1.0\r\nUser-Agent: NTRIP old\r\n\r\n");
        using var stream = new MemoryStream(raw);

        var result = await NtripRequestParser.ReadAsync(stream);

        Assert.NotNull(result);
        Assert.Equal(NtripVersion.V1, result.Request.Version);
        Assert.Empty(result.Leftover);
    }

    [Fact]
    public async Task Root_path_is_a_sourcetable_request_and_post_is_a_base_push()
    {
        using var sourcetableStream = new MemoryStream(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nNtrip-Version: Ntrip/2.0\r\n\r\n"));
        var sourcetable = await NtripRequestParser.ReadAsync(sourcetableStream);
        Assert.NotNull(sourcetable);
        Assert.True(sourcetable.Request.IsSourcetableRequest);
        Assert.Equal("", sourcetable.Request.MountPoint);

        using var pushStream = new MemoryStream(Encoding.ASCII.GetBytes("POST /BASE1 HTTP/1.1\r\nNtrip-Version: Ntrip/2.0\r\n\r\n"));
        var push = await NtripRequestParser.ReadAsync(pushStream);
        Assert.NotNull(push);
        Assert.True(push.Request.IsBasePush);
        Assert.Equal("BASE1", push.Request.MountPoint);
    }

    [Fact]
    public async Task Strips_query_string_and_rejects_non_ntrip_methods()
    {
        using var queryStream = new MemoryStream(Encoding.ASCII.GetBytes("GET /BASE1?x=1 HTTP/1.1\r\n\r\n"));
        var query = await NtripRequestParser.ReadAsync(queryStream);
        Assert.NotNull(query);
        Assert.Equal("BASE1", query.Request.MountPoint);

        using var deleteStream = new MemoryStream(Encoding.ASCII.GetBytes("DELETE /BASE1 HTTP/1.1\r\n\r\n"));
        Assert.Null(await NtripRequestParser.ReadAsync(deleteStream));
    }

    [Fact]
    public async Task Rejects_oversized_header_blocks()
    {
        var header = "GET /BASE1 HTTP/1.1\r\nX-Pad: " + new string('a', NtripRequestParser.MaxHeaderBytes) + "\r\n\r\n";
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(header));

        Assert.Null(await NtripRequestParser.ReadAsync(stream));
    }

    [Fact]
    public async Task Returns_null_when_connection_closes_before_headers_complete()
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes("GET /BASE1 HTTP/1.1\r\nHost: x"));

        Assert.Null(await NtripRequestParser.ReadAsync(stream));
    }

    [Fact]
    public async Task ReadWithErrorAsync_reports_reason_and_raw_text_on_failure()
    {
        using var emptyStream = new MemoryStream();
        var empty = await NtripRequestParser.ReadWithErrorAsync(emptyStream);
        Assert.Null(empty.Result);
        Assert.Contains("without sending any data", empty.Error);

        using var garbageStream = new MemoryStream(Encoding.ASCII.GetBytes("HELLO\r\n\r\n"));
        var garbage = await NtripRequestParser.ReadWithErrorAsync(garbageStream);
        Assert.Null(garbage.Result);
        Assert.Contains("not a valid NTRIP request", garbage.Error);
        Assert.Contains("HELLO", garbage.RawHeaderText);

        using var partialStream = new MemoryStream(Encoding.ASCII.GetBytes("GET /X HTTP/1.1\r\nHost: x"));
        var partial = await NtripRequestParser.ReadWithErrorAsync(partialStream);
        Assert.Null(partial.Result);
        Assert.Contains("before the request headers were complete", partial.Error);
        Assert.Contains("GET /X", partial.RawHeaderText);
    }

    [Fact]
    public async Task Successful_read_keeps_raw_header_text()
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes("GET /BASE1 HTTP/1.1\r\nNtrip-Version: Ntrip/2.0\r\n\r\n"));

        var outcome = await NtripRequestParser.ReadWithErrorAsync(stream);

        Assert.NotNull(outcome.Result);
        Assert.Null(outcome.Error);
        Assert.Contains("GET /BASE1 HTTP/1.1", outcome.RawHeaderText);
        Assert.Contains("GET /BASE1", outcome.Result!.RawText);
    }

    [Fact]
    public async Task Parses_rtklib_source_base_push_request()
    {
        var raw = Encoding.ASCII.GetBytes(
            "SOURCE aog BALL\r\n" +
            "Source-Agent: NTRIP RTKLIB/EX_2.5.0\r\n" +
            "STR: STR;BALL;AOG;RTCM 3.3;1004(1),1012(1);2;GPS+GLO;AOG;USA;MN;Mpls;45.0;-93.0;0;0;sNTRIP;none;B;N;9600;\r\n\r\n");
        using var stream = new MemoryStream(raw);

        var result = await NtripRequestParser.ReadAsync(stream);

        Assert.NotNull(result);
        Assert.Equal("SOURCE", result.Request.Method);
        Assert.Equal("BALL", result.Request.MountPoint);
        Assert.Equal("aog", result.Request.SourcePassword);
        Assert.Equal(NtripVersion.V1, result.Request.Version);
        Assert.True(result.Request.IsSourceRequest);
        Assert.True(result.Request.IsBasePush);
        Assert.False(result.Request.IsSourcetableRequest);
        Assert.Equal("NTRIP RTKLIB/EX_2.5.0", result.Request.GetHeader("Source-Agent"));
        Assert.StartsWith("STR;BALL;", result.Request.GetHeader("STR"));
    }

    [Theory]
    [InlineData("SOURCE  BALL\r\nSource-Agent: NTRIP RTKLIB\r\n\r\n", null, "BALL")]
    [InlineData("SOURCE /BALL\r\n\r\n", null, "BALL")]
    [InlineData("source pw1 /BASE1\r\n\r\n", "pw1", "BASE1")]
    public async Task Parses_source_variants_with_optional_password_and_leading_slash(string text, string? expectedPassword, string expectedMountPoint)
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(text));

        var result = await NtripRequestParser.ReadAsync(stream);

        Assert.NotNull(result);
        Assert.True(result.Request.IsSourceRequest);
        Assert.Equal(expectedPassword, result.Request.SourcePassword);
        Assert.Equal(expectedMountPoint, result.Request.MountPoint);
    }

    [Fact]
    public void Decodes_basic_credentials_and_rejects_malformed_headers()
    {
        Assert.True(NtripRequestParser.TryDecodeBasicCredentials("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("base:pw")), out var credentials));
        Assert.Equal("base", credentials.Username);
        Assert.Equal("pw", credentials.Password);
        Assert.False(NtripRequestParser.TryDecodeBasicCredentials("Basic not-base64!", out _));
        Assert.False(NtripRequestParser.TryDecodeBasicCredentials("Bearer abc", out _));
        Assert.False(NtripRequestParser.TryDecodeBasicCredentials("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("nocolon")), out _));
    }
}
