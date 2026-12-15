using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record ConsentInput(bool Given, string? Source, DateTime? GivenUtc);

public sealed record SubscriberRequest(string? Name, string? PracticeName, string? Email, string? Mobile, string? Tags,
    ConsentInput? EmailConsent, ConsentInput? SmsConsent);

public sealed record SubscriberConsentRequest(string? Channel, bool Given, string? Source, DateTime? GivenUtc);

public sealed record SequenceStepInput(Guid ContentDraftId, int DelayDays);

public sealed record SequenceRequest(string? Name, string? EnrolTag, string? EnrolLeadStatus, Guid? CampaignId,
    IReadOnlyList<SequenceStepInput>? Steps, string? EnrolTrialState = null);

public sealed record SendRequest(string? Channel, Guid ContentDraftId, string? Tag, Guid? CampaignId);

public sealed record SmsCheckRequest(Guid? ContentDraftId, string? Text);

public sealed record SubscriberDto(Guid Id, string? Name, string? PracticeName, string? Email, string? Mobile,
    IReadOnlyList<string> Tags, Guid? LeadId, string Source, ConsentDto EmailConsent, ConsentDto SmsConsent, bool EmailUnsubscribed,
    bool SmsUnsubscribed, DateTime? FirstClickUtc, DateTime? LastOpenUtc, DateTime CreatedUtc, DateTime UpdatedUtc);

public static class EngageAuditActions
{
    public const string Subscriber = "marketing.engage.subscriber";
    public const string Consent = "marketing.engage.consent";
    public const string Import = "marketing.engage.import";
    public const string Sequence = "marketing.engage.sequence";
    public const string Send = "marketing.engage.send";
    public const string Run = "marketing.engage.run";
    public const string SmsStop = "marketing.engage.sms-stop";
}

/// <summary>
/// Engage: the audience (subscribers with recorded consent per channel), nurture sequences, one-off email and SMS sends
/// to a tag. Everyone with Marketing access can look; Marketing, Admin and Platform Owner change and send. Sends,
/// imports and consent changes are audited (never message text).
/// </summary>
public static partial class MarketingEndpoints
{
    public const int MaxImportBytes = 2 * 1024 * 1024;
    public const int MaxSendRecipients = 5000;

    private static void MapEngageEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/engage/overview", EngageOverview);
        view.MapGet("/engage/subscribers", Subscribers);
        view.MapGet("/engage/subscribers/{id:guid}", SubscriberDetail);
        manage.MapPost("/engage/subscribers", CreateSubscriber);
        manage.MapPut("/engage/subscribers/{id:guid}", UpdateSubscriber);
        manage.MapPost("/engage/subscribers/{id:guid}/consent", SetSubscriberConsent);
        manage.MapPost("/engage/subscribers/from-lead/{leadId:guid}", SubscriberFromLead);
        manage.MapPost("/engage/subscribers/import", ImportSubscribers);

        view.MapGet("/engage/sequences", Sequences);
        view.MapGet("/engage/sequences/{id:guid}", SequenceDetail);
        manage.MapPost("/engage/sequences", CreateSequence);
        manage.MapPut("/engage/sequences/{id:guid}", UpdateSequence);
        manage.MapPost("/engage/sequences/{id:guid}/activate", ActivateSequence);
        manage.MapPost("/engage/sequences/{id:guid}/pause", PauseSequence);
        manage.MapPost("/engage/run", RunEngage);
        MapJourneyEndpoints(view, manage);

        view.MapPost("/engage/send/preview", SendPreview);
        manage.MapPost("/engage/send", Send);
        view.MapPost("/engage/sms/check", SmsCheck);
        view.MapGet("/engage/messages", Messages);
    }

    private static string? Channel(string? c) => c?.Trim().ToLowerInvariant() is "email" or "sms" ? c.Trim().ToLowerInvariant() : null;

    private static async Task<IResult?> GateAsync(ICampaignGate gate, Guid? campaignId, string? channel,
        Action<string?> name, CancellationToken ct)
    {
        if (campaignId is not { } id) return null;
        var check = await gate.CheckAsync(id, channel, ct);
        if (!check.Allowed) return Results.Problem(title: check.Reason ?? "This campaign can't be used.", statusCode: check.Status);
        name(check.CampaignName);
        return null;
    }

    // ---------- Overview ----------

    private static async Task<IResult> EngageOverview(BackOfficeDbContext db, MarketingSettings m, EngageSettings e,
        EngageSender sender, CancellationToken ct)
    {
        var subs = db.Set<MarketingSubscriber>().AsNoTracking();
        return Results.Ok(new
        {
            subscribers = await subs.CountAsync(ct),
            emailConsent = await subs.CountAsync(s => s.EmailConsent, ct),
            smsConsent = await subs.CountAsync(s => s.SmsConsent, ct),
            unsubscribed = await db.Set<MarketingSuppression>().CountAsync(ct),
            activeSequences = await db.Set<NurtureSequence>().CountAsync(s => s.Status == SequenceStatuses.Active, ct),
            email = new
            {
                ready = sender.EmailBlocked() is null,
                real = sender.EmailIsReal,
                missing = e.MissingForEmail(m),
                message = sender.EmailBlocked() ?? (sender.EmailIsReal
                    ? $"Marketing email goes out as {m.SenderName}."
                    : "No email provider is connected (Email:Smtp:Host), so emails are checked and recorded as simulated, not delivered."),
            },
            sms = new
            {
                real = sender.SmsIsReal,
                senderName = m.SenderName ?? "Kavanii",
                message = sender.SmsIsReal
                    ? "SMS goes out through Twilio from the support number. STOP replies are honoured straight away."
                    : "Twilio isn't connected, so SMS are checked and recorded as simulated, not delivered.",
            },
            tags = await TagCountsAsync(db, ct),
        });
    }

    private static async Task<List<object>> TagCountsAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var all = await db.Set<MarketingSubscriber>().AsNoTracking().Select(s => s.Tags).ToListAsync(ct);
        return all.SelectMany(EngageRules.ReadTags).GroupBy(t => t).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Take(200).Select(g => (object)new { tag = g.Key, count = g.Count() }).ToList();
    }

    // ---------- Subscribers ----------

    private static SubscriberDto Dto(MarketingSubscriber s, HashSet<string> emailOff, HashSet<string> phoneOff) =>
        new(s.Id, s.Name, s.PracticeName, s.Email, s.Mobile, EngageRules.ReadTags(s.Tags), s.LeadId, s.Source,
            new ConsentDto(s.EmailConsent, s.EmailConsentUtc, s.EmailConsentSource),
            new ConsentDto(s.SmsConsent, s.SmsConsentUtc, s.SmsConsentSource),
            s.Email is not null && emailOff.Contains(s.Email), s.Mobile is not null && phoneOff.Contains(s.Mobile),
            s.FirstClickUtc, s.LastOpenUtc, s.CreatedUtc, s.UpdatedUtc);

    private static async Task<(HashSet<string> Email, HashSet<string> Phone)> SuppressionSetsAsync(BackOfficeDbContext db,
        IEnumerable<MarketingSubscriber> rows, CancellationToken ct)
    {
        var emails = rows.Select(r => r.Email).OfType<string>().ToList();
        var phones = rows.Select(r => r.Mobile).OfType<string>().ToList();
        var e = await db.Set<MarketingSuppression>().AsNoTracking().Where(s => s.Kind == "email" && emails.Contains(s.Value))
            .Select(s => s.Value).ToListAsync(ct);
        var p = await db.Set<MarketingSuppression>().AsNoTracking().Where(s => s.Kind == "phone" && phones.Contains(s.Value))
            .Select(s => s.Value).ToListAsync(ct);
        return (e.ToHashSet(), p.ToHashSet());
    }

    private static async Task<IResult> Subscribers(string? q, string? tag, string? consent, BackOfficeDbContext db,
        CancellationToken ct)
    {
        var query = db.Set<MarketingSubscriber>().AsNoTracking();
        if (EngageRules.Tag(tag) is { } t) { var key = "," + t + ","; query = query.Where(s => s.Tags.Contains(key)); }
        if (consent == "email") query = query.Where(s => s.EmailConsent);
        else if (consent == "sms") query = query.Where(s => s.SmsConsent);
        else if (consent == "none") query = query.Where(s => !s.EmailConsent && !s.SmsConsent);
        if (Clean(q, 100)?.ToLowerInvariant() is { } text)
            query = query.Where(s => (s.Name != null && s.Name.ToLower().Contains(text)) ||
                                     (s.PracticeName != null && s.PracticeName.ToLower().Contains(text)) ||
                                     (s.Email != null && s.Email.Contains(text)) || (s.Mobile != null && s.Mobile.Contains(text)));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(s => s.UpdatedUtc).Take(500).ToListAsync(ct);
        var (e, p) = await SuppressionSetsAsync(db, rows, ct);
        return Results.Ok(new { total, items = rows.Select(r => Dto(r, e, p)).ToList() });
    }

    private static async Task<object> SubscriberDetailAsync(BackOfficeDbContext db, MarketingSubscriber s, CancellationToken ct)
    {
        var (e, p) = await SuppressionSetsAsync(db, [s], ct);
        var history = await db.Set<MarketingConsentEvent>().AsNoTracking().Where(x => x.SubscriberId == s.Id)
            .OrderByDescending(x => x.RecordedUtc).Take(50).ToListAsync(ct);
        var messages = await db.Set<MarketingMessage>().AsNoTracking().Where(x => x.SubscriberId == s.Id)
            .OrderByDescending(x => x.CreatedUtc).Take(50).ToListAsync(ct);
        var titles = await ContentTitlesAsync(db, messages.Select(x => x.ContentDraftId), ct);
        var enrolments = await db.Set<NurtureEnrolment>().AsNoTracking().Where(x => x.SubscriberId == s.Id).ToListAsync(ct);
        var seqIds = enrolments.Select(x => x.SequenceId).ToList();
        var seqNames = await db.Set<NurtureSequence>().AsNoTracking().Where(x => seqIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var lead = s.LeadId is { } lid
            ? await db.Set<Lead>().AsNoTracking().Where(l => l.Id == lid)
                .Select(l => new { l.Id, l.PracticeName, l.Status, l.Score, l.NextAction, l.NextActionDueUtc, l.EngagedUtc })
                .FirstOrDefaultAsync(ct)
            : null;
        return new
        {
            subscriber = Dto(s, e, p),
            lead,
            consentHistory = history.Select(x => new { x.Channel, x.Given, x.Source, x.EffectiveUtc, x.RecordedBy, x.RecordedUtc }),
            messages = messages.Select(x => new
            {
                x.Id, x.Channel, x.Kind, x.Status, title = titles.GetValueOrDefault(x.ContentDraftId), x.CreatedUtc,
                x.FirstOpenUtc, x.Opens, x.FirstClickUtc, x.Clicks,
            }),
            sequences = enrolments.Select(x => new
            {
                x.SequenceId, name = seqNames.GetValueOrDefault(x.SequenceId), x.Status, x.StopReason, x.NextPosition,
                x.NextDueUtc, x.EnrolledUtc,
            }),
        };
    }

    private static async Task<Dictionary<Guid, string>> ContentTitlesAsync(BackOfficeDbContext db, IEnumerable<Guid> ids,
        CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        return await db.Set<ContentDraft>().AsNoTracking().Where(d => wanted.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Title, ct);
    }

    private static async Task<IResult> SubscriberDetail(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        var s = await db.Set<MarketingSubscriber>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return s is null ? NotFound("subscriber") : Results.Ok(await SubscriberDetailAsync(db, s, ct));
    }

    /// <summary>A consent from a request: given needs a source, and can't be in the future.</summary>
    private static (bool Given, DateTime When, string Source)? ReadConsent(ConsentInput? c, DateTime now, out string? error)
    {
        error = null;
        if (c is null || !c.Given) return null;
        var source = Clean(c.Source, 200);
        if (source is null) { error = "Say how they agreed (for example \"signed up on the website, 3 Mar\" or \"ticked the box at the expo\")."; return null; }
        var when = c.GivenUtc is { } g ? DateTime.SpecifyKind(g, DateTimeKind.Utc) : now;
        if (when > now.AddMinutes(5)) { error = "Consent can't be in the future."; return null; }
        return (true, when, source);
    }

    private static async Task<IResult> CreateSubscriber(SubscriberRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Bad("Enter the person's details.");
        var now = Now(clock);
        var email = EngageRules.Email(request.Email);
        var mobile = EngageRules.Mobile(request.Mobile);
        if (Clean(request.Email, 254) is not null && email is null) return Bad("That email address doesn't look right.");
        if (Clean(request.Mobile, 40) is not null && mobile is null) return Bad("Enter an Australian mobile (04xx xxx xxx).");
        if (email is null && mobile is null) return Bad("Enter an email address or an Australian mobile.");
        // People who unsubscribed can't be put back on the list by staff: only they can sign up again.
        if (await EngageAudience.IsSuppressedAsync(db, "email", email, ct))
            return Problem(StatusCodes.Status409Conflict, "This email address unsubscribed, so it can't be added again by staff.");
        if (await EngageAudience.IsSuppressedAsync(db, "sms", mobile, ct))
            return Problem(StatusCodes.Status409Conflict, "This mobile opted out, so it can't be added again by staff.");
        if (email is not null && await db.Set<MarketingSubscriber>().AnyAsync(s => s.Email == email, ct))
            return Problem(StatusCodes.Status409Conflict, "Someone with this email address is already on the list.");
        if (mobile is not null && await db.Set<MarketingSubscriber>().AnyAsync(s => s.Mobile == mobile, ct))
            return Problem(StatusCodes.Status409Conflict, "Someone with this mobile is already on the list.");
        var emailConsent = ReadConsent(request.EmailConsent, now, out var e1);
        var smsConsent = ReadConsent(request.SmsConsent, now, out var e2);
        if ((e1 ?? e2) is { } error) return Bad(error);
        if (emailConsent is not null && email is null) return Bad("Email consent needs an email address.");
        if (smsConsent is not null && mobile is null) return Bad("SMS consent needs a mobile.");

        var by = StaffName(user);
        var s = new MarketingSubscriber
        {
            Name = Clean(request.Name, 200), PracticeName = Clean(request.PracticeName, 300), Email = email, Mobile = mobile,
            Tags = EngageRules.StoreTags(EngageRules.Tags(request.Tags)), LeadId = await EngageAudience.LeadForAsync(db, email, ct),
            Source = SubscriberSources.Staff, CreatedBy = by, CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<MarketingSubscriber>().Add(s);
        if (emailConsent is { } ec) EngageAudience.RecordConsent(db, s, "email", true, ec.Source, ec.When, by, now);
        if (smsConsent is { } sc) EngageAudience.RecordConsent(db, s, "sms", true, sc.Source, sc.When, by, now);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Subscriber, $"subscriber {s.Id}", AuditStatus.Success,
            $"add; email consent {(s.EmailConsent ? "yes" : "no")}, sms consent {(s.SmsConsent ? "yes" : "no")}");
        return Results.Ok(await SubscriberDetailAsync(db, s, ct));
    }

    /// <summary>Name, practice and tags. Addresses and consent change through their own steps.</summary>
    private static async Task<IResult> UpdateSubscriber(Guid id, SubscriberRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var s = await db.Set<MarketingSubscriber>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound("subscriber");
        if (request is null) return Bad("Enter the person's details.");
        s.Name = Clean(request.Name, 200);
        s.PracticeName = Clean(request.PracticeName, 300);
        s.Tags = EngageRules.StoreTags(EngageRules.Tags(request.Tags));
        s.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Subscriber, $"subscriber {s.Id}", AuditStatus.Success, "update");
        return Results.Ok(await SubscriberDetailAsync(db, s, ct));
    }

    private static async Task<IResult> SetSubscriberConsent(Guid id, SubscriberConsentRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var s = await db.Set<MarketingSubscriber>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound("subscriber");
        if (Channel(request?.Channel) is not { } channel) return Bad("Choose email or SMS.");
        var now = Now(clock);
        var by = StaffName(user);
        if (request!.Given)
        {
            var address = channel == "sms" ? s.Mobile : s.Email;
            if (address is null) return Bad(channel == "sms" ? "Add a mobile first." : "Add an email address first.");
            if (await EngageAudience.IsSuppressedAsync(db, channel, address, ct))
            {
                await audit.WriteStaffAsync(user, EngageAuditActions.Consent, $"subscriber {s.Id}", AuditStatus.Failure,
                    $"{channel} given: refused, unsubscribed");
                return Problem(StatusCodes.Status409Conflict,
                    "They unsubscribed, so staff can't record consent again. They can sign up again themselves.");
            }
            var consent = ReadConsent(new ConsentInput(true, request.Source, request.GivenUtc), now, out var error);
            if (error is not null) return Bad(error);
            EngageAudience.RecordConsent(db, s, channel, true, consent!.Value.Source, consent.Value.When, by, now);
        }
        else
        {
            // Withdrawing on someone's behalf (they asked by phone or reply): honour it like an unsubscribe.
            var address = channel == "sms" ? s.Mobile : s.Email;
            if (address is not null)
                await EngageAudience.WithdrawAsync(db, channel, address, "staff", by, now, ct);
            else EngageAudience.RecordConsent(db, s, channel, false, "staff", now, by, now);
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Consent, $"subscriber {s.Id}", AuditStatus.Success,
            $"{channel} {(request.Given ? "given" : "withdrawn")}");
        return Results.Ok(await SubscriberDetailAsync(db, s, ct));
    }

    private static async Task<IResult> SubscriberFromLead(Guid leadId, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == leadId, ct);
        if (lead is null) return NotFound("lead");
        var s = await EngageAudience.EnsureFromLeadAsync(db, lead, StaffName(user), Now(clock), ct);
        if (s is null) return Problem(StatusCodes.Status409Conflict, "This lead has no email or mobile we can use, or is do not contact.");
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Subscriber, $"subscriber {s.Id}", AuditStatus.Success, $"from lead {lead.Id}");
        return Results.Ok(await SubscriberDetailAsync(db, s, ct));
    }

    /// <summary>
    /// CSV import. The importer must confirm everyone in the file agreed to hear from Kavanii on the chosen channels and
    /// say how; that becomes each person's consent source. Unsubscribed addresses are skipped, never re-added.
    /// Existing people get the new tags and (if they hadn't) the consent.
    /// </summary>
    private static async Task<IResult> ImportSubscribers(HttpRequest http, string? channels, bool? confirmConsent,
        string? consentSource, string? tags, bool? dryRun, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var wanted = (channels ?? "email").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Channel).OfType<string>().Distinct().ToList();
        if (wanted.Count == 0) return Bad("Choose the channels they agreed to: email, SMS or both.");
        var source = Clean(consentSource, 150);
        if (dryRun != true)
        {
            if (confirmConsent != true)
                return Bad("Confirm that everyone in the file agreed to hear from Kavanii before importing.");
            if (source is null) return Bad("Say how they agreed (for example \"signed up at the 2026 Physio expo stand\").");
        }
        if (http.ContentLength is > MaxImportBytes) return Bad("The file is too big. Import up to 2 MB at a time.");
        string text;
        using (var reader = new StreamReader(http.Body))
        {
            var buffer = new char[MaxImportBytes + 1];
            var read = await reader.ReadBlockAsync(buffer.AsMemory(), ct);
            if (read > MaxImportBytes) return Bad("The file is too big. Import up to 2 MB at a time.");
            text = new string(buffer, 0, read);
        }
        var (rows, problem) = EngageRules.ParseSubscriberCsv(text);
        if (problem is not null) return Bad(problem);
        var extraTags = EngageRules.Tags(tags);
        var now = Now(clock);
        var by = StaffName(user);
        var emailOff = (await db.Set<MarketingSuppression>().AsNoTracking().Where(s => s.Kind == "email").Select(s => s.Value).ToListAsync(ct)).ToHashSet();
        var phoneOff = (await db.Set<MarketingSuppression>().AsNoTracking().Where(s => s.Kind == "phone").Select(s => s.Value).ToListAsync(ct)).ToHashSet();
        int added = 0, updated = 0;
        var skipped = new List<object>();
        var seen = new HashSet<string>();
        foreach (var row in rows)
        {
            if (row.Problem is not null) { skipped.Add(new { line = row.Line, reason = row.Problem }); continue; }
            if ((row.Email is not null && emailOff.Contains(row.Email)) || (row.Mobile is not null && phoneOff.Contains(row.Mobile)))
            {
                skipped.Add(new { line = row.Line, reason = "Unsubscribed: not re-added" });
                continue;
            }
            if (!seen.Add(row.Email ?? row.Mobile!)) { skipped.Add(new { line = row.Line, reason = "Repeated in the file" }); continue; }
            var existing = row.Email is not null
                ? await db.Set<MarketingSubscriber>().FirstOrDefaultAsync(s => s.Email == row.Email, ct)
                : await db.Set<MarketingSubscriber>().FirstOrDefaultAsync(s => s.Mobile == row.Mobile, ct);
            if (dryRun == true) { if (existing is null) added++; else updated++; continue; }
            var s = existing;
            if (s is null)
            {
                s = new MarketingSubscriber
                {
                    Name = row.Name, PracticeName = row.Practice, Email = row.Email, Mobile = row.Mobile,
                    LeadId = await EngageAudience.LeadForAsync(db, row.Email, ct), Source = SubscriberSources.Import,
                    CreatedBy = by, CreatedUtc = now, UpdatedUtc = now,
                };
                db.Set<MarketingSubscriber>().Add(s);
                added++;
            }
            else
            {
                s.Name ??= row.Name;
                s.PracticeName ??= row.Practice;
                s.Mobile ??= row.Mobile is not null && !await db.Set<MarketingSubscriber>().AnyAsync(x => x.Mobile == row.Mobile, ct) ? row.Mobile : null;
                updated++;
            }
            s.Tags = EngageRules.StoreTags(EngageRules.ReadTags(s.Tags).Concat(row.Tags).Concat(extraTags).Distinct().Take(30));
            s.UpdatedUtc = now;
            var when = row.ConsentUtc is { } c && c <= now ? c : now;
            if (wanted.Contains("email") && s.Email is not null && !s.EmailConsent)
                EngageAudience.RecordConsent(db, s, "email", true, "Import: " + source, when, by, now);
            if (wanted.Contains("sms") && s.Mobile is not null && !s.SmsConsent)
                EngageAudience.RecordConsent(db, s, "sms", true, "Import: " + source, when, by, now);
        }
        if (dryRun != true)
        {
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, EngageAuditActions.Import, null, AuditStatus.Success,
                $"{added} added, {updated} updated, {skipped.Count} skipped; consent {string.Join("+", wanted)}");
        }
        return Results.Ok(new { dryRun = dryRun == true, added, updated, skippedCount = skipped.Count, skipped = skipped.Take(100) });
    }

    // ---------- Sequences ----------

    private static async Task<object> SequenceDtoAsync(BackOfficeDbContext db, NurtureSequence seq, CancellationToken ct)
    {
        var steps = await db.Set<NurtureStep>().AsNoTracking().Where(s => s.SequenceId == seq.Id).OrderBy(s => s.Position).ToListAsync(ct);
        var contentIds = steps.Select(s => s.ContentDraftId).ToList();
        var content = await db.Set<ContentDraft>().AsNoTracking().Where(d => contentIds.Contains(d.Id))
            .Select(d => new { d.Id, d.Title, d.Status, d.Type }).ToDictionaryAsync(d => d.Id, ct);
        var enrolments = await db.Set<NurtureEnrolment>().AsNoTracking().Where(e => e.SequenceId == seq.Id)
            .GroupBy(e => e.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var sent = await db.Set<MarketingMessage>().AsNoTracking().Where(m => m.SequenceId == seq.Id)
            .GroupBy(m => m.StepId).Select(g => new { g.Key, Count = g.Count(), Opens = g.Count(x => x.FirstOpenUtc != null), Clicks = g.Count(x => x.FirstClickUtc != null) })
            .ToListAsync(ct);
        return new
        {
            seq.Id, seq.Name, seq.EnrolTag, seq.EnrolLeadStatus, seq.EnrolTrialState,
            enrolTrialStateLabel = seq.EnrolTrialState is null ? null : Trials.TrialStates.Label(seq.EnrolTrialState), seq.CampaignId, seq.CampaignName, seq.Status, seq.CreatedBy,
            seq.CreatedUtc, seq.UpdatedUtc,
            steps = steps.Select(s =>
            {
                var c = content.GetValueOrDefault(s.ContentDraftId);
                var st = sent.FirstOrDefault(x => x.Key == s.Id);
                return new
                {
                    s.Id, s.Position, s.DelayDays, s.ContentDraftId, contentTitle = c?.Title, contentStatus = c?.Status,
                    ready = c is not null && c.Type == ContentTypes.Email && c.Status is ContentStatuses.Approved or ContentStatuses.Published,
                    sent = st?.Count ?? 0, opened = st?.Opens ?? 0, clicked = st?.Clicks ?? 0,
                };
            }),
            enrolled = new
            {
                active = enrolments.GetValueOrDefault(EnrolmentStatuses.Active),
                completed = enrolments.GetValueOrDefault(EnrolmentStatuses.Completed),
                stopped = enrolments.GetValueOrDefault(EnrolmentStatuses.Stopped),
            },
        };
    }

    private static async Task<IResult> Sequences(BackOfficeDbContext db, CancellationToken ct)
    {
        var rows = await db.Set<NurtureSequence>().AsNoTracking().OrderByDescending(s => s.UpdatedUtc).Take(200).ToListAsync(ct);
        var list = new List<object>();
        foreach (var s in rows) list.Add(await SequenceDtoAsync(db, s, ct));
        return Results.Ok(new { items = list });
    }

    private static async Task<IResult> SequenceDetail(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        var s = await db.Set<NurtureSequence>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return NotFound("sequence");
        var recent = await db.Set<NurtureEnrolment>().AsNoTracking().Where(e => e.SequenceId == id)
            .OrderByDescending(e => e.UpdatedUtc).Take(100).ToListAsync(ct);
        var subIds = recent.Select(e => e.SubscriberId).ToList();
        var names = await db.Set<MarketingSubscriber>().AsNoTracking().Where(x => subIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name ?? x.Email ?? x.Mobile ?? "", ct);
        return Results.Ok(new
        {
            sequence = await SequenceDtoAsync(db, s, ct),
            enrolments = recent.Select(e => new
            {
                e.Id, e.SubscriberId, name = names.GetValueOrDefault(e.SubscriberId), e.Status, e.StopReason, e.NextPosition,
                e.NextDueUtc, e.EnrolledUtc,
            }),
        });
    }

    private static async Task<string?> ApplySequenceAsync(BackOfficeDbContext db, NurtureSequence seq, SequenceRequest r,
        bool stepsLocked, CancellationToken ct)
    {
        var name = Clean(r.Name, 200);
        if (name is null) return "Name the sequence.";
        var tag = EngageRules.Tag(r.EnrolTag);
        var status = Clean(r.EnrolLeadStatus, 20);
        if (status is not null && !LeadStatuses.All.Contains(status)) return "Choose a valid lead status.";
        if (status is LeadStatuses.DoNotContact or LeadStatuses.Won) return "Choose an open lead status.";
        var trial = Clean(r.EnrolTrialState, 30);
        if (trial is not null && !Trials.TrialStates.All.Contains(trial)) return "Choose a valid trial state.";
        if (trial is not null && (tag is not null || status is not null))
            return "A trial lifecycle sequence enrols by trial state only; remove the tag and lead status.";
        if (tag is null && status is null && trial is null)
            return "Say who joins: subscribers with a tag, leads at a status, or practices at a trial state.";
        seq.Name = name;
        seq.EnrolTag = tag;
        seq.EnrolLeadStatus = status;
        seq.EnrolTrialState = trial;
        seq.CampaignId = r.CampaignId;
        if (stepsLocked || r.Steps is null) return null;
        if (r.Steps.Count is 0 or > 20) return "Add 1 to 20 steps.";
        if (r.Steps.Any(s => s.DelayDays is < 0 or > 365)) return "Each step's delay is 0 to 365 days.";
        var ids = r.Steps.Select(s => s.ContentDraftId).Distinct().ToList();
        var content = await db.Set<ContentDraft>().AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        if (ids.Any(id => !content.TryGetValue(id, out var d) || d.Type != ContentTypes.Email))
            return "Each step needs email content.";
        db.Set<NurtureStep>().RemoveRange(await db.Set<NurtureStep>().Where(s => s.SequenceId == seq.Id).ToListAsync(ct));
        var position = 1;
        foreach (var s in r.Steps)
            db.Set<NurtureStep>().Add(new NurtureStep
            {
                SequenceId = seq.Id, Position = position++, DelayDays = s.DelayDays, ContentDraftId = s.ContentDraftId,
            });
        return null;
    }

    private static async Task<IResult> CreateSequence(SequenceRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Bad("Enter the sequence's details.");
        var now = Now(clock);
        var seq = new NurtureSequence { CreatedBy = StaffName(user), CreatedUtc = now, UpdatedUtc = now };
        if (await GateAsync(gate, request.CampaignId, CampaignChannels.Email, n => seq.CampaignName = n, ct) is { } refused) return refused;
        if (request.Steps is null || request.Steps.Count == 0) return Bad("Add at least one step.");
        if (await ApplySequenceAsync(db, seq, request, false, ct) is { } error) return Bad(error);
        db.Set<NurtureSequence>().Add(seq);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Sequence, $"sequence {seq.Id}", AuditStatus.Success, "create");
        return Results.Ok(await SequenceDtoAsync(db, seq, ct));
    }

    /// <summary>Steps can change only until someone has joined (so nobody gets a step twice or skips one).</summary>
    private static async Task<IResult> UpdateSequence(Guid id, SequenceRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var seq = await db.Set<NurtureSequence>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (seq is null) return NotFound("sequence");
        if (request is null) return Bad("Enter the sequence's details.");
        if (request.CampaignId != seq.CampaignId &&
            await GateAsync(gate, request.CampaignId, CampaignChannels.Email, n => seq.CampaignName = n, ct) is { } refused) return refused;
        if (request.CampaignId is null) seq.CampaignName = null;
        var locked = await db.Set<NurtureEnrolment>().AnyAsync(e => e.SequenceId == id, ct);
        if (locked && request.Steps is not null)
        {
            var current = await db.Set<NurtureStep>().AsNoTracking().Where(s => s.SequenceId == id).OrderBy(s => s.Position)
                .Select(s => new { s.ContentDraftId, s.DelayDays }).ToListAsync(ct);
            if (!current.Select(s => (s.ContentDraftId, s.DelayDays)).SequenceEqual(request.Steps.Select(s => (s.ContentDraftId, s.DelayDays))))
                return Problem(StatusCodes.Status409Conflict,
                    "People have already joined this sequence, so its steps can't change. Make a new sequence instead.");
        }
        if (await ApplySequenceAsync(db, seq, request, locked, ct) is { } error) return Bad(error);
        seq.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Sequence, $"sequence {seq.Id}", AuditStatus.Success, "update");
        return Results.Ok(await SequenceDtoAsync(db, seq, ct));
    }

    private static async Task<IResult> ActivateSequence(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, ICampaignGate gate,
        EngageSender sender, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var seq = await db.Set<NurtureSequence>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (seq is null) return NotFound("sequence");
        if (sender.EmailBlocked() is { } blocked) return Problem(StatusCodes.Status409Conflict, blocked);
        var steps = await db.Set<NurtureStep>().AsNoTracking().Where(s => s.SequenceId == id).ToListAsync(ct);
        if (steps.Count == 0) return Problem(StatusCodes.Status409Conflict, "Add at least one step.");
        var ids = steps.Select(s => s.ContentDraftId).ToList();
        var content = await db.Set<ContentDraft>().AsNoTracking().Where(d => ids.Contains(d.Id)).ToListAsync(ct);
        foreach (var step in steps.OrderBy(s => s.Position))
            if (EngageRules.CannotSendContent(content.FirstOrDefault(d => d.Id == step.ContentDraftId), "email") is { } why)
                return Problem(StatusCodes.Status409Conflict, $"Step {step.Position}: {why}");
        if (await GateAsync(gate, seq.CampaignId, CampaignChannels.Email, n => seq.CampaignName = n, ct) is { } refused) return refused;
        seq.Status = SequenceStatuses.Active;
        seq.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Sequence, $"sequence {seq.Id}", AuditStatus.Success, "activate");
        return Results.Ok(await SequenceDtoAsync(db, seq, ct));
    }

    private static async Task<IResult> PauseSequence(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var seq = await db.Set<NurtureSequence>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (seq is null) return NotFound("sequence");
        seq.Status = SequenceStatuses.Paused;
        seq.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Sequence, $"sequence {seq.Id}", AuditStatus.Success, "pause");
        return Results.Ok(await SequenceDtoAsync(db, seq, ct));
    }

    private static async Task<IResult> RunEngage(HttpContext http, ClaimsPrincipal user, AuditLog audit, CancellationToken ct)
    {
        var result = await EngageJobs.RunAsync(http.RequestServices, ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Run, null, AuditStatus.Success,
            $"{result.Enrolled} enrolled, {result.Sent} sent, {result.Stopped} stopped, {result.Completed} completed");
        return Results.Ok(result);
    }

    // ---------- One-off sends ----------

    private sealed record Planned(List<(MarketingSubscriber S, string? Reason)> People, ContentDraft? Content, string? Problem);

    /// <summary>Everyone with the tag, and whether each can get this content on this channel now (and why not).</summary>
    private static async Task<Planned> PlanSendAsync(BackOfficeDbContext db, EngageSender sender, string channel, Guid contentId,
        string tag, Func<MarketingSubscriber, Task<string?>>? extra, CancellationToken ct)
    {
        var content = await db.Set<ContentDraft>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == contentId, ct);
        if (EngageRules.CannotSendContent(content, channel) is { } bad) return new Planned([], content, bad);
        var key = "," + tag + ",";
        var people = await db.Set<MarketingSubscriber>().Where(s => s.Tags.Contains(key)).OrderBy(s => s.Name).ToListAsync(ct);
        var suppressed = await sender.SuppressedAsync(channel, ct);
        var leadIds = people.Select(p => p.LeadId).OfType<Guid>().ToList();
        var dnc = (await db.Set<Lead>().AsNoTracking().Where(l => leadIds.Contains(l.Id) && l.Status == LeadStatuses.DoNotContact)
            .Select(l => l.Id).ToListAsync(ct)).ToHashSet();
        var list = new List<(MarketingSubscriber, string?)>();
        foreach (var s in people)
        {
            var address = channel == "sms" ? s.Mobile : s.Email;
            var reason = EngageRules.CannotMessage(s, channel, address is not null && suppressed.Contains(address))
                         ?? (s.LeadId is { } l && dnc.Contains(l) ? "Lead marked do not contact" : null);
            if (reason is null && extra is not null) reason = await extra(s);
            list.Add((s, reason));
        }
        return new Planned(list, content, null);
    }

    private static Func<MarketingSubscriber, Task<string?>> AlreadyGot(BackOfficeDbContext db, Guid contentId, string channel,
        CancellationToken ct) => async s =>
    {
        var key = ContentKey(contentId, channel, s.Id);
        return await db.Set<MarketingMessage>().AnyAsync(x => x.DedupeKey == key, ct) ? "Already got this" : null;
    };

    private static string ContentKey(Guid contentId, string channel, Guid subscriberId) => $"content:{contentId:N}:{channel}:{subscriberId:N}";

    private static async Task<IResult> SendPreview(SendRequest? request, BackOfficeDbContext db, EngageSender sender,
        MarketingSettings m, CancellationToken ct)
    {
        if (Channel(request?.Channel) is not { } channel) return Bad("Choose email or SMS.");
        if (EngageRules.Tag(request!.Tag) is not { } tag) return Bad("Choose a tag to send to.");
        var plan = await PlanSendAsync(db, sender, channel, request.ContentDraftId, tag, AlreadyGot(db, request.ContentDraftId, channel, ct), ct);
        if (plan.Problem is not null) return Problem(StatusCodes.Status409Conflict, plan.Problem);
        var sms = channel == "sms" ? EngageRules.ComposeSms(m.SenderName, plan.Content!.Body) : null;
        return Results.Ok(new
        {
            included = plan.People.Count(p => p.Reason is null),
            excluded = plan.People.Count(p => p.Reason is not null),
            recipients = plan.People.Where(p => p.Reason is null).Take(200)
                .Select(p => new { p.S.Id, p.S.Name, p.S.PracticeName, address = channel == "sms" ? p.S.Mobile : p.S.Email }),
            exclusions = plan.People.Where(p => p.Reason is not null).Take(200)
                .Select(p => new { p.S.Id, p.S.Name, address = channel == "sms" ? p.S.Mobile : p.S.Email, reason = p.Reason }),
            blocked = channel == "email" ? sender.EmailBlocked() : sms?.Problem,
            simulated = channel == "email" ? !sender.EmailIsReal : !sender.SmsIsReal,
            sms,
        });
    }

    private static async Task<IResult> Send(SendRequest? request, ClaimsPrincipal user, BackOfficeDbContext db, EngageSender sender,
        MarketingSettings m, ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (Channel(request?.Channel) is not { } channel) return Bad("Choose email or SMS.");
        if (EngageRules.Tag(request!.Tag) is not { } tag) return Bad("Choose a tag to send to.");
        if (channel == "email" && sender.EmailBlocked() is { } blocked) return Problem(StatusCodes.Status409Conflict, blocked);
        var batch = new MarketingBatch
        {
            Kind = MessageKinds.Broadcast, Channel = channel, Tag = tag, ContentDraftId = request.ContentDraftId,
            CampaignId = request.CampaignId, CreatedBy = StaffName(user), CreatedUtc = Now(clock),
            Simulated = channel == "email" ? !sender.EmailIsReal : !sender.SmsIsReal,
        };
        if (await GateAsync(gate, request.CampaignId, channel, n => batch.CampaignName = n, ct) is { } refused) return refused;
        var plan = await PlanSendAsync(db, sender, channel, request.ContentDraftId, tag, AlreadyGot(db, request.ContentDraftId, channel, ct), ct);
        if (plan.Problem is not null)
        {
            await audit.WriteStaffAsync(user, EngageAuditActions.Send, $"content {request.ContentDraftId}", AuditStatus.Failure, plan.Problem);
            return Problem(StatusCodes.Status409Conflict, plan.Problem);
        }
        if (channel == "sms" && EngageRules.ComposeSms(m.SenderName, plan.Content!.Body).Problem is { } tooLong)
            return Problem(StatusCodes.Status409Conflict, tooLong);
        var ready = plan.People.Where(p => p.Reason is null).ToList();
        if (ready.Count == 0) return Problem(StatusCodes.Status409Conflict, "Nobody with this tag can get this message (no consent, unsubscribed, or they already got it).");
        if (ready.Count > MaxSendRecipients)
            return Problem(StatusCodes.Status409Conflict, $"That's more than {MaxSendRecipients} people. Split the tag and send in parts.");
        db.Set<MarketingBatch>().Add(batch);
        await db.SaveChangesAsync(ct);
        var skipped = plan.People.Count - ready.Count;
        var reasons = new Dictionary<string, int>();
        foreach (var (s, _) in ready)
        {
            var key = ContentKey(plan.Content!.Id, channel, s.Id);
            var messagePlan = new MessagePlan(MessageKinds.Broadcast, key, request.CampaignId, batch.Id);
            var outcome = channel == "sms"
                ? await sender.SmsAsync(s, plan.Content, messagePlan, false, ct)
                : await sender.EmailAsync(s, plan.Content, messagePlan, false, ct);
            if (outcome.Sent) batch.Sent++;
            else
            {
                skipped++;
                reasons[outcome.Skipped!] = reasons.GetValueOrDefault(outcome.Skipped!) + 1;
            }
        }
        batch.Skipped = skipped;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Send, $"batch {batch.Id}", AuditStatus.Success,
            $"{channel} to #{tag}: {batch.Sent} {(batch.Simulated ? "simulated" : "sent")}, {skipped} left out");
        return Results.Ok(new
        {
            batchId = batch.Id, sent = batch.Sent, skipped, simulated = batch.Simulated,
            reasons = reasons.Select(r => new { reason = r.Key, count = r.Value }),
            message = batch.Simulated
                ? $"{batch.Sent} checked and recorded. Nothing was delivered because no {(channel == "sms" ? "SMS" : "email")} provider is connected."
                : $"{batch.Sent} sent.",
        });
    }

    private static async Task<IResult> SmsCheck(SmsCheckRequest? request, BackOfficeDbContext db, MarketingSettings m,
        CancellationToken ct)
    {
        var text = request?.Text;
        if (request?.ContentDraftId is { } id)
        {
            var d = await db.Set<ContentDraft>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (d is null) return NotFound("content");
            text = d.Body;
        }
        return Results.Ok(EngageRules.ComposeSms(m.SenderName, text));
    }

    private static async Task<IResult> Messages(string? channel, string? kind, BackOfficeDbContext db, CancellationToken ct)
    {
        var q = db.Set<MarketingMessage>().AsNoTracking();
        if (Channel(channel) is { } c) q = q.Where(x => x.Channel == c);
        if (Clean(kind, 20) is { } k) q = q.Where(x => x.Kind == k);
        var rows = await q.OrderByDescending(x => x.CreatedUtc).Take(200).ToListAsync(ct);
        var titles = await ContentTitlesAsync(db, rows.Select(r => r.ContentDraftId), ct);
        var batches = await db.Set<MarketingBatch>().AsNoTracking().OrderByDescending(b => b.CreatedUtc).Take(50).ToListAsync(ct);
        var batchTitles = await ContentTitlesAsync(db, batches.Select(b => b.ContentDraftId), ct);
        return Results.Ok(new
        {
            items = rows.Select(x => new
            {
                x.Id, x.Channel, x.Kind, x.Address, x.Status, title = titles.GetValueOrDefault(x.ContentDraftId), x.CampaignId,
                x.Segments, x.CreatedUtc, x.FirstOpenUtc, x.Opens, x.FirstClickUtc, x.Clicks,
            }),
            batches = batches.Select(b => new
            {
                b.Id, b.Kind, b.Channel, b.Tag, title = batchTitles.GetValueOrDefault(b.ContentDraftId), b.CampaignName,
                b.Sent, b.Skipped, b.Simulated, b.CreatedBy, b.CreatedUtc,
            }),
        });
    }
}
