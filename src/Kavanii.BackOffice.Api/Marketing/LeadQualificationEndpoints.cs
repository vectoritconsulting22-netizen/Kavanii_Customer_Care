using System.Security.Claims;
using System.Text;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

// ---------- DTOs ----------

public sealed record IntentCountsDto(int WebsiteForms, int DemoRequests, int EmailClicks, int Replies, DateTime? LastUtc);

public sealed record AttributionDto(string? Channel, string? LandingPage, string? Referrer, string? UtmSource,
    string? UtmMedium, string? UtmCampaign, string? UtmTerm, string? UtmContent, DateTime? FirstTouchUtc,
    Guid? CampaignId);

public sealed record LeadEventDto(Guid Id, string Kind, string? Code, string? Detail, string? LandingPage,
    string? Referrer, string? UtmSource, string? UtmMedium, string? UtmCampaign, string? UtmTerm, string? UtmContent,
    string CreatedBy, DateTime OccurredUtc);

public sealed record LeadBriefingDto(Guid Id, string Body, bool AiDrafted, Guid OwnerId, string? OwnerName,
    string? NextAction, DateTime? NextActionDueUtc, int ScoreAtHandover, string CreatedBy, DateTime CreatedUtc);

public sealed record LeadQualificationDto(Guid LeadId, string Stage, DateTime? MqlUtc, DateTime? SqlUtc,
    DateTime? HandedOverUtc, int Threshold, int Score, IReadOnlyList<ScoreReason> FitReasons,
    IReadOnlyList<ScoreReason> IntentReasons, IntentCountsDto Signals, string? CurrentSoftware,
    AttributionDto Attribution, Guid? OwnerId, string? OwnerName, string? NextAction, DateTime? NextActionDueUtc,
    IReadOnlyList<LeadEventDto> History, IReadOnlyList<LeadBriefingDto> Briefings, bool CanHandover,
    string? HandoverBlockedReason);

public sealed record LeadTouchRequest(string? LandingPage, string? Referrer, string? UtmSource, string? UtmMedium,
    string? UtmCampaign, string? UtmTerm, string? UtmContent, string? Note);

public sealed record LeadSignalRequest(string? Kind, string? Detail);

public sealed record LeadHandoverRequest(Guid? OwnerId, string? NextAction, DateTime? NextActionDueUtc);

public sealed record LeadNextActionRequest(string? NextAction, DateTime? NextActionDueUtc);

public sealed record LeadCaptureRequest(string? Source, string? PracticeName, string? ContactName, string? ContactEmail,
    string? ContactPhone, string? Website, string? Specialty, string? Suburb, string? State, string? Postcode,
    string? SizeEstimate, string? CurrentSoftware, string? Notes, string? Signal, string? LandingPage, string? Referrer,
    string? UtmSource, string? UtmMedium, string? UtmCampaign, string? UtmTerm, string? UtmContent);

/// <summary>
/// Lead qualification: ICP fit plus intent signals give a score; at the threshold a lead becomes an MQL; handing an
/// MQL to Sales writes a stored briefing, assigns an owner and sets a next action (the lead is then an SQL). Leads
/// keep a history of touches (landing page and UTM tags, for attribution), signals, merges and handovers.
/// </summary>
public static partial class MarketingEndpoints
{
    internal static void MapQualificationEndpoints(RouteGroupBuilder view)
    {
        view.MapPost("/leads/capture", CaptureLead);
        view.MapGet("/leads/{id:guid}/qualification", Qualification);
        view.MapPost("/leads/{id:guid}/touches", AddTouch);
        view.MapPost("/leads/{id:guid}/signals", AddSignal);
        view.MapPost("/leads/{id:guid}/handover", Handover);
        view.MapPost("/leads/{id:guid}/next-action", SetNextAction);
    }

    // ---------- Shared: save or merge ----------

    /// <summary>
    /// Adds the lead, or, when a lead with the same email (any case or spacing) or normalised phone number already
    /// exists, merges it into that lead (keeping the richer data, recorded in its history). Saves and audits.
    /// </summary>
    internal static async Task<(Lead Lead, bool Merged)> SaveOrMergeLeadAsync(BackOfficeDbContext db, Lead incoming,
        ClaimsPrincipal user, string from, AuditLog audit, DateTime now, CancellationToken ct)
    {
        var existing = await LeadQualification.FindDuplicateAsync(db, incoming.ContactEmail, incoming.ContactPhone,
            incoming.PlaceId, ct);
        if (existing is not null)
        {
            var filled = LeadQualification.Merge(db, existing, incoming, StaffName(user), from, now);
            await RescoreAsync(db, existing, ct);
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, ProspectAuditActions.LeadMerge, $"lead {existing.Id}", AuditStatus.Success,
                Clean($"from {from}; added {(filled.Count == 0 ? "nothing" : string.Join(", ", filled))}", 500));
            return (existing, true);
        }
        db.Set<Lead>().Add(incoming);
        await RescoreAsync(db, incoming, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadCreate, $"lead {incoming.Id}", AuditStatus.Success, incoming.Source);
        return (incoming, false);
    }

    // ---------- Qualification view ----------

    private static async Task<LeadQualificationDto> QualificationAsync(BackOfficeDbContext db, Lead lead, int threshold,
        CancellationToken ct)
    {
        var events = await db.Set<LeadEvent>().AsNoTracking().Where(e => e.LeadId == lead.Id)
            .OrderByDescending(e => e.OccurredUtc).Take(100).ToListAsync(ct);
        var briefings = await db.Set<LeadBriefing>().AsNoTracking().Where(b => b.LeadId == lead.Id)
            .OrderByDescending(b => b.CreatedUtc).Take(10).ToListAsync(ct);
        var names = await NamesAsync(db, briefings.Select(b => (Guid?)b.OwnerId).Append(lead.OwnerId), ct);
        var intent = LeadQualification.IntentReasons(lead).ToList();
        var all = Reasons(lead);
        var fit = all.Where(r => intent.All(i => i.Label != r.Label)).ToList();
        var intentShown = all.Where(r => intent.Any(i => i.Label == r.Label)).ToList();
        var blocked = CannotHandover(lead);
        return new LeadQualificationDto(lead.Id, lead.Stage, lead.MqlUtc, lead.SqlUtc, lead.HandedOverUtc, threshold,
            lead.Score, fit, intentShown,
            new IntentCountsDto(lead.IntentWebsiteForms, lead.IntentDemoRequests, lead.IntentEmailClicks, lead.IntentReplies, lead.LastIntentUtc),
            lead.CurrentSoftware,
            new AttributionDto(lead.Channel, lead.LandingPage, lead.Referrer, lead.UtmSource, lead.UtmMedium,
                lead.UtmCampaign, lead.UtmTerm, lead.UtmContent, lead.FirstTouchUtc, lead.CampaignId),
            lead.OwnerId, lead.OwnerId is { } o ? names.GetValueOrDefault(o) : null, lead.NextAction, lead.NextActionDueUtc,
            events.Select(e => new LeadEventDto(e.Id, e.Kind, e.Code, e.Detail, e.LandingPage, e.Referrer, e.UtmSource,
                e.UtmMedium, e.UtmCampaign, e.UtmTerm, e.UtmContent, e.CreatedBy, e.OccurredUtc)).ToList(),
            briefings.Select(b => new LeadBriefingDto(b.Id, b.Body, b.AiDrafted, b.OwnerId, names.GetValueOrDefault(b.OwnerId),
                b.NextAction, b.NextActionDueUtc, b.ScoreAtHandover, b.CreatedBy, b.CreatedUtc)).ToList(),
            blocked is null, blocked);
    }

    /// <summary>Why this lead can't be handed to Sales, or null when it can.</summary>
    public static string? CannotHandover(Lead lead)
    {
        if (lead.Status == LeadStatuses.DoNotContact) return "This lead is marked do not contact.";
        if (lead.Status is LeadStatuses.Won or LeadStatuses.Lost or LeadStatuses.NotInterested) return $"This lead is already {lead.Status}.";
        if (lead.Stage == LeadStages.Sql) return "This lead has already been handed to Sales.";
        if (lead.Stage != LeadStages.Mql)
            return "Only marketing-qualified leads (MQL) can be handed to Sales. This lead hasn't reached the score threshold yet.";
        return null;
    }

    private static async Task<IResult> Qualification(Guid id, BackOfficeDbContext db, LeadQualificationSettings settings,
        CancellationToken ct)
    {
        var lead = await db.Set<Lead>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct);
        return lead is null ? NotFound("lead") : Results.Ok(await QualificationAsync(db, lead, settings.MqlThreshold, ct));
    }

    // ---------- Capture (create or merge, with attribution) ----------

    private static async Task<IResult> CaptureLead(LeadCaptureRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        LeadQualificationSettings settings, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Enter the lead's details.");
        var signal = Clean(r.Signal, 40);
        if (signal is not null && !IntentSignals.All.Contains(signal))
            return Bad("The signal is website-form, demo-request, email-click or reply.");
        var now = Now(clock);
        var lead = new Lead { CreatedUtc = now, UpdatedUtc = now, Source = LeadSources.Website };
        var basics = new LeadRequest(r.Source ?? LeadSources.Website, r.PracticeName, r.ContactName, r.ContactEmail,
            r.ContactPhone, r.Website, r.Specialty, r.Suburb, r.State, r.Postcode, r.SizeEstimate, r.Notes);
        if (ApplyLead(lead, basics) is { } error) return Bad(error);
        lead.CurrentSoftware = Clean(r.CurrentSoftware, 100);
        var index = await MarketingRules.CustomerIndexAsync(db, ct);
        if (index.Match(lead.PracticeName, lead.ContactPhone, lead.Website, lead.ContactEmail) is { } m)
            return Results.Problem(title: "This practice is already a customer, so it can't be a lead.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["code"] = "already_customer", ["accountId"] = m.AccountId });
        if (user.IsInRole(nameof(StaffRole.Sales))) lead.OwnerId = StaffId(user);
        var touch = new LeadTouchRequest(r.LandingPage, r.Referrer, r.UtmSource, r.UtmMedium, r.UtmCampaign, r.UtmTerm,
            r.UtmContent, null);
        var (saved, merged) = await SaveOrMergeLeadAsync(db, lead, user, "a captured lead", audit, now, ct);
        if (HasTouch(touch)) RecordTouch(db, saved, touch, StaffName(user), now);
        if (signal is not null) RecordSignal(db, saved, signal, null, StaffName(user), now);
        saved.UpdatedUtc = now;
        await RescoreAsync(db, saved, ct);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new
        {
            result = merged ? "merged" : "created",
            lead = await LeadDetailAsync(db, saved, ct),
            qualification = await QualificationAsync(db, saved, settings.MqlThreshold, ct),
        });
    }

    // ---------- Touches (attribution) ----------

    private static bool HasTouch(LeadTouchRequest t) =>
        new[] { t.LandingPage, t.Referrer, t.UtmSource, t.UtmMedium, t.UtmCampaign, t.UtmTerm, t.UtmContent }
            .Any(v => !string.IsNullOrWhiteSpace(v));

    /// <summary>Adds a touch to the history; the first touch also sets the lead's attribution fields.</summary>
    internal static LeadEvent RecordTouch(BackOfficeDbContext db, Lead lead, LeadTouchRequest t, string by, DateTime now)
    {
        var channel = LeadQualification.ChannelFor(t.UtmSource, t.UtmMedium, t.Referrer);
        var e = new LeadEvent
        {
            LeadId = lead.Id, Kind = LeadEventKinds.Touch, Code = channel, LandingPage = Clean(t.LandingPage, 500),
            Referrer = Clean(t.Referrer, 500), UtmSource = Clean(t.UtmSource, 100)?.ToLowerInvariant(),
            UtmMedium = Clean(t.UtmMedium, 100)?.ToLowerInvariant(), UtmCampaign = Clean(t.UtmCampaign, 200),
            UtmTerm = Clean(t.UtmTerm, 200), UtmContent = Clean(t.UtmContent, 200), Detail = Clean(t.Note, 1000),
            CreatedBy = by, OccurredUtc = now,
        };
        db.Set<LeadEvent>().Add(e);
        if (lead.FirstTouchUtc is null || lead.Channel is null || lead.Channel == AttributionChannels.Research && lead.LandingPage is null)
        {
            lead.Channel = channel;
            lead.LandingPage = e.LandingPage;
            lead.Referrer = e.Referrer;
            lead.UtmSource = e.UtmSource;
            lead.UtmMedium = e.UtmMedium;
            lead.UtmCampaign = e.UtmCampaign;
            lead.UtmTerm = e.UtmTerm;
            lead.UtmContent = e.UtmContent;
            lead.FirstTouchUtc ??= now;
        }
        lead.UpdatedUtc = now;
        return e;
    }

    private static async Task<IResult> AddTouch(Guid id, LeadTouchRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, LeadQualificationSettings settings, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        if (request is null || !HasTouch(request)) return Bad("Enter the landing page, referrer or UTM tags.");
        var e = RecordTouch(db, lead, request, StaffName(user), Now(clock));
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ProspectAuditActions.LeadTouch, $"lead {lead.Id}", AuditStatus.Success, e.Code);
        return Results.Ok(await QualificationAsync(db, lead, settings.MqlThreshold, ct));
    }

    // ---------- Intent signals ----------

    private static readonly Dictionary<string, string> SignalLabels = new()
    {
        [IntentSignals.WebsiteForm] = "Filled in a website form",
        [IntentSignals.DemoRequest] = "Asked for a demo",
        [IntentSignals.EmailClick] = "Clicked a link in an email",
        [IntentSignals.Reply] = "Replied to us",
        [IntentSignals.Chat] = "Chatted on the website",
        [IntentSignals.Trial] = "Started a free trial",
    };

    internal static void RecordSignal(BackOfficeDbContext db, Lead lead, string kind, string? detail, string by, DateTime now)
    {
        switch (kind)
        {
            case IntentSignals.WebsiteForm: lead.IntentWebsiteForms++; break;
            case IntentSignals.DemoRequest: lead.IntentDemoRequests++; break;
            case IntentSignals.EmailClick: lead.IntentEmailClicks++; break;
            case IntentSignals.Chat: lead.IntentChats++; break;
            case IntentSignals.Trial: lead.IntentTrials++; break;
            default: lead.IntentReplies++; break;
        }
        lead.LastIntentUtc = now;
        lead.UpdatedUtc = now;
        db.Set<LeadEvent>().Add(new LeadEvent
        {
            LeadId = lead.Id, Kind = LeadEventKinds.Signal, Code = kind, CreatedBy = by, OccurredUtc = now,
            Detail = Clean(detail is null ? SignalLabels[kind] + "." : $"{SignalLabels[kind]}: {detail}", 1000),
        });
    }

    private static async Task<IResult> AddSignal(Guid id, LeadSignalRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, LeadQualificationSettings settings, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        var kind = Clean(request?.Kind, 40);
        if (kind is null || !IntentSignals.All.Contains(kind))
            return Bad("Choose a signal: website form, demo request, email click or reply.");
        var now = Now(clock);
        RecordSignal(db, lead, kind, Clean(request!.Detail, 300), StaffName(user), now);
        await RescoreAsync(db, lead, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ProspectAuditActions.LeadSignal, $"lead {lead.Id}", AuditStatus.Success,
            $"{kind}; score {lead.Score}; stage {lead.Stage}");
        return Results.Ok(await QualificationAsync(db, lead, settings.MqlThreshold, ct));
    }

    // ---------- Handover to Sales ----------

    /// <summary>Who can take a handed-over lead: staff who work trials (the Sales team by default).</summary>
    private const string HandoverPermission = Perms.TrialsEdit;

    private static async Task<IResult> Handover(Guid id, LeadHandoverRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IAiClient ai, LeadQualificationSettings settings, AuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        if (CannotHandover(lead) is { } why) return Problem(StatusCodes.Status409Conflict, why);
        if (request?.OwnerId is not { } ownerId) return Bad("Choose who in Sales will own this lead.");
        var owner = await db.StaffUsers.AsNoTracking().Where(Perms.Any(HandoverPermission))
            .FirstOrDefaultAsync(s => s.Id == ownerId && s.IsActive, ct);
        if (owner is null) return Bad("Choose an active member of the Sales team.");
        var now = Now(clock);
        var events = await db.Set<LeadEvent>().AsNoTracking().Where(e => e.LeadId == lead.Id)
            .OrderByDescending(e => e.OccurredUtc).Take(20).ToListAsync(ct);
        var suggested = SuggestedNextStep(lead);
        var nextAction = Clean(request.NextAction, 500) ?? suggested;
        var due = request.NextActionDueUtc is { } d ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : now.AddDays(2);
        if (due < now.AddMinutes(-5)) return Bad("The next action can't be due in the past.");

        var facts = BriefingFacts(lead, events, settings.MqlThreshold);
        string body;
        var aiDrafted = false;
        if (ai.IsConfigured)
        {
            var result = await ai.CompleteAsync(new AiRequest("lead-handover",
                "You write short handover briefings for an Australian sales team selling Kavanii, practice management " +
                "software for allied health and medical practices. From the facts given, write a Markdown briefing with " +
                "exactly these headings: \"Who they are\", \"Why they qualified\", \"What they've engaged with\" and " +
                "\"Suggested next step\". Plain Australian English, short bullet points. Use only the facts given; " +
                "don't invent anything. This briefing is for Kavanii staff only.",
                [new AiMessage("user", facts + $"\nSuggested next step (rule-based): {suggested}")], MaxTokens: 900), ct);
            if (result.Ok && !string.IsNullOrWhiteSpace(result.Text))
            {
                body = result.Text.Trim();
                aiDrafted = true;
            }
            else body = TemplateBriefing(lead, events, settings.MqlThreshold, suggested);
        }
        else body = TemplateBriefing(lead, events, settings.MqlThreshold, suggested);

        db.Set<LeadBriefing>().Add(new LeadBriefing
        {
            LeadId = lead.Id, Body = body.Length <= 20000 ? body : body[..20000], AiDrafted = aiDrafted, OwnerId = owner.Id,
            NextAction = nextAction, NextActionDueUtc = due, ScoreAtHandover = lead.Score, CreatedBy = StaffName(user),
            CreatedUtc = now,
        });
        lead.Stage = LeadStages.Sql;
        lead.SqlUtc = now;
        lead.HandedOverUtc = now;
        lead.OwnerId = owner.Id;
        lead.NextAction = nextAction;
        lead.NextActionDueUtc = due;
        lead.UpdatedUtc = now;
        db.Set<LeadEvent>().Add(new LeadEvent
        {
            LeadId = lead.Id, Kind = LeadEventKinds.Handover, Code = LeadStages.Sql, CreatedBy = StaffName(user),
            OccurredUtc = now, Detail = Clean($"Handed to {owner.Name} in Sales. Next: {nextAction}", 1000),
        });
        // SalesTask.AccountId is required; until the practice signs up, the task carries the lead's id there (as Convert does).
        db.Set<SalesTask>().Add(new SalesTask
        {
            AccountId = lead.Id, AssigneeId = owner.Id, Kind = "lead-handover",
            Title = Clean($"New qualified lead: {lead.PracticeName}. {nextAction}", 300)!, DueUtc = due,
            CreatedBy = StaffName(user), CreatedUtc = now,
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ProspectAuditActions.LeadHandover, $"lead {lead.Id}", AuditStatus.Success,
            $"to {owner.Id}; score {lead.Score}; {(aiDrafted ? "AI-drafted" : "template")} briefing");
        return Results.Ok(await QualificationAsync(db, lead, settings.MqlThreshold, ct));
    }

    private static async Task<IResult> SetNextAction(Guid id, LeadNextActionRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, LeadQualificationSettings settings, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        lead.NextAction = Clean(request?.NextAction, 500);
        lead.NextActionDueUtc = lead.NextAction is null ? null
            : request!.NextActionDueUtc is { } d ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : null;
        lead.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ProspectAuditActions.LeadNextAction, $"lead {lead.Id}", AuditStatus.Success);
        return Results.Ok(await QualificationAsync(db, lead, settings.MqlThreshold, ct));
    }

    /// <summary>A rule-based next step from what the lead has done and what we may do (calls, email consent).</summary>
    public static string SuggestedNextStep(Lead lead)
    {
        var canCall = !string.IsNullOrWhiteSpace(lead.ContactPhone) && !lead.DoNotCall;
        var how = canCall ? "Call" : "Email";
        if (lead.IntentDemoRequests > 0) return $"{how} within one business day to book the demo they asked for.";
        if (lead.IntentReplies > 0) return $"{how} to carry on the conversation from their reply.";
        if (lead.IntentWebsiteForms > 0) return $"{how} to follow up their website enquiry and offer a demo.";
        if (lead.IntentEmailClicks > 0)
            return lead.EmailConsent
                ? "Send a short personal email about what they clicked, and offer a demo."
                : $"{how} to introduce Kavanii and offer a demo (no email consent yet).";
        return canCall ? "Call to introduce Kavanii and offer a demo." : "Find a phone number, then call to introduce Kavanii.";
    }

    private static string Area(Lead l) => string.Join(' ', new[] { l.Suburb, l.State, l.Postcode }.Where(x => !string.IsNullOrWhiteSpace(x)));

    /// <summary>Business facts only, for the AI (no contact person's name, email or phone).</summary>
    private static string BriefingFacts(Lead lead, List<LeadEvent> events, int threshold)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Practice: {lead.PracticeName}");
        sb.AppendLine($"Specialty: {lead.Specialty ?? "unknown"}");
        sb.AppendLine($"Area: {(Area(lead) is { Length: > 0 } a ? a : "unknown")}");
        sb.AppendLine($"Size: {lead.SizeEstimate ?? "unknown"}");
        sb.AppendLine($"Software in use: {lead.CurrentSoftware ?? "unknown"}");
        sb.AppendLine($"Website: {(string.IsNullOrWhiteSpace(lead.Website) ? "none known" : "yes")}");
        sb.AppendLine($"Google rating: {lead.Rating?.ToString("0.0") ?? "none"} from {lead.ReviewCount ?? 0} reviews");
        sb.AppendLine($"Score: {lead.Score}/100 (MQL threshold {threshold})");
        sb.AppendLine("Score reasons:");
        foreach (var r in Reasons(lead)) sb.AppendLine($"- {r.Label}: {r.Points:+0;-0;0}");
        sb.AppendLine($"First touch: {lead.Channel ?? "unknown"}{(lead.LandingPage is null ? "" : $", landed on {lead.LandingPage}")}{(lead.UtmCampaign is null ? "" : $", campaign {lead.UtmCampaign}")}");
        sb.AppendLine("Recent engagement:");
        foreach (var e in events.Where(e => e.Kind is LeadEventKinds.Signal or LeadEventKinds.Touch).Take(8))
            sb.AppendLine($"- {e.OccurredUtc:d MMM yyyy}: {e.Detail ?? e.Code}");
        sb.AppendLine($"Consent: email {(lead.EmailConsent ? "yes" : "no")}, calls {(lead.DoNotCall ? "do not call" : "business calls allowed")}");
        return sb.ToString();
    }

    /// <summary>The deterministic briefing used when AI isn't connected (or doesn't answer).</summary>
    public static string TemplateBriefing(Lead lead, IReadOnlyList<LeadEvent> events, int threshold, string nextStep)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## Who they are");
        var what = string.Join(", ", new[]
        {
            lead.Specialty is null ? "Practice" : $"{char.ToUpperInvariant(lead.Specialty[0])}{lead.Specialty[1..]} practice",
            Area(lead) is { Length: > 0 } a ? $"in {a}" : null,
            lead.SizeEstimate is null ? null : $"{lead.SizeEstimate} size",
        }.Where(x => x is not null));
        sb.AppendLine($"- **{lead.PracticeName}**: {what}.");
        if (lead.ContactName is not null) sb.AppendLine($"- Business contact: {lead.ContactName}.");
        if (lead.CurrentSoftware is not null) sb.AppendLine($"- Software in use: {lead.CurrentSoftware}.");
        if (lead.Rating is { } rating) sb.AppendLine($"- Google: rated {rating:0.0} from {lead.ReviewCount ?? 0} reviews.");
        if (!string.IsNullOrWhiteSpace(lead.Website)) sb.AppendLine($"- Website: {lead.Website}");
        sb.AppendLine();
        sb.AppendLine("## Why they qualified");
        sb.AppendLine($"- Score {lead.Score} out of 100 (marketing-qualified at {threshold}).");
        foreach (var r in Reasons(lead).Where(r => r.Points != 0).OrderByDescending(r => r.Points))
            sb.AppendLine($"- {r.Label} (+{r.Points})");
        sb.AppendLine();
        sb.AppendLine("## What they've engaged with");
        var engaged = new List<string>();
        if (lead.IntentDemoRequests > 0) engaged.Add($"Asked for a demo ({lead.IntentDemoRequests}).");
        if (lead.IntentWebsiteForms > 0) engaged.Add($"Website forms: {lead.IntentWebsiteForms}.");
        if (lead.IntentReplies > 0) engaged.Add($"Replies: {lead.IntentReplies}.");
        if (lead.IntentEmailClicks > 0) engaged.Add($"Email clicks: {lead.IntentEmailClicks}.");
        if (lead.Channel is not null)
            engaged.Add($"First came in through {lead.Channel}" +
                        (lead.LandingPage is null ? "" : $", landing on {lead.LandingPage}") +
                        (lead.UtmCampaign is null ? "" : $" (campaign {lead.UtmCampaign})") + ".");
        foreach (var e in events.Where(e => e.Kind == LeadEventKinds.Touch && e.LandingPage is not null).Take(3))
            engaged.Add($"{e.OccurredUtc:d MMM yyyy}: visited {e.LandingPage}.");
        if (engaged.Count == 0) engaged.Add("No engagement recorded yet: they qualified on fit alone.");
        foreach (var line in engaged) sb.AppendLine($"- {line}");
        sb.AppendLine();
        sb.AppendLine("## Suggested next step");
        sb.AppendLine($"- {nextStep}");
        if (lead.DoNotCall) sb.AppendLine("- Don't call: this number is on the Do Not Call list.");
        if (!lead.EmailConsent) sb.AppendLine("- No email marketing consent yet: one-to-one business emails only.");
        return sb.ToString().TrimEnd();
    }
}
