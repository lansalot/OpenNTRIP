namespace OpenNTRIP.Web.Data;

public enum BlockedTargetKind
{
    Ip,
    Cidr,
}

/// <summary>
/// A persistent block-list entry. <see cref="Target"/> is a single IP address or CIDR prefix;
/// connections whose remote address matches any entry are dropped before the request is read.
/// </summary>
public sealed class BlockedTarget
{
    public int Id { get; set; }
    public string Target { get; set; } = "";
    public BlockedTargetKind Kind { get; set; }
    public string? Asn { get; set; }
    public string? AsnName { get; set; }
    public string Reason { get; set; } = "";
    public DateTimeOffset BlockedAtUtc { get; set; }
}
