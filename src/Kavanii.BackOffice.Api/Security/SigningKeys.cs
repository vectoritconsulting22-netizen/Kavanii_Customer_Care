using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Kavanii.BackOffice.Api.Security;

public static class SigningKeys
{
    public const int MinimumBytes = 32;

    /// <summary>Marker in the fake keys in appsettings.Development.json. Refused outside Development.</summary>
    public const string DevelopmentMarker = "DEV-ONLY";

    public static SymmetricSecurityKey Read(IConfiguration configuration, string key)
    {
        var value = configuration[key];
        if (string.IsNullOrEmpty(value) || Encoding.UTF8.GetByteCount(value) < MinimumBytes)
            throw new InvalidOperationException($"{key} is missing or shorter than {MinimumBytes} bytes.");
        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(value));
    }

    /// <summary>Called once at startup so a missing or weak key stops the app instead of failing on first use.</summary>
    public static void Validate(IConfiguration configuration, IHostEnvironment environment)
    {
        foreach (var key in new[] { ConfigKeys.SessionSigningKey, ConfigKeys.ServiceSigningKey })
        {
            Read(configuration, key);
            if (!environment.IsDevelopment() &&
                configuration[key]!.Contains(DevelopmentMarker, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{key} is the development placeholder. Set a real key.");
        }

        if (configuration[ConfigKeys.SessionSigningKey] == configuration[ConfigKeys.ServiceSigningKey])
            throw new InvalidOperationException("Session:SigningKey and ServiceApi:SigningKey must be different.");
    }
}
