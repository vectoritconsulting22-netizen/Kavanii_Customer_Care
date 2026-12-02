using Kavanii.BackOffice.Api.Security;

namespace Kavanii.BackOffice.Api.Kavanii;

public sealed record KavaniiConnectionStatus(bool Configured, bool Reachable, string? ClientId, string[] Scopes,
    string? Error);

public static class ConnectionEndpoints
{
    public const string NotConfiguredMessage =
        "Not set up yet. Add the Kavanii address, client id and client secret to the Back Office settings.";

    public static void MapConnectionEndpoints(this IEndpointRouteBuilder app)
    {
        // Always answers 200 with a status; errors become a plain message, never an exception in the UI.
        app.MapGet("/api/connections/kavanii", async (KavaniiServiceClient kavanii, CancellationToken ct) =>
            {
                if (!kavanii.IsConfigured)
                    return Results.Ok(new KavaniiConnectionStatus(false, false, null, [], NotConfiguredMessage));

                try
                {
                    var ping = await kavanii.PingAsync(ct);
                    return Results.Ok(new KavaniiConnectionStatus(true, true, ping.ClientId ?? kavanii.ClientId,
                        ping.Scopes ?? [], null));
                }
                catch (KavaniiServiceException e)
                {
                    return Results.Ok(new KavaniiConnectionStatus(true, false, kavanii.ClientId, [], e.Message));
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    return Results.Ok(new KavaniiConnectionStatus(true, false, kavanii.ClientId, [],
                        "Kavanii sent an answer the Back Office couldn't read."));
                }
            })
            .WithTags("Connections")
            .RequireAuthorization(Perms.Policy(Perms.ConnectionsView));
    }
}
