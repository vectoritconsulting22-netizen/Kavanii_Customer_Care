using Kavanii.BackOffice.Api.Data;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Kavanii.BackOffice.Api.Security;

/// <summary>Creates the staff session JWT (cookie) and the service access token (bearer). HS256 for both.</summary>
public sealed class TokenFactory(IConfiguration configuration, TimeProvider clock)
{
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(8);
    public static readonly TimeSpan ServiceTokenLifetime = TimeSpan.FromMinutes(15);

    private readonly JsonWebTokenHandler _handler = new();

    public (string Token, DateTimeOffset Expires) CreateSession(StaffUser user)
    {
        var now = clock.GetUtcNow();
        var expires = now.Add(SessionLifetime);
        var token = Create(ConfigKeys.SessionSigningKey, Issuers.Staff, now, expires, new Dictionary<string, object>
        {
            [StaffClaims.Subject] = user.Id.ToString(),
            [StaffClaims.Email] = user.Email,
            [StaffClaims.Name] = user.Name,
            // Roles and permissions aren't carried in the token: they're read live on every request (AuthenticationSetup).
            [StaffClaims.Stamp] = user.SecurityStamp,
            ["jti"] = Guid.NewGuid().ToString("N"),
        });
        return (token, expires);
    }

    public string CreateServiceToken(string clientId, IReadOnlyCollection<string> scopes)
    {
        var now = clock.GetUtcNow();
        return Create(ConfigKeys.ServiceSigningKey, Issuers.Service, now, now.Add(ServiceTokenLifetime),
            new Dictionary<string, object>
            {
                ["sub"] = clientId,
                ["scope"] = string.Join(' ', scopes),
                ["jti"] = Guid.NewGuid().ToString("N"),
            });
    }

    private string Create(string keyName, string issuer, DateTimeOffset now, DateTimeOffset expires,
        Dictionary<string, object> claims)
    {
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = issuer,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            Claims = claims,
            SigningCredentials = new SigningCredentials(
                SigningKeys.Read(configuration, keyName), SecurityAlgorithms.HmacSha256),
        };
        return _handler.CreateToken(descriptor);
    }
}
