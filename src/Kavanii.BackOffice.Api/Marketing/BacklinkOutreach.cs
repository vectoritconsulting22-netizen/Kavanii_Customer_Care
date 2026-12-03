using System.Security.Claims;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Outreach to one site owner about one backlink idea: the contact, where the conversation is, and when a follow-up is
/// due. Its emails (<see cref="BacklinkOutreachEmail"/>) go one at a time from the Microsoft 365 mailbox, each after a
/// person approves it (follow-ups may go on their own only in autopilot).
/// </summary>
public sealed class BacklinkOutreach
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BacklinkId { get; set; }
    public string? Domain { get; set; }

    /// <summary>Lower-case email of the site owner or editor (published on their site).</summary>
    public string ContactEmail { get; set; } = "";

    public string? ContactName { get; set; }

    /// <summary>draft, awaiting-reply, replied, no-reply or closed.</summary>
    public string Status { get; set; } = OutreachStatuses.Draft;

    public int FollowUpsSent { get; set; }

    /// <summary>When the next follow-up is due (only while awaiting a reply).</summary>
    public DateTime? NextFollowUpUtc { get; set; }

    public DateTime? RepliedUtc { get; set; }
    public string? ReplyFrom { get; set; }

    /// <summary>The start of their reply (the full reply stays in the mailbox).</summary>
    public string? ReplySnippet { get; set; }

    public string? ClosedReason { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>One email of an outreach: the first (step 0) or a follow-up (1 or 2).</summary>
public sealed class BacklinkOutreachEmail
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OutreachId { get; set; }
    public int Step { get; set; }
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";

    /// <summary>draft, sent, failed or cancelled.</summary>
    public string Status { get; set; } = OutreachEmailStatuses.Draft;

    /// <summary>Our Message-ID, so a reply's In-Reply-To finds this outreach.</summary>
    public string? MessageId { get; set; }

    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedUtc { get; set; }

    /// <summary>Sent by autopilot (a follow-up), not a person.</summary>
    public bool AutoSent { get; set; }

    public DateTime? SentUtc { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public static class OutreachStatuses
{
    public const string Draft = "draft";
    public const string AwaitingReply = "awaiting-reply";
    public const string Replied = "replied";
    public const string NoReply = "no-reply";
    public const string Closed = "closed";
    public static readonly string[] Open = [Draft, AwaitingReply];
}

public static class OutreachEmailStatuses
{
    public const string Draft = "draft";
    public const string Sent = "sent";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

public sealed class BacklinkOutreachConfiguration : IEntityTypeConfiguration<BacklinkOutreach>
{
    public void Configure(EntityTypeBuilder<BacklinkOutreach> e)
    {
        e.ToTable("MarketingBacklinkOutreach");
        e.HasKey(x => x.Id);
        e.Property(x => x.Domain).HasMaxLength(300);
        e.Property(x => x.ContactEmail).HasMaxLength(254).IsRequired();
        e.Property(x => x.ContactName).HasMaxLength(200);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.ReplyFrom).HasMaxLength(254);
        e.Property(x => x.ReplySnippet).HasMaxLength(1000);
        e.Property(x => x.ClosedReason).HasMaxLength(300);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.BacklinkId);
        e.HasIndex(x => new { x.Status, x.NextFollowUpUtc });
        e.HasIndex(x => x.ContactEmail);
    }
}

public sealed class BacklinkOutreachEmailConfiguration : IEntityTypeConfiguration<BacklinkOutreachEmail>
{
    public void Configure(EntityTypeBuilder<BacklinkOutreachEmail> e)
    {
        e.ToTable("MarketingBacklinkOutreachEmail");
        e.HasKey(x => x.Id);
        e.Property(x => x.Subject).HasMaxLength(300).IsRequired();
        e.Property(x => x.Body).HasMaxLength(10000).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.MessageId).HasMaxLength(300);
        e.Property(x => x.ApprovedBy).HasMaxLength(200);
        e.Property(x => x.Error).HasMaxLength(500);
        e.HasIndex(x => new { x.OutreachId, x.Step }).IsUnique();
        e.HasIndex(x => x.MessageId);
    }
}

public sealed record OutreachStartRequest(string? ContactEmail, string? ContactName);

public sealed record OutreachEmailEdit(string? Subject, string? Body);

public sealed record OutreachCloseRequest(string? Reason);

public static partial class OutreachRules
{
    /// <summary>At most two follow-ups, 7 days apart; no reply 7 days after the last one closes it as "no reply".</summary>
    public const int MaxFollowUps = 2;

    public const int FollowUpAfterDays = 7;

    /// <summary>Never bulk: at most this many outreach emails leave in a day, however they are approved.</summary>
    public const int MaxPerDay = 20;

    public const string AuditAction = "marketing.seo.outreach";

    public static string OptOutLine(string senderName) =>
        $"\n\n--\n{senderName}. If you'd rather not hear from us again, reply \"unsubscribe\" and we won't email you again.";

    /// <summary>Splits the "Subject: ..." first line from the drafted text.</summary>
    public static (string Subject, string Body) Split(string draft)
    {
        var text = draft.Replace("\r\n", "\n");
        if (text.StartsWith("Subject:", StringComparison.OrdinalIgnoreCase) && text.IndexOf('\n') is var nl and > 0)
            return (text[8..nl].Trim(), text[(nl + 1)..].Trim());
        return ("A link to our website", text.Trim());
    }

    public static string FollowUpBody(int step, string? contactName, string siteName, string staffName) =>
        $"Hi{(string.IsNullOrWhiteSpace(contactName) ? "" : " " + contactName.Trim().Split(' ')[0])},\n\n" +
        (step == 1
            ? "Just following up on my note below in case it got buried. Would a link be a good fit for your site?"
            : "One last follow-up from me. If now isn't the right time, no problem at all and I won't chase again.") +
        $"\n\nThanks,\n{staffName}\n{siteName}";

    public static string Subject(string first) => first.StartsWith("Re:", StringComparison.OrdinalIgnoreCase) ? first : "Re: " + first;

    /// <summary>A reply that asks us to stop.</summary>
    public static bool AsksToStop(string? text) => text is not null && StopWords().IsMatch(text.Length > 400 ? text[..400] : text);

    [GeneratedRegex(@"\b(unsubscribe|remove me|stop emailing|don't contact|do not contact|no thanks|not interested)\b", RegexOptions.IgnoreCase)]
    private static partial Regex StopWords();

    public static bool ValidEmail(string? s) =>
        s is { Length: > 5 and <= 254 } && s.Count(c => c == '@') == 1 && !s.Contains(' ') && s.IndexOf('@') > 0 && s[(s.IndexOf('@') + 1)..].Contains('.');
}

/// <summary>
/// Backlink outreach: start a conversation from a backlink idea (the drafted email, edited by a person), approve and
/// send each email from the Microsoft 365 mailbox, up to two spaced follow-ups, and replies picked up by the mailbox
/// reader. Respects the outbound emergency stop and the suppression list; never more than a few a day.
/// </summary>
public static partial class MarketingEndpoints
{
    private static void MapBacklinkOutreachEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/seo/outreach", OutreachList);
        manage.MapPost("/seo/backlinks/{id:guid}/outreach/start", OutreachStart);
        manage.MapPut("/seo/outreach/emails/{id:guid}", OutreachEditEmail);
        manage.MapPost("/seo/outreach/emails/{id:guid}/approve", OutreachApprove);
        manage.MapPost("/seo/outreach/{id:guid}/follow-up", OutreachDraftFollowUp);
        manage.MapPost("/seo/outreach/{id:guid}/close", OutreachClose);
    }

    private static async Task<IResult> OutreachList(IConfiguration config, BackOfficeDbContext db, CancellationToken ct)
    {
        var rows = await db.Set<BacklinkOutreach>().AsNoTracking().OrderByDescending(o => o.UpdatedUtc).Take(200).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var emails = (await db.Set<BacklinkOutreachEmail>().AsNoTracking().Where(e => ids.Contains(e.OutreachId)).ToListAsync(ct))
            .GroupBy(e => e.OutreachId).ToDictionary(g => g.Key, g => g.OrderBy(e => e.Step).ToList());
        var backlinkIds = rows.Select(r => r.BacklinkId).Distinct().ToList();
        var titles = await db.Set<SeoBacklink>().AsNoTracking().Where(b => backlinkIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => b.Title, ct);
        var mailbox = MailboxSettings.From(config);
        return Results.Ok(new
        {
            canSend = mailbox.SendsMail,
            mailbox = mailbox.Address,
            sendNote = mailbox.SendsMail ? null : "Outreach sends from the Microsoft 365 mailbox. Connect it in Settings → Support mailbox and turn on sending.",
            items = rows.Select(o => new
            {
                o.Id, o.BacklinkId, backlink = titles.GetValueOrDefault(o.BacklinkId), o.Domain, o.ContactEmail, o.ContactName,
                o.Status, o.FollowUpsSent, o.NextFollowUpUtc, o.RepliedUtc, o.ReplyFrom, o.ReplySnippet, o.ClosedReason,
                o.CreatedBy, o.CreatedUtc, o.UpdatedUtc,
                emails = emails.GetValueOrDefault(o.Id, []).Select(e => new
                {
                    e.Id, e.Step, e.Subject, e.Body, e.Status, e.ApprovedBy, e.ApprovedUtc, e.AutoSent, e.SentUtc, e.Error,
                }),
            }),
        });
    }

    private static async Task<IResult> OutreachStart(Guid id, OutreachStartRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var email = Clean(request?.ContactEmail, 254)?.ToLowerInvariant();
        if (!OutreachRules.ValidEmail(email)) return Bad("Enter the site's contact email address (published on their site).");
        var b = await db.Set<SeoBacklink>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound("backlink");
        var site = await db.Set<SeoSite>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == b.SiteId, ct);
        if (site is null) return NotFound("site");
        if (await EngageAudience.IsSuppressedAsync(db, "email", email, ct))
            return Problem(StatusCodes.Status409Conflict, "That address asked not to be contacted. It can't be emailed.");
        if (await db.Set<BacklinkOutreach>().AnyAsync(o => o.ContactEmail == email && OutreachStatuses.Open.Contains(o.Status), ct))
            return Problem(StatusCodes.Status409Conflict, "There's already open outreach to that address. Finish or close it first.");
        var now = Now(clock);
        var (subject, body) = OutreachRules.Split(SeoBacklinkIdeas.OutreachDraft(site, b).Replace("[Your name]", StaffName(user)));
        var name = Clean(request!.ContactName, 200);
        if (name is not null) body = body.Replace("Hi,", $"Hi {name.Split(' ')[0]},");
        var outreach = new BacklinkOutreach
        {
            BacklinkId = b.Id, Domain = b.Domain, ContactEmail = email!, ContactName = name, CreatedBy = StaffName(user),
            CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<BacklinkOutreach>().Add(outreach);
        db.Set<BacklinkOutreachEmail>().Add(new BacklinkOutreachEmail
        {
            OutreachId = outreach.Id, Step = 0, Subject = MailchimpRules.Cut(subject, 300), Body = MailchimpRules.Cut(body, 10000), CreatedUtc = now,
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, OutreachRules.AuditAction, $"outreach {outreach.Id}", AuditStatus.Success,
            $"Drafted outreach for {b.Domain ?? b.Title} (not sent)");
        return Results.Ok(new { id = outreach.Id });
    }

    private static async Task<IResult> OutreachEditEmail(Guid id, OutreachEmailEdit? request, BackOfficeDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var e = await db.Set<BacklinkOutreachEmail>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound("outreach email");
        if (e.Status != OutreachEmailStatuses.Draft) return Problem(StatusCodes.Status409Conflict, "Only a draft can be changed.");
        var subject = Clean(request?.Subject, 300);
        var body = request?.Body?.Trim();
        if (subject is null || string.IsNullOrWhiteSpace(body)) return Bad("Add a subject and a message.");
        if (body.Length > 10000) return Bad("Keep the message under 10,000 characters.");
        if (body.Contains("[Your name]")) return Bad("Replace [Your name] first.");
        e.Subject = subject;
        e.Body = body;
        var o = await db.Set<BacklinkOutreach>().FirstAsync(x => x.Id == e.OutreachId, ct);
        o.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>A person approves one email; it is sent straight away from the Microsoft 365 mailbox.</summary>
    private static async Task<IResult> OutreachApprove(Guid id, ClaimsPrincipal user, IServiceProvider sp, BackOfficeDbContext db,
        AuditLog audit, CancellationToken ct)
    {
        var e = await db.Set<BacklinkOutreachEmail>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound("outreach email");
        var result = await BacklinkOutreachSender.SendAsync(sp, e, StaffName(user), auto: false, ct);
        await audit.WriteStaffAsync(user, OutreachRules.AuditAction, $"outreach email {e.Id}",
            result is null ? AuditStatus.Success : AuditStatus.Failure, result ?? $"Approved and sent step {e.Step}");
        return result is null ? Results.Ok(new { sent = true }) : Problem(StatusCodes.Status409Conflict, result);
    }

    /// <summary>Drafts the next follow-up now (normally drafted when it falls due), for a person to approve.</summary>
    private static async Task<IResult> OutreachDraftFollowUp(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var o = await db.Set<BacklinkOutreach>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (o is null) return NotFound("outreach");
        var draft = await BacklinkOutreachJobs.DraftFollowUpAsync(db, o, StaffName(user), Now(clock), ct);
        if (draft.Problem is not null) return Problem(StatusCodes.Status409Conflict, draft.Problem);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { id = draft.Email!.Id });
    }

    private static async Task<IResult> OutreachClose(Guid id, OutreachCloseRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var o = await db.Set<BacklinkOutreach>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (o is null) return NotFound("outreach");
        o.Status = OutreachStatuses.Closed;
        o.ClosedReason = Clean(request?.Reason, 300);
        o.NextFollowUpUtc = null;
        o.UpdatedUtc = Now(clock);
        foreach (var d in await db.Set<BacklinkOutreachEmail>().Where(x => x.OutreachId == o.Id && x.Status == OutreachEmailStatuses.Draft).ToListAsync(ct))
            d.Status = OutreachEmailStatuses.Cancelled;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, OutreachRules.AuditAction, $"outreach {o.Id}", AuditStatus.Success, "Closed");
        return Results.NoContent();
    }
}

public static class BacklinkOutreachSender
{
    /// <summary>
    /// Sends one approved outreach email from the mailbox. Null when sent, otherwise why not (nothing was sent). Checks the
    /// emergency stop, the suppression list, the daily limit and that the conversation is still open. Saves.
    /// </summary>
    public static async Task<string?> SendAsync(IServiceProvider sp, BacklinkOutreachEmail e, string approvedBy, bool auto,
        CancellationToken ct)
    {
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var config = sp.GetRequiredService<IConfiguration>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        if (e.Status != OutreachEmailStatuses.Draft) return "This email has already been sent or cancelled.";
        var o = await db.Set<BacklinkOutreach>().FirstAsync(x => x.Id == e.OutreachId, ct);
        if (o.Status is OutreachStatuses.Replied or OutreachStatuses.Closed or OutreachStatuses.NoReply)
            return "This conversation is no longer open.";
        if (e.Body.Contains("[Your name]")) return "Replace [Your name] first.";
        var mailbox = MailboxSettings.From(config);
        if (!mailbox.SendsMail)
            return "Outreach sends from the Microsoft 365 mailbox. Connect it in Settings → Support mailbox and turn on sending.";
        if (await Automation.StoppedAsync(db, AutomationStops.Outbound, ct) is { } stopped) return stopped;
        if (await EngageAudience.IsSuppressedAsync(db, "email", o.ContactEmail, ct))
            return "That address asked not to be contacted. Nothing was sent.";
        var today = now.Date;
        if (await db.Set<BacklinkOutreachEmail>().CountAsync(x => x.Status == OutreachEmailStatuses.Sent && x.SentUtc >= today, ct) >= OutreachRules.MaxPerDay)
            return $"Outreach is limited to {OutreachRules.MaxPerDay} emails a day. Send this tomorrow.";
        var previous = e.Step == 0
            ? null
            : await db.Set<BacklinkOutreachEmail>().AsNoTracking()
                .Where(x => x.OutreachId == o.Id && x.Step < e.Step && x.Status == OutreachEmailStatuses.Sent)
                .OrderByDescending(x => x.Step).FirstOrDefaultAsync(ct);
        if (e.Step > 0 && previous is null) return "Send the first email before a follow-up.";

        var senderName = config["Email:FromName"] is { Length: > 0 } fn ? fn : MarketingSettings.From(config).SenderName ?? "Kavanii";
        var domain = mailbox.Address!.Split('@').Last();
        e.MessageId = $"<kbo-outreach-{e.Id:N}@{domain}>";
        var quoted = previous is null ? "" : $"\n\n> On {previous.SentUtc:d MMM yyyy} we wrote:\n> " +
                                             string.Join("\n> ", previous.Body.Split('\n').Take(20));
        var email = new OutboundEmail(o.ContactEmail, o.ContactName, e.Subject,
            e.Body + quoted + OutreachRules.OptOutLine(MarketingSettings.From(config).SenderName ?? senderName), e.MessageId, previous?.MessageId);
        try
        {
            await sp.GetRequiredService<MicrosoftMailbox>().SendAsync(mailbox, senderName, email, ct);
        }
        catch (Exception ex) when (ex is MailboxException or HttpRequestException)
        {
            e.Error = ex is MailboxException ? MailchimpRules.Cut(ex.Message, 500) : "Microsoft couldn't be reached.";
            e.MessageId = null;
            await db.SaveChangesAsync(ct);
            return e.Error;
        }
        e.Status = OutreachEmailStatuses.Sent;
        e.Error = null;
        e.SentUtc = now;
        e.ApprovedBy = MailchimpRules.Cut(approvedBy, 200);
        e.ApprovedUtc = now;
        e.AutoSent = auto;
        o.Status = OutreachStatuses.AwaitingReply;
        if (e.Step > 0) o.FollowUpsSent = Math.Max(o.FollowUpsSent, e.Step);
        o.NextFollowUpUtc = now.AddDays(OutreachRules.FollowUpAfterDays);
        o.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        return null;
    }
}

public static class BacklinkOutreachJobs
{
    public sealed record Drafted(BacklinkOutreachEmail? Email, string? Problem);

    /// <summary>Adds the next follow-up as a draft (doesn't save), or says why there isn't one.</summary>
    public static async Task<Drafted> DraftFollowUpAsync(BackOfficeDbContext db, BacklinkOutreach o, string by, DateTime now,
        CancellationToken ct)
    {
        if (o.Status != OutreachStatuses.AwaitingReply) return new(null, "Follow-ups are only for outreach that's waiting for a reply.");
        var emails = await db.Set<BacklinkOutreachEmail>().Where(x => x.OutreachId == o.Id).ToListAsync(ct);
        if (emails.Any(x => x.Status == OutreachEmailStatuses.Draft)) return new(null, "A draft is already waiting for approval.");
        var step = emails.Where(x => x.Status == OutreachEmailStatuses.Sent).Select(x => x.Step).DefaultIfEmpty(-1).Max() + 1;
        if (step == 0) return new(null, "Send the first email before a follow-up.");
        if (step > OutreachRules.MaxFollowUps) return new(null, $"That's the most follow-ups ({OutreachRules.MaxFollowUps}).");
        var first = emails.First(x => x.Step == 0);
        var site = await (from b in db.Set<SeoBacklink>() join s in db.Set<SeoSite>() on b.SiteId equals s.Id
                          where b.Id == o.BacklinkId select s.Name).FirstOrDefaultAsync(ct) ?? "Kavanii";
        var cancelled = emails.FirstOrDefault(x => x.Step == step);
        if (cancelled is not null) db.Set<BacklinkOutreachEmail>().Remove(cancelled);
        var draft = new BacklinkOutreachEmail
        {
            OutreachId = o.Id, Step = step, Subject = MailchimpRules.Cut(OutreachRules.Subject(first.Subject), 300),
            Body = OutreachRules.FollowUpBody(step, o.ContactName, site, first.ApprovedBy ?? by), CreatedUtc = now,
        };
        db.Set<BacklinkOutreachEmail>().Add(draft);
        o.UpdatedUtc = now;
        return new(draft, null);
    }

    /// <summary>
    /// From the engage loop: due follow-ups are drafted (approval mode) or drafted and sent (autopilot; the first email
    /// always needs a person). Advisory drafts nothing. Outreach with no reply 7 days after the last follow-up is
    /// marked "no reply". Returns how many follow-ups were sent automatically.
    /// </summary>
    public static async Task<int> RunAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var mode = await Automation.ModeAsync(db, AutomationActivities.BacklinkOutreach, ct);
        var due = await db.Set<BacklinkOutreach>()
            .Where(o => o.Status == OutreachStatuses.AwaitingReply && o.NextFollowUpUtc != null && o.NextFollowUpUtc <= now)
            .OrderBy(o => o.NextFollowUpUtc).Take(50).ToListAsync(ct);
        var sent = 0;
        foreach (var o in due)
        {
            if (o.FollowUpsSent >= OutreachRules.MaxFollowUps)
            {
                o.Status = OutreachStatuses.NoReply;
                o.NextFollowUpUtc = null;
                o.UpdatedUtc = now;
                continue;
            }
            if (mode == AutomationModes.Advisory) continue;
            var pending = await db.Set<BacklinkOutreachEmail>()
                .FirstOrDefaultAsync(x => x.OutreachId == o.Id && x.Status == OutreachEmailStatuses.Draft, ct);
            if (pending is null)
            {
                var drafted = await DraftFollowUpAsync(db, o, "Automation", now, ct);
                if (drafted.Email is null) continue;
                pending = drafted.Email;
                await db.SaveChangesAsync(ct);
            }
            if (mode == AutomationModes.Autopilot && pending.Step > 0 &&
                await BacklinkOutreachSender.SendAsync(sp, pending, "Autopilot", auto: true, ct) is null)
                sent++;
        }
        await db.SaveChangesAsync(ct);
        return sent;
    }
}

public static class BacklinkOutreachReplies
{
    /// <summary>
    /// Called by the support mailbox reader for each new message, before it becomes a ticket. A reply to outreach is
    /// matched by In-Reply-To (our Message-ID survives Graph's MIME send), or else by the sender's address while that
    /// outreach is waiting for a reply. A match records the reply, stops follow-ups and doesn't become a ticket. A reply
    /// asking us to stop suppresses the address. True when matched. Doesn't save.
    /// </summary>
    public static async Task<bool> MatchAsync(BackOfficeDbContext db, MailboxMessage m, DateTime now, CancellationToken ct)
    {
        BacklinkOutreach? o = null;
        if (m.InReplyTo is { Length: > 0 } inReplyTo)
        {
            var id = inReplyTo.Trim();
            var email = await db.Set<BacklinkOutreachEmail>().AsNoTracking().FirstOrDefaultAsync(x => x.MessageId == id, ct);
            if (email is not null) o = await db.Set<BacklinkOutreach>().FirstOrDefaultAsync(x => x.Id == email.OutreachId, ct);
        }
        var from = m.From?.Trim().ToLowerInvariant();
        if (o is null && from is not null)
            o = await db.Set<BacklinkOutreach>().Where(x => x.ContactEmail == from && x.Status == OutreachStatuses.AwaitingReply)
                .OrderByDescending(x => x.UpdatedUtc).FirstOrDefaultAsync(ct);
        if (o is null) return false;
        if (o.Status != OutreachStatuses.Closed) o.Status = OutreachStatuses.Replied;
        o.RepliedUtc ??= m.ReceivedUtc;
        o.ReplyFrom = from is null ? null : MailchimpRules.Cut(from, 254);
        o.ReplySnippet = m.Text is null ? null : MailchimpRules.Cut(m.Text.Trim(), 1000);
        o.NextFollowUpUtc = null;
        o.UpdatedUtc = now;
        foreach (var d in await db.Set<BacklinkOutreachEmail>().Where(x => x.OutreachId == o.Id && x.Status == OutreachEmailStatuses.Draft).ToListAsync(ct))
            d.Status = OutreachEmailStatuses.Cancelled;
        if (OutreachRules.AsksToStop(m.Text) || OutreachRules.AsksToStop(m.Subject))
            await MarketingEndpoints.SuppressAsync(db, "email", o.ContactEmail, "reply", now, ct);
        return true;
    }

    /// <summary>Command centre: drafts waiting for approval and replies waiting for a person.</summary>
    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var list = new List<RecommendationCandidate>();
        var drafts = await (from e in db.Set<BacklinkOutreachEmail>().AsNoTracking()
                            join o in db.Set<BacklinkOutreach>().AsNoTracking() on e.OutreachId equals o.Id
                            where e.Status == OutreachEmailStatuses.Draft && o.Status != OutreachStatuses.Closed
                            orderby e.CreatedUtc
                            select new { e.Id, e.Step, e.CreatedUtc, o.Domain, o.ContactEmail }).Take(10).ToListAsync(ct);
        foreach (var d in drafts)
            list.Add(new(RecommendationSources.BacklinkOutreach, $"outreach-draft:{d.Id}", "seo",
                d.Step == 0 ? $"Approve the outreach email to {d.Domain ?? d.ContactEmail}" : $"Approve follow-up {d.Step} to {d.Domain ?? d.ContactEmail}",
                "Backlink outreach emails go out only after a person approves each one.",
                $"Drafted {d.CreatedUtc:d MMM yyyy} for {d.ContactEmail}.", RecommendationImpacts.Medium, "none", d.Step > 0, true,
                "#/marketing/link-outreach", Urgency: Math.Min(10, (int)(now - d.CreatedUtc).TotalDays)));
        var replies = await db.Set<BacklinkOutreach>().AsNoTracking().Where(o => o.Status == OutreachStatuses.Replied)
            .OrderBy(o => o.RepliedUtc).Take(10).ToListAsync(ct);
        foreach (var o in replies)
            list.Add(new(RecommendationSources.BacklinkOutreach, $"outreach-reply:{o.Id}", "seo",
                $"Answer {o.ContactName ?? o.ContactEmail} about a link on {o.Domain ?? "their site"}",
                "They replied to backlink outreach. Answer from the mailbox, then close the outreach.",
                o.ReplySnippet is null ? null : $"“{MailchimpRules.Cut(o.ReplySnippet, 200)}”", RecommendationImpacts.High, "none", false, true,
                "#/marketing/link-outreach", Urgency: Math.Min(15, (int)(now - (o.RepliedUtc ?? now)).TotalDays * 3)));
        return list;
    }
}
