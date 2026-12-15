using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>What an agent confirmed when turning a support ticket into a lead.</summary>
public sealed record TicketLeadInput(
    string Source,
    string? PracticeName,
    string? ContactName,
    string? ContactEmail,
    string? ContactPhone,
    string? Notes,
    DateTime? DemoAtUtc,
    string TicketNumber,
    Guid? OwnerId);

/// <summary>The lead a ticket became, or why it couldn't (<see cref="Error"/>; <see cref="Customer"/> when they already are one).</summary>
public sealed record TicketLeadOutcome(Lead? Lead, bool Merged, string? Error, bool Customer = false);

public static partial class MarketingEndpoints
{
    /// <summary>
    /// A support ticket made into a lead by an agent: a new lead, or the existing one with the same email or phone
    /// (merged). With a demo time it's at Demo booked with a "Run the demo" next action and counts as a demo request;
    /// otherwise it's a "replied to us" signal. The ticket's owner owns the lead when it has none. Saves and audits.
    /// </summary>
    internal static async Task<TicketLeadOutcome> RecordTicketLeadAsync(BackOfficeDbContext db, AuditLog audit,
        ClaimsPrincipal user, TicketLeadInput input, DateTime now, CancellationToken ct)
    {
        var lead = new Lead { CreatedUtc = now, UpdatedUtc = now, Source = input.Source };
        if (ApplyLead(lead, new LeadRequest(input.Source, input.PracticeName, input.ContactName, input.ContactEmail,
                input.ContactPhone, null, null, null, null, null, null, input.Notes)) is { } error)
            return new TicketLeadOutcome(null, false, error);
        if (lead.ContactEmail is null && lead.PhoneDigits is null)
            return new TicketLeadOutcome(null, false, "Enter the contact's email or phone, so the lead can be reached.");
        if (input.DemoAtUtc is { } d && (d < now.AddDays(-30) || d > now.AddYears(1)))
            return new TicketLeadOutcome(null, false, "Choose a demo time within the next year, or leave it empty.");

        var index = await MarketingRules.CustomerIndexAsync(db, ct);
        if (index.Match(lead.PracticeName, lead.ContactPhone, null, lead.ContactEmail) is not null)
            return new TicketLeadOutcome(null, false, "This practice is already a customer, so it can't be a lead.", true);

        var (saved, merged) = await SaveOrMergeLeadAsync(db, lead, user, $"support ticket {input.TicketNumber}", audit, now, ct);
        var by = StaffName(user);
        var old = saved.Status;
        if (input.DemoAtUtc is { } demo)
        {
            RecordSignal(db, saved, IntentSignals.DemoRequest, $"booked a demo (support ticket {input.TicketNumber})", by, now);
            if (old is not (LeadStatuses.DoNotContact or LeadStatuses.Won))
            {
                saved.Status = LeadStatuses.DemoBooked;
                AddStatusEvent(db, saved, old, LeadStatuses.DemoBooked, by, now,
                    $"{old} -> {LeadStatuses.DemoBooked} (from support ticket {input.TicketNumber})");
            }
            saved.DemoAtUtc = demo;
            saved.DemoCompletedUtc = null;
            saved.NextAction = "Run the demo";
            saved.NextActionDueUtc = demo;
        }
        else
        {
            RecordSignal(db, saved, IntentSignals.Reply, $"contacted support (ticket {input.TicketNumber})", by, now);
            if (saved.NextAction is null)
            {
                saved.NextAction = $"Follow up the enquiry from support ticket {input.TicketNumber}";
                saved.NextActionDueUtc = now.AddDays(1);
            }
        }
        saved.OwnerId ??= input.OwnerId;
        saved.UpdatedUtc = now;
        await RescoreAsync(db, saved, ct);
        await db.SaveChangesAsync(ct);
        if (saved.Status != old)
            await audit.WriteStaffAsync(user, MarketingAuditActions.LeadStatus, $"lead {saved.Id}", AuditStatus.Success,
                $"{old} -> {saved.Status} (from support ticket {input.TicketNumber})");
        return new TicketLeadOutcome(saved, merged, null);
    }
}
