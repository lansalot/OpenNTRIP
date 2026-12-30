using Microsoft.AspNetCore.Identity;

namespace OpenNTRIP.Web.Services;

/// <summary>
/// Simple password authentication for the entire management UI.
/// Uses PBKDF2 hashing like mount point passwords. Stores a session cookie on successful login.
/// </summary>
public sealed class AppAuthService
{
    private static readonly PasswordHasher<object> Hasher = new();
    private static readonly object User = new();

    private readonly string _passwordHash;

    public AppAuthService(IConfiguration configuration)
    {
        // Trim so CRLF line endings or trailing spaces from .env files don't break sign-in.
        var password = configuration["App:Password"]?.Trim();
        _passwordHash = string.IsNullOrWhiteSpace(password) ? string.Empty : Hash(password);
    }

    public static string Hash(string password) => Hasher.HashPassword(User, password);

    public bool Verify(string? password) =>
        !string.IsNullOrEmpty(_passwordHash)
        && !string.IsNullOrEmpty(password)
        && Hasher.VerifyHashedPassword(User, _passwordHash, password) != PasswordVerificationResult.Failed;

    public bool IsConfigured => !string.IsNullOrEmpty(_passwordHash);
}