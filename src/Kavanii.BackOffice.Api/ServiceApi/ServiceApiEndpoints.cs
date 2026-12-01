using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Infrastructure;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.ServiceApi;

public sealed record ServiceClient(string ClientId, byte[]? SecretSha256, IReadOnlyList<string> Scopes);

/// <summary>Clients from <c>ServiceApi:Clients:&lt;id&gt;:SecretSha256</c> and <c>:Scopes</c>. Read on each request.</summary>
public sealed class ServiceClientStore(IConfiguration configuration)
{
    public ServiceClient? Find(string clientId)
    {
        // Exact (ordinal) match on the configured id; configuration keys alone are case-insensitive.
        var section = configuration.GetSection(ConfigKeys.ServiceClients).GetChildren()
            .FirstOrDefault(s => string.Equals(s.Key, clientId, StringComparison.Ordinal));
        if (section is null) return null;

        byte[]? hash = null;
        var hex = section["SecretSha256"];
        if (!string.IsNullOrWhiteSpace(hex) && hex.Length == 64)
        {
            try { hash = Convert.FromHexString(hex); } catch (FormatException) { hash = null; }
        }

        var scopes = (section["Scopes"] ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
        return new ServiceClient(section.Key, hash, scopes);
    }
}

public static class ServiceApiEndpoints
{
    private static readonly byte[] DummyHash = new byte[32];

    public static void MapServiceApiEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/connect/token", Token)
            .WithTags("Service API")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Auth)
            .DisableAntiforgery();

        app.MapGet("/api/v1/ping", (ClaimsPrincipal client, TimeProvider clock) =>
            {
                var now = clock.GetUtcNow().UtcDateTime;
                return Results.Ok(new
                {
                    service = "backoffice",
                    clientId = client.FindFirst("sub")?.Value,
                    scopes = ServiceScopes.Of(client),
                    time = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc),
                });
            })
            .WithTags("Service API")
            .RequireAuthorization(Policies.Service);

        app.MapGet("/health", async (BackOfficeDbContext db, CancellationToken ct) =>
            {
                bool databaseOk;
                try { databaseOk = await db.Database.CanConnectAsync(ct); }
                catch { databaseOk = false; }

                return databaseOk
                    ? Results.Json(new { status = "ok", database = "ok" })
                    : Results.Json(new { status = "unhealthy", database = "unreachable" },
                        statusCode: StatusCodes.Status503ServiceUnavailable);
            })
            .WithTags("Health")
            .AllowAnonymous();
    }

    private static async Task<IResult> Token(HttpContext http, ServiceClientStore clients, TokenFactory tokens,
        AuditLog audit)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";

        if (!http.Request.HasFormContentType) return await Fail(audit, null, 400, "invalid_request", "Not a form post.");

        var form = await http.Request.ReadFormAsync();
        var grantType = form["grant_type"].ToString();
        var clientId = form["client_id"].ToString();
        var clientSecret = form["client_secret"].ToString();
        var scope = form["scope"].ToString();

        if (string.IsNullOrEmpty(grantType)) return await Fail(audit, clientId, 400, "invalid_request", "No grant_type.");
        if (grantType != "client_credentials")
            return await Fail(audit, clientId, 400, "unsupported_grant_type", "Grant type not supported.");
        if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(clientSecret))
            return await Fail(audit, clientId, 401, "invalid_client", "Client id or secret missing.");

        var client = clients.Find(clientId);
        var given = SHA256.HashData(Encoding.UTF8.GetBytes(clientSecret));
        // Always run the comparison, even for an unknown client, so timing doesn't reveal which ids exist.
        var secretMatches = CryptographicOperations.FixedTimeEquals(given, client?.SecretSha256 ?? DummyHash);
        if (client?.SecretSha256 is null || !secretMatches)
            return await Fail(audit, clientId, 401, "invalid_client", "Unknown client or wrong secret.");

        var requested = scope.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
        if (requested.Any(s => !client.Scopes.Contains(s, StringComparer.Ordinal)))
            return await Fail(audit, client.ClientId, 400, "invalid_scope", "Asked for a scope the client doesn't hold.");

        var granted = requested.Count > 0 ? requested : client.Scopes.ToList();
        var token = tokens.CreateServiceToken(client.ClientId, granted);
        var grantedText = string.Join(' ', granted);

        await audit.WriteAsync(AuditActorTypes.Service, client.ClientId, client.ClientId, AuditActions.ServiceToken,
            "POST /connect/token", "200", $"Token issued. Scopes: {(grantedText.Length > 0 ? grantedText : "none")}.");

        return Results.Json(new Dictionary<string, object>
        {
            ["access_token"] = token,
            ["token_type"] = "Bearer",
            ["expires_in"] = (int)TokenFactory.ServiceTokenLifetime.TotalSeconds,
            ["scope"] = grantedText,
        });
    }

    private static async Task<IResult> Fail(AuditLog audit, string? clientId, int status, string error, string detail)
    {
        var id = string.IsNullOrEmpty(clientId) ? null : clientId;
        await audit.WriteAsync(AuditActorTypes.Service, id ?? "unknown", id, AuditActions.ServiceToken,
            "POST /connect/token", status.ToString(), $"Refused ({error}). {detail}");
        return Results.Json(new Dictionary<string, string> { ["error"] = error }, statusCode: status);
    }
}
