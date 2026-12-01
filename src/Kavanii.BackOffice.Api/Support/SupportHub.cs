using Microsoft.AspNetCore.SignalR;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// Live updates for the agent console (/hubs/support). Only signed-in Support, Admin and Billing staff connect (the
/// session cookie, policy SupportView). Browsers can't send anything through it; the server says what changed and the
/// page reloads that item, so nothing private travels over the hub itself. Polling is the fallback.
/// </summary>
public sealed class SupportHub : Hub
{
    public const string Path = "/hubs/support";
}

/// <summary>Tells every connected agent console that something changed: a ticket, a chat, the queue or presence.</summary>
public sealed class SupportLive(IHubContext<SupportHub> hub, ILogger<SupportLive> logger)
{
    public async Task ChangedAsync(string kind, Guid? id = null)
    {
        try
        {
            await hub.Clients.All.SendAsync("changed", new { kind, id });
        }
        catch (Exception e)
        {
            // Consoles still poll, so a lost push only delays the update.
            logger.LogWarning("Couldn't push a support update: {Error}", e.Message);
        }
    }
}

public static class LiveKinds
{
    public const string Ticket = "ticket";
    public const string Chat = "chat";
    public const string Presence = "presence";
}
