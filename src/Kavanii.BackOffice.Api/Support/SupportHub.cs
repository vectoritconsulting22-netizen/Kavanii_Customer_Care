using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// Live updates for the agent console (/hubs/support). Only signed-in Support, Admin and Billing staff connect (the
/// session cookie, policy SupportView). Browsers can't send anything through it; the server says what changed and the
/// page reloads that item, so nothing private travels over the hub itself. Polling is the fallback.
/// </summary>
public sealed class SupportHub : Hub
{
    public const string Path = "/hubs/support";

    /// <summary>Each agent's own group, for things only they should see (their read state).</summary>
    public static string StaffGroup(Guid staffId) => $"staff:{staffId:N}";

    public override async Task OnConnectedAsync()
    {
        if (Guid.TryParse(Context.User?.FindFirst(StaffClaims.Subject)?.Value, out var staffId))
            await Groups.AddToGroupAsync(Context.ConnectionId, StaffGroup(staffId));
        await base.OnConnectedAsync();
    }
}

/// <summary>
/// Tells every connected agent console that something changed: a ticket, a chat, the queue or presence. A ticket change
/// is also written to <see cref="SupportTicketEvent"/> first, so its message carries what happened (<c>event</c>) and a
/// sequence number (<c>seq</c>): a console that missed messages asks for everything after the last one it saw.
/// <para>Scoped: it writes the event with the caller's database context, after the caller has saved its change.</para>
/// </summary>
public sealed class SupportLive(IHubContext<SupportHub> hub, BackOfficeDbContext db, TimeProvider clock,
    ILogger<SupportLive> logger)
{
    public async Task ChangedAsync(string kind, Guid? id = null, string? @event = null, Guid? actorId = null,
        string? detail = null)
    {
        long? seq = null;
        string? source = null;
        if (kind == LiveKinds.Ticket && id is { } ticketId)
        {
            try
            {
                // The ticket is usually tracked already (the caller just changed it); otherwise read its channel.
                source = db.SupportTickets.Local.FirstOrDefault(t => t.Id == ticketId)?.Source
                         ?? await db.SupportTickets.Where(t => t.Id == ticketId).Select(t => t.Source).FirstOrDefaultAsync();
                if (source is not null)
                {
                    var row = new SupportTicketEvent
                    {
                        TicketId = ticketId, Kind = TicketLiveEvents.Normalise(@event), Source = source,
                        Utc = clock.GetUtcNow().UtcDateTime, ActorId = actorId, Detail = detail,
                    };
                    db.SupportTicketEvents.Add(row);
                    await db.SaveChangesAsync();
                    seq = row.Id;
                }
            }
            catch (Exception e)
            {
                // The change itself is saved; consoles still poll, so a lost event only delays the update.
                logger.LogWarning("Couldn't record a ticket event: {Error}", e.Message);
            }
        }

        try
        {
            await hub.Clients.All.SendAsync("changed", new { kind, id, @event = TicketLiveEvents.Normalise(@event), seq, source });
        }
        catch (Exception e)
        {
            // Consoles still poll, so a lost push only delays the update.
            logger.LogWarning("Couldn't push a support update: {Error}", e.Message);
        }
    }

    /// <summary>Something only this agent needs to hear about (their own read state), on every console they have open.</summary>
    public async Task PersonalAsync(Guid staffId, string kind, Guid? id = null)
    {
        try
        {
            await hub.Clients.Group(SupportHub.StaffGroup(staffId)).SendAsync("changed", new { kind, id });
        }
        catch (Exception e)
        {
            logger.LogWarning("Couldn't push a personal support update: {Error}", e.Message);
        }
    }
}

public static class LiveKinds
{
    public const string Ticket = "ticket";
    public const string Chat = "chat";
    public const string Presence = "presence";

    /// <summary>The agent's own read state changed (sent only to that agent).</summary>
    public const string Read = "read";
}
