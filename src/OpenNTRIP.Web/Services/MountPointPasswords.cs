using Microsoft.AspNetCore.Identity;

namespace OpenNTRIP.Web.Services;

/// <summary>PBKDF2 hashing for mount point passwords. NTRIP Basic auth arrives in plaintext, so verification uses VerifyHashedPassword.</summary>
public static class MountPointPasswords
{
    private static readonly PasswordHasher<object> Hasher = new();
    private static readonly object User = new();

    public static string Hash(string password) => Hasher.HashPassword(User, password);

    public static bool Verify(string? hash, string? password) =>
        !string.IsNullOrEmpty(hash)
        && !string.IsNullOrEmpty(password)
        && Hasher.VerifyHashedPassword(User, hash, password) != PasswordVerificationResult.Failed;
}
