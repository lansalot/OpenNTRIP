namespace OpenNTRIP.Web.Data;

/// <summary>Single-row settings table (Id is always <see cref="SingletonId"/>).</summary>
public sealed class CasterSettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    /// <summary>Fallback mount point password, hashed. Null means mount points without their own password reject all logins.</summary>
    public string? DefaultPasswordHash { get; set; }
}
