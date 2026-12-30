using System.Globalization;
using System.Text;

namespace OpenNTRIP.Web.Services;

/// <summary>
/// Publishes hammering-IP alerts to ntfy.sh. The topic comes from configuration
/// (<c>Ntfy:Topic</c>, set as <c>Ntfy__Topic</c> in .env). Unset topic disables notifications.
/// Publishing is best-effort and must never affect NTRIP connection handling.
/// </summary>
public sealed class NtfyNotifier
{
    private const string DefaultServer = "https://ntfy.sh";
    private const string AlertTags = "rotating_light";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    private readonly ILogger<NtfyNotifier> _logger;
    private readonly string? _publishUri;

    public NtfyNotifier(IConfiguration configuration, ILogger<NtfyNotifier> logger)
    {
        _logger = logger;
        var topic = configuration["Ntfy:Topic"]?.Trim();
        if (string.IsNullOrWhiteSpace(topic))
        {
            return;
        }

        var server = configuration["Ntfy:Server"]?.Trim();
        if (string.IsNullOrWhiteSpace(server))
        {
            server = DefaultServer;
        }

        _publishUri = $"{server.TrimEnd('/')}/{Uri.EscapeDataString(topic)}";
    }

    public bool IsEnabled => _publishUri is not null;

    public async Task NotifyHammeringAsync(SuspiciousEntry entry, CancellationToken cancellationToken = default)
    {
        if (_publishUri is null)
        {
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _publishUri);
            request.Headers.TryAddWithoutValidation("Tags", AlertTags);
            request.Content = new StringContent(FormatBody(entry), Encoding.UTF8, "text/plain");
            using var response = await Http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "ntfy.sh notification for {Ip} failed with HTTP {StatusCode}.",
                    entry.IpAddress,
                    (int)response.StatusCode);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "ntfy.sh notification for {Ip} failed.", entry.IpAddress);
        }
    }

    public static string FormatBody(SuspiciousEntry entry)
    {
        var builder = new StringBuilder();
        builder.Append("IP: ").Append(entry.IpAddress).Append('\n');
        builder.Append("Failures: ").Append(entry.FailureCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("First seen (UTC): ").Append(entry.FirstSeen.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("Last seen (UTC): ").Append(entry.LastSeen.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("Reason: ").Append(entry.Reason).Append('\n');
        builder.Append("Origin ASN: ").Append(entry.Asn ?? "unknown").Append('\n');
        builder.Append("Organization: ").Append(entry.AsnName ?? "unknown").Append('\n');
        builder.Append("CIDR: ").Append(entry.SuggestedCidr);
        return builder.ToString();
    }
}
