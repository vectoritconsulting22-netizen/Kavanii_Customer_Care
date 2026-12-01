using System.Security.Cryptography;
using Kavanii.BackOffice.Api.Data;
using Microsoft.AspNetCore.DataProtection;

namespace Kavanii.BackOffice.Api.Security;

public static class MfaSteps
{
    public const string Verify = "mfa";
    public const string Enrol = "enrol";
}

/// <summary><paramref name="LastTotpStep"/> is the person's last accepted code step when the token was made (-1 = none).</summary>
public sealed record MfaTicket(Guid UserId, string Step, string Stamp, long LastTotpStep);

/// <summary>
/// The short-lived token handed out after a correct password. Encrypted and signed by Data Protection, bound to its
/// purpose, the person, the next step, their security stamp and their last accepted code step, and valid for five
/// minutes. A successful code moves the last accepted step on, so the token can't be used again after it.
/// </summary>
public sealed class MfaTokenService(IDataProtectionProvider provider)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ITimeLimitedDataProtector _protector =
        provider.CreateProtector("Kavanii.BackOffice.MfaToken.v2").ToTimeLimitedDataProtector();

    public string Issue(StaffUser user, string step) =>
        _protector.Protect($"{step}|{user.Id:N}|{user.SecurityStamp}|{user.LastTotpStep ?? -1}", Lifetime);

    public MfaTicket? Read(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            var parts = _protector.Unprotect(token, out _).Split('|');
            if (parts.Length != 4 || !Guid.TryParseExact(parts[1], "N", out var id) ||
                !long.TryParse(parts[3], out var lastStep)) return null;
            return new MfaTicket(id, parts[0], parts[2], lastStep);
        }
        catch (CryptographicException)
        {
            return null; // expired, tampered with, or made for another purpose
        }
    }
}

/// <summary>Encrypts the stored TOTP secret.</summary>
public sealed class MfaSecretProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("Kavanii.BackOffice.MfaSecret.v1");

    public string Protect(string base32Secret) => _protector.Protect(base32Secret);

    /// <summary>Null if the secret can't be decrypted (for example the Data Protection keys were lost).</summary>
    public byte[]? TryUnprotectToKey(string? protectedSecret)
    {
        if (string.IsNullOrEmpty(protectedSecret)) return null;
        try
        {
            return Base32.Decode(_protector.Unprotect(protectedSecret));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
