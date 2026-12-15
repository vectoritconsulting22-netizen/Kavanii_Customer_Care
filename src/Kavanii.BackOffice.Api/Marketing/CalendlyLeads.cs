using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>Which Calendly notification: a new booking, a booking moved to another time, or a cancellation.</summary>
public enum CalendlyKind { New, Rescheduled, Canceled }

/// <summary>What a Calendly notification says about the person who booked.</summary>
public sealed record CalendlyBooking(
    CalendlyKind Kind,
    string InviteeName,
    string InviteeEmail,
    string? Phone,
    string? EventType,
    DateTime? StartUtc,
    string? WhenText,
    string? PracticeName,
    string? Answers,
    string? HostFirstName,
    string? CancelReason = null,
    bool CanceledToReschedule = false);

/// <summary>
/// Reads the emails Calendly sends the host when someone books (a demo, usually), moves or cancels a booking. The
/// plain-text body has each field as "Label:" followed by the value, on the same line or the next one; the subject is
/// "New Event: {invitee} - {time} - {event type}" ("Canceled: …", "Updated Event: …"), used when the body is missing a field.
/// </summary>
public static partial class CalendlyEmails
{
    public const string Domain = "calendly.com";

    public static bool IsFromCalendly(string? from) =>
        from is not null && (from.EndsWith("@" + Domain, StringComparison.OrdinalIgnoreCase) ||
                             from.EndsWith("." + Domain, StringComparison.OrdinalIgnoreCase));

    private static readonly (string Prefix, CalendlyKind Kind)[] Subjects =
    [
        ("New Event:", CalendlyKind.New),
        ("Updated Event:", CalendlyKind.Rescheduled), ("Updated:", CalendlyKind.Rescheduled),
        ("Rescheduled Event:", CalendlyKind.Rescheduled), ("Rescheduled:", CalendlyKind.Rescheduled),
        ("Canceled Event:", CalendlyKind.Canceled), ("Cancelled Event:", CalendlyKind.Canceled),
        ("Canceled:", CalendlyKind.Canceled), ("Cancelled:", CalendlyKind.Canceled),
    ];

    /// <summary>Which notification the subject is, and how long its prefix is; null for anything else.</summary>
    public static (CalendlyKind Kind, int PrefixLength)? KindOf(string? subject)
    {
        var s = subject?.TrimStart();
        if (s is null) return null;
        foreach (var (prefix, kind) in Subjects)
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return (kind, prefix.Length);
        return null;
    }

    /// <summary>The booking, or null when this isn't a booking, a move or a cancellation, or has no invitee email.</summary>
    public static CalendlyBooking? Parse(string? subject, string? text)
    {
        if (KindOf(subject) is not var (kind, prefixLength)) return null;
        var lines = (text ?? "").Replace("\r", "").Split('\n')
            .Select(l => l.Trim().Trim('*').Trim()).Where(l => l.Length > 0).ToList();
        var parts = subject!.Trim()[prefixLength..].Split(" - ", StringSplitOptions.TrimEntries);

        var name = Value(lines, "Invitee") ?? Value(lines, "Invitee Name") ?? (parts.Length > 0 ? parts[0] : null);
        var email = Email(Value(lines, "Invitee Email") ?? Value(lines, "Email")) ?? AnyInviteeEmail(text);
        if (string.IsNullOrWhiteSpace(name) || email is null) return null;

        var phone = Value(lines, "Text Reminder Number") ?? Value(lines, "Phone Number") ?? Value(lines, "Phone");
        if (phone is not null && phone.Count(char.IsDigit) < 6) phone = null;
        var eventType = Value(lines, "Event Type") ?? (parts.Length > 2 ? parts[^1] : null);
        var when = Value(lines, "Event Date/Time") ?? (parts.Length > 2 ? string.Join(" - ", parts[1..^1]) : null);
        var start = StartUtc(when) ?? (parts.Length > 2 ? StartUtc(string.Join(" - ", parts[1..^1])) : null);
        var (answers, practice) = Questions(lines);
        var host = lines.Select(l => HostGreeting().Match(l)).FirstOrDefault(m => m.Success)?.Groups[1].Value;

        var reason = Value(lines, "Cancellation reason") ?? Value(lines, "Reason for canceling") ??
                     Value(lines, "Reason for cancelling") ?? Value(lines, "Reason");
        // The old slot of a moved booking: its new time comes in its own email.
        var moved = kind == CalendlyKind.Canceled && lines.Any(l => l.Contains("reschedul", StringComparison.OrdinalIgnoreCase));
        return new CalendlyBooking(kind, name.Trim(), email, phone, eventType, start, when, practice, answers, host,
            reason is { Length: > 300 } ? reason[..300] : reason, moved);
    }

    private static readonly string[] Labels =
    [
        "Event Type", "Invitee", "Invitee Name", "Invitee Email", "Email", "Text Reminder Number", "Phone Number", "Phone",
        "Event Date/Time", "Location", "Invitee Time Zone", "Questions", "Description", "Cancellation reason",
        "Reason for canceling", "Reason for cancelling", "Reason", "Canceled by", "Cancelled by",
    ];

    private static bool IsLabel(string line) =>
        Labels.Any(l => line.StartsWith(l + ":", StringComparison.OrdinalIgnoreCase));

    /// <summary>"Label: value", or "Label:" with the value on the next line.</summary>
    private static string? Value(List<string> lines, string label)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (!line.StartsWith(label + ":", StringComparison.OrdinalIgnoreCase)) continue;
            var rest = line[(label.Length + 1)..].Trim();
            if (rest.Length > 0) return rest;
            if (i + 1 < lines.Count && !IsLabel(lines[i + 1])) return lines[i + 1];
            return null;
        }
        return null;
    }

    private static string? Email(string? value)
    {
        var m = value is null ? null : EmailPattern().Match(value);
        return m is { Success: true } ? m.Value.ToLowerInvariant() : null;
    }

    /// <summary>The first address in the email that isn't Calendly's or Kavanii's own.</summary>
    private static string? AnyInviteeEmail(string? text) =>
        text is null ? null : EmailPattern().Matches(text).Select(m => m.Value.ToLowerInvariant())
            .FirstOrDefault(e => !e.EndsWith("@" + Domain) && !e.EndsWith("." + Domain) && !e.EndsWith("kavanii.com.au"));

    /// <summary>
    /// The answers to the booking questions (up to the "View event" link), and the practice name when a question asks for
    /// the practice, clinic or business.
    /// </summary>
    private static (string? Answers, string? Practice) Questions(List<string> lines)
    {
        var start = lines.FindIndex(l => l.Equals("Questions:", StringComparison.OrdinalIgnoreCase));
        if (start < 0) return (null, null);
        var block = new List<string>();
        for (var i = start + 1; i < lines.Count; i++)
        {
            var l = lines[i];
            if (IsLabel(l) || l.StartsWith("View event", StringComparison.OrdinalIgnoreCase) ||
                l.Contains(Domain, StringComparison.OrdinalIgnoreCase) || l.StartsWith("Pro Tip", StringComparison.OrdinalIgnoreCase) ||
                l.StartsWith("Sent from", StringComparison.OrdinalIgnoreCase))
                break;
            block.Add(l);
        }
        string? practice = null;
        for (var i = 0; i + 1 < block.Count && practice is null; i++)
            if (block[i].Length <= 120 && PracticeQuestion().IsMatch(block[i]) && !block[i + 1].EndsWith('?'))
                practice = block[i + 1].Length <= 200 ? block[i + 1] : null;
        var answers = block.Count == 0 ? null : string.Join("\n", block);
        return (answers is { Length: > 2000 } ? answers[..2000] : answers, practice);
    }

    /// <summary>
    /// "10:30am - Thursday, 17 December 2026 (Australian Eastern Daylight Time)" or the subject's "10:30am Thu, 17 Dec 2026",
    /// in the zone in brackets (Australian names, an IANA name or GMT+hh:mm), else Sydney time. Null when unreadable.
    /// </summary>
    public static DateTime? StartUtc(string? when)
    {
        if (string.IsNullOrWhiteSpace(when)) return null;
        var t = TimeOfDay().Match(when);
        if (!t.Success) return null;
        var rest = when[(t.Index + t.Length)..];
        int day, year;
        string month;
        if (DayMonthYear().Match(rest) is { Success: true } dmy)
            (day, month, year) = (int.Parse(dmy.Groups["d"].Value), dmy.Groups["mon"].Value, int.Parse(dmy.Groups["y"].Value));
        else if (MonthDayYear().Match(rest) is { Success: true } mdy)
            (day, month, year) = (int.Parse(mdy.Groups["d"].Value), mdy.Groups["mon"].Value, int.Parse(mdy.Groups["y"].Value));
        else return null;
        var monthNumber = Array.FindIndex(CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedMonthNames,
            m => m.Length > 0 && month.StartsWith(m, StringComparison.OrdinalIgnoreCase)) + 1;
        if (monthNumber == 0) return null;
        var hour = int.Parse(t.Groups["h"].Value) % 12 + (t.Groups["ap"].Value.Equals("pm", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        var minute = t.Groups["m"].Success ? int.Parse(t.Groups["m"].Value) : 0;
        if (hour > 23 || minute > 59 || day < 1 || day > DateTime.DaysInMonth(year, monthNumber)) return null;
        var local = new DateTime(year, monthNumber, day, hour, minute, 0, DateTimeKind.Unspecified);

        var zoneText = ZoneInBrackets().Match(rest) is { Success: true } z ? z.Groups[1].Value : "";
        if (GmtOffset().Match(zoneText) is { Success: true } g)
        {
            var offset = new TimeSpan(int.Parse(g.Groups["h"].Value), g.Groups["m"].Success ? int.Parse(g.Groups["m"].Value) : 0, 0);
            if (g.Groups["s"].Value == "-") offset = -offset;
            return DateTime.SpecifyKind(local - offset, DateTimeKind.Utc);
        }
        var zone = SupportHours.FindZone(ZoneId(zoneText)) ?? SupportHours.FindZone("Australia/Sydney");
        if (zone is null) return null;
        try { return TimeZoneInfo.ConvertTimeToUtc(local, zone); }
        catch (ArgumentException) { return null; } // a time skipped by daylight saving
    }

    private static string ZoneId(string text)
    {
        var t = text.Trim();
        if (t.Contains('/')) return t;
        if (t.Contains("Western", StringComparison.OrdinalIgnoreCase) || t.Contains("Perth", StringComparison.OrdinalIgnoreCase)) return "Australia/Perth";
        if (t.Contains("Queensland", StringComparison.OrdinalIgnoreCase) || t.Contains("Brisbane", StringComparison.OrdinalIgnoreCase)) return "Australia/Brisbane";
        if (t.Contains("Darwin", StringComparison.OrdinalIgnoreCase) || t.Contains("Northern Territory", StringComparison.OrdinalIgnoreCase)) return "Australia/Darwin";
        if (t.Contains("Central", StringComparison.OrdinalIgnoreCase) || t.Contains("Adelaide", StringComparison.OrdinalIgnoreCase)) return "Australia/Adelaide";
        if (t.Contains("Hobart", StringComparison.OrdinalIgnoreCase) || t.Contains("Tasmania", StringComparison.OrdinalIgnoreCase)) return "Australia/Hobart";
        if (t.Equals("UTC", StringComparison.OrdinalIgnoreCase) || t.Equals("GMT", StringComparison.OrdinalIgnoreCase)) return "UTC";
        return "Australia/Sydney";
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+'-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"\b(?<h>\d{1,2})(:(?<m>\d{2}))?\s*(?<ap>am|pm)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TimeOfDay();

    [GeneratedRegex(@"\b(?<d>\d{1,2})\s+(?<mon>[A-Za-z]{3,9})\.?,?\s+(?<y>\d{4})\b")]
    private static partial Regex DayMonthYear();

    [GeneratedRegex(@"\b(?<mon>[A-Za-z]{3,9})\.?\s+(?<d>\d{1,2}),?\s+(?<y>\d{4})\b")]
    private static partial Regex MonthDayYear();

    [GeneratedRegex(@"\(([^)]*)\)")]
    private static partial Regex ZoneInBrackets();

    [GeneratedRegex(@"(GMT|UTC)\s*(?<s>[+-])(?<h>\d{1,2})(:?(?<m>\d{2}))?", RegexOptions.IgnoreCase)]
    private static partial Regex GmtOffset();

    [GeneratedRegex(@"^Hi\s+([^\s,]+)\s*,", RegexOptions.IgnoreCase)]
    private static partial Regex HostGreeting();

    [GeneratedRegex(@"\b(practice|clinic|business|company|organi[sz]ation)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PracticeQuestion();
}

public static partial class MarketingEndpoints
{
    public const string CalendlyBy = "Calendly booking";

    private static readonly ClaimsPrincipal CalendlyActor =
        new(new ClaimsIdentity([new Claim(StaffClaims.Name, CalendlyBy)], "calendly"));

    /// <summary>
    /// A Calendly email on the lead it's about. Returns the lead, or null when it should stay a ticket instead: a booking
    /// or move from someone who is already a customer or whose details don't make a valid lead, or a cancellation with
    /// no lead to cancel on. The same email delivered twice changes nothing the second time.
    /// </summary>
    internal static Task<Lead?> RecordCalendlyEmailAsync(BackOfficeDbContext db, AuditLog audit, CalendlyBooking b,
        DateTime now, CancellationToken ct) =>
        b.Kind == CalendlyKind.Canceled ? RecordCalendlyCancellationAsync(db, audit, b, now, ct)
            : RecordCalendlyBookingAsync(db, audit, b, now, ct);

    private static string CalendlyWhen(CalendlyBooking b) =>
        b.WhenText ?? (b.StartUtc is { } s ? $"{s:yyyy-MM-dd HH:mm} UTC" : "a time to confirm");

    /// <summary>
    /// A booking (or a booking moved to a new time) becomes a lead: a website lead, or the existing lead with the same
    /// email or phone (merged), at Demo booked with the demo time and a "Run the demo" next action, owned by the Calendly
    /// host when they're a staff member and the lead has no owner. A new booking counts as a demo request; a move, or a
    /// new booking while a demo is already booked (how some calendars report a move), only moves the time.
    /// </summary>
    private static async Task<Lead?> RecordCalendlyBookingAsync(BackOfficeDbContext db, AuditLog audit, CalendlyBooking b,
        DateTime now, CancellationToken ct)
    {
        var what = b.EventType is null ? "a demo" : $"\"{b.EventType}\"";
        var when = CalendlyWhen(b);
        var booked = $"Booked {what} on Calendly for {when}.";
        var lead = new Lead { CreatedUtc = now, UpdatedUtc = now, Source = LeadSources.Website };
        var practice = b.PracticeName ?? $"{b.InviteeName} (Calendly booking)";
        var notes = b.Answers is null ? booked : $"{booked}\n\nTheir answers:\n{b.Answers}";
        if (ApplyLead(lead, new LeadRequest(LeadSources.Website, practice, b.InviteeName, b.InviteeEmail, b.Phone, null, null,
                null, null, null, null, notes)) is not null)
            return null;

        var index = await MarketingRules.CustomerIndexAsync(db, ct);
        if (index.Match(b.PracticeName, lead.ContactPhone, null, lead.ContactEmail) is not null) return null;

        var existing = await LeadQualification.FindDuplicateAsync(db, lead.ContactEmail, lead.ContactPhone, null, ct);
        if (existing is not null && b.StartUtc is { } again && existing.DemoAtUtc == again) return existing;
        var moving = existing is not null && existing.Status == LeadStatuses.DemoBooked && existing.DemoAtUtc is not null &&
                     existing.DemoCompletedUtc is null;
        var isMove = b.Kind == CalendlyKind.Rescheduled || moving;

        var (saved, _) = await SaveOrMergeLeadAsync(db, lead, CalendlyActor, "a Calendly booking", audit, now, ct);
        if (!isMove) RecordSignal(db, saved, IntentSignals.DemoRequest, booked.TrimEnd('.'), CalendlyBy, now);

        var old = saved.Status;
        if (old is not (LeadStatuses.DoNotContact or LeadStatuses.Won))
        {
            saved.Status = LeadStatuses.DemoBooked;
            if (old == LeadStatuses.DemoBooked)
                CalendlyNote(db, saved, $"Demo {(isMove ? "moved" : "booked")} on Calendly to {when}", now);
            else
                AddStatusEvent(db, saved, old, LeadStatuses.DemoBooked, CalendlyBy, now,
                    $"{old} -> {LeadStatuses.DemoBooked} ({(isMove ? "moved" : "booked")} on Calendly for {when})");
        }
        if (b.StartUtc is { } start)
        {
            saved.DemoAtUtc = start;
            saved.DemoCompletedUtc = null;
            saved.NextAction = Clean($"Run the demo (booked on Calendly{(b.EventType is null ? "" : ": " + b.EventType)})", 300);
            saved.NextActionDueUtc = start;
        }
        else
        {
            saved.NextAction = "Confirm the demo time (booked on Calendly; the time couldn't be read)";
            saved.NextActionDueUtc = now;
        }
        if (saved.OwnerId is null && b.HostFirstName is { Length: > 1 } host)
        {
            var staff = await db.StaffUsers.AsNoTracking().Where(u => u.IsActive)
                .Select(u => new { u.Id, u.Name }).ToListAsync(ct);
            var hosts = staff.Where(u => u.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?
                .Equals(host, StringComparison.OrdinalIgnoreCase) == true).ToList();
            if (hosts.Count == 1) saved.OwnerId = hosts[0].Id;
        }
        saved.UpdatedUtc = now;
        await RescoreAsync(db, saved, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditActorTypes.System, "calendly", CalendlyBy, MarketingAuditActions.LeadStatus,
            $"lead {saved.Id}", AuditStatus.Success,
            Clean($"{old} -> {saved.Status}: demo {(isMove ? "moved to" : "booked for")} " +
                  $"{(b.StartUtc is { } t ? $"{t:yyyy-MM-dd HH:mm} UTC" : "an unknown time")}", 500));
        return saved;
    }

    /// <summary>
    /// A cancelled booking, on the lead with the same email or phone. When it's the lead's booked demo, the demo is taken
    /// off and the lead goes to Follow up with "rebook it" due the next day (as a no-show does). The old slot of a moved
    /// booking, or a slot that isn't the booked one any more, is only noted. Null when there's no lead (it stays a ticket).
    /// </summary>
    private static async Task<Lead?> RecordCalendlyCancellationAsync(BackOfficeDbContext db, AuditLog audit,
        CalendlyBooking b, DateTime now, CancellationToken ct)
    {
        var email = Clean(b.InviteeEmail, 254)?.ToLowerInvariant();
        var lead = await LeadQualification.FindDuplicateAsync(db, email, Clean(b.Phone, 40), null, ct);
        if (lead is null) return null;

        var when = CalendlyWhen(b);
        var why = b.CancelReason is null ? "" : $" Reason: {b.CancelReason}";
        var isBooked = lead.Status == LeadStatuses.DemoBooked && lead.DemoAtUtc is not null && lead.DemoCompletedUtc is null &&
                       (b.StartUtc is null || b.StartUtc == lead.DemoAtUtc);
        if (b.CanceledToReschedule || !isBooked)
        {
            var note = Clean($"Calendly booking for {when} cancelled{(b.CanceledToReschedule ? " (moved to a new time)" : "")}.{why}", 1000)!;
            var seen = await db.Set<LeadEvent>().AnyAsync(e => e.LeadId == lead.Id && e.CreatedBy == CalendlyBy && e.Detail == note, ct);
            if (!seen)
            {
                CalendlyNote(db, lead, note, now);
                lead.UpdatedUtc = now;
                await db.SaveChangesAsync(ct);
            }
            return lead;
        }

        var old = lead.Status;
        lead.DemoAtUtc = null;
        lead.Status = LeadStatuses.FollowUp;
        lead.NextAction = Clean($"Demo cancelled on Calendly: rebook it.{why}", 300);
        lead.NextActionDueUtc = now.AddDays(1);
        lead.UpdatedUtc = now;
        AddStatusEvent(db, lead, old, LeadStatuses.FollowUp, CalendlyBy, now,
            Clean($"{old} -> {LeadStatuses.FollowUp} (demo for {when} cancelled on Calendly.{why})", 1000));
        await RescoreAsync(db, lead, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditActorTypes.System, "calendly", CalendlyBy, MarketingAuditActions.LeadStatus,
            $"lead {lead.Id}", AuditStatus.Success, Clean($"{old} -> {LeadStatuses.FollowUp}: demo cancelled on Calendly", 500));
        return lead;
    }

    /// <summary>A line in the lead's history that changes nothing (status stays the same).</summary>
    private static void CalendlyNote(BackOfficeDbContext db, Lead lead, string detail, DateTime now) =>
        db.Set<LeadEvent>().Add(new LeadEvent
        {
            LeadId = lead.Id, Kind = LeadEventKinds.Status, Code = lead.Status, CreatedBy = CalendlyBy, OccurredUtc = now,
            Detail = Clean(detail, 1000),
        });
}
