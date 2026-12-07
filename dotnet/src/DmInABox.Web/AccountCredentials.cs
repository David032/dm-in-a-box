using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;

namespace DmInABox.Web;

/// <summary>Validates the single configured player's credentials.</summary>
public sealed class AccountCredentials
{
    private readonly byte[] usernameHash;
    private readonly string passwordHash;
    private readonly PasswordHasher<AccountCredentials> passwordHasher = new();

    /// <summary>Requires a configured username and a password of at least sixteen characters.</summary>
    public AccountCredentials(string? username, string? password)
    {
        if (string.IsNullOrWhiteSpace(username) || password is null || password.Length < 16)
            throw new InvalidOperationException("Set APP_USERNAME and an APP_PASSWORD of at least 16 characters.");
        usernameHash = SHA256.HashData(Encoding.UTF8.GetBytes(username));
        passwordHash = passwordHasher.HashPassword(this, password);
    }

    /// <summary>Checks both supplied values without retaining them.</summary>
    public bool Matches(string? username, string? password)
    {
        var suppliedUser = SHA256.HashData(Encoding.UTF8.GetBytes(username ?? ""));
        var matchesPassword = passwordHasher.VerifyHashedPassword(this, passwordHash, password ?? "") != PasswordVerificationResult.Failed;
        return CryptographicOperations.FixedTimeEquals(usernameHash, suppliedUser) & matchesPassword;
    }
}
