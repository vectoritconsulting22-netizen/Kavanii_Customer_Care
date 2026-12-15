using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record JourneyStepInput(string? Key, string? Kind, string? Label, Guid? ContentDraftId, int? WaitHours, int? TimeoutHours,
    string? ConditionKind, string? ConditionValue, string? RefKey, string? TaskTitle, string? NextKey, string? YesKey, string? NoKey);

public sealed record JourneyRequest(string? Name, string? TriggerKind, string? TriggerValue, Guid? CampaignId, bool? ExitOnCustomer,
    string? StartKey, IReadOnlyList<JourneyStepInput>? Steps);

/// <summary>Journeys: branching email, SMS and task flows, alongside the linear sequences. Same Engage permissions.</summary>
public static partial class MarketingEndpoints
{
    private static void MapJourneyEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/engage/journeys", Journeys);
        view.MapGet("/engage/journeys/templates", JourneyTemplateList);
        view.MapGet("/engage/journeys/{id:guid}", JourneyDetail);
        manage.MapPost("/engage/journeys", CreateJourney);
        manage.MapPost("/engage/journeys/templates/{key}", CreateJourneyFromTemplate);
        manage.MapPut("/engage/journeys/{id:guid}", UpdateJourney);
        manage.MapPost("/engage/journeys/{id:guid}/activate", ActivateJourney);
        manage.MapPost("/engage/journeys/{id:guid}/pause", PauseJourney);
        manage.MapPost("/engage/journeys/{id:guid}/copy", CopyJourney);
        manage.MapPost("/engage/journeys/{id:guid}/enrolments/{enrolmentId:guid}/remove", RemoveFromJourney);
    }

    private static string TriggerLabel(Journey j) => j.TriggerKind switch
    {
        JourneyTriggers.Tag => $"Has the tag \"{j.TriggerValue}\"",
        JourneyTriggers.LeadStatus => $"Lead reaches \"{j.TriggerValue}\"",
        _ => Trials.TrialStates.Label(j.TriggerValue),
    };

    private static async Task<object> JourneyDtoAsync(BackOfficeDbContext db, Journey j, CancellationToken ct)
    {
        var counts = await db.Set<JourneyEnrolment>().AsNoTracking().Where(e => e.JourneyId == j.Id)
            .GroupBy(e => e.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return new
        {
            j.Id, j.Name, j.Status, j.TriggerKind, j.TriggerValue, trigger = TriggerLabel(j), j.CampaignId, j.CampaignName,
            j.ExitOnCustomer, j.StartKey, j.Version, j.CopiedFromId, j.TemplateKey, j.CreatedBy, j.CreatedUtc, j.UpdatedUtc,
            stepCount = await db.Set<JourneyStep>().CountAsync(s => s.JourneyId == j.Id, ct),
            locked = counts.Values.Sum() > 0,
            enrolled = new
            {
                active = counts.GetValueOrDefault(EnrolmentStatuses.Active),
                completed = counts.GetValueOrDefault(EnrolmentStatuses.Completed),
                stopped = counts.GetValueOrDefault(EnrolmentStatuses.Stopped),
            },
        };
    }

    private static async Task<IResult> Journeys(BackOfficeDbContext db, CancellationToken ct)
    {
        var rows = await db.Set<Journey>().AsNoTracking().OrderByDescending(j => j.UpdatedUtc).Take(200).ToListAsync(ct);
        var list = new List<object>();
        foreach (var j in rows) list.Add(await JourneyDtoAsync(db, j, ct));
        return Results.Ok(new { items = list });
    }

    private static IResult JourneyTemplateList() => Results.Ok(new { items = JourneyTemplates.All });

    private static async Task<IResult> CreateJourneyFromTemplate(string key, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var journey = await JourneyTemplates.CreateAsync(db, key, StaffName(user), Now(clock), ct);
        if (journey is null) return NotFound("starter journey");
        await audit.WriteStaffAsync(user, EngageAuditActions.Sequence, $"journey {journey.Id}", AuditStatus.Success, "create from starter " + key);
        return await JourneyDetail(journey.Id, db, ct);
    }

    private static async Task<IResult> JourneyDetail(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        var j = await db.Set<Journey>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (j is null) return NotFound("journey");
        var steps = await db.Set<JourneyStep>().AsNoTracking().Where(s => s.JourneyId == id).ToListAsync(ct);
        var contentIds = steps.Select(s => s.ContentDraftId).OfType<Guid>().ToList();
        var content = await db.Set<ContentDraft>().AsNoTracking().Where(d => contentIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        var passed = await db.Set<JourneyEvent>().AsNoTracking().Where(e => e.JourneyId == id)
            .GroupBy(e => e.StepKey).Select(g => new { g.Key, Count = g.Select(x => x.EnrolmentId).Distinct().Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var waiting = await db.Set<JourneyEnrolment>().AsNoTracking().Where(e => e.JourneyId == id && e.Status == EnrolmentStatuses.Active)
            .GroupBy(e => e.CurrentKey).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var stepIds = steps.Select(s => s.Id).ToList();
        var sent = await db.Set<MarketingMessage>().AsNoTracking()
            .Where(m => m.Kind == JourneyEngine.MessageKind && m.StepId != null && stepIds.Contains(m.StepId.Value))
            .GroupBy(m => m.StepId!.Value).Select(g => new { g.Key, Count = g.Count(), Opens = g.Count(m => m.Opens > 0), Clicks = g.Count(m => m.Clicks > 0) })
            .ToDictionaryAsync(x => x.Key, ct);
        var recent = await db.Set<JourneyEnrolment>().AsNoTracking().Where(e => e.JourneyId == id)
            .OrderByDescending(e => e.UpdatedUtc).Take(100).ToListAsync(ct);
        var recentIds = recent.Select(e => e.Id).ToList();
        var subIds = recent.Select(e => e.SubscriberId).ToList();
        var names = await db.Set<MarketingSubscriber>().AsNoTracking().Where(x => subIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name ?? x.Email ?? x.Mobile ?? "", ct);
        var events = (await db.Set<JourneyEvent>().AsNoTracking().Where(e => recentIds.Contains(e.EnrolmentId)).OrderBy(e => e.Seq).ToListAsync(ct))
            .GroupBy(e => e.EnrolmentId).ToDictionary(g => g.Key, g => g.ToList());
        return Results.Ok(new
        {
            journey = await JourneyDtoAsync(db, j, ct),
            problems = JourneyRules.Validate(j.StartKey, steps),
            steps = steps.Select(s =>
            {
                var c = s.ContentDraftId is { } cid ? content.GetValueOrDefault(cid) : null;
                var m = sent.GetValueOrDefault(s.Id);
                return new
                {
                    s.Key, s.Kind, label = JourneyRules.Label(s), s.ContentDraftId, contentTitle = c?.Title, contentStatus = c?.Status,
                    ready = c is null ? (bool?)null : EngageRules.CannotSendContent(c, s.Kind == JourneyStepKinds.Sms ? "sms" : "email") is null,
                    s.WaitHours, s.TimeoutHours, s.ConditionKind, s.ConditionValue, s.RefKey, s.TaskTitle, s.NextKey, s.YesKey, s.NoKey,
                    condition = s.ConditionKind is null ? null : JourneyRules.Describe(s),
                    passed = passed.GetValueOrDefault(s.Key), waiting = waiting.GetValueOrDefault(s.Key),
                    sent = m?.Count ?? 0, opened = m?.Opens ?? 0, clicked = m?.Clicks ?? 0,
                };
            }),
            enrolments = recent.Select(e => new
            {
                e.Id, e.SubscriberId, name = names.GetValueOrDefault(e.SubscriberId), e.Status, e.ExitReason, e.Note, e.CurrentKey,
                e.NextRunUtc, e.EnrolledUtc,
                path = events.GetValueOrDefault(e.Id)?.Select(x => new { x.StepKey, x.Outcome, x.AtUtc }) ?? [],
            }),
        });
    }

    private static string? Same(string? v, int max) => string.IsNullOrWhiteSpace(v) ? null : Clean(v, max);

    private static async Task<string?> ApplyJourneyAsync(BackOfficeDbContext db, Journey j, JourneyRequest r, bool stepsLocked, CancellationToken ct)
    {
        var name = Clean(r.Name, 200);
        if (name is null) return "Name the journey.";
        var kind = r.TriggerKind?.Trim().ToLowerInvariant();
        if (kind is null || !JourneyTriggers.All.Contains(kind)) return "Choose what starts the journey.";
        string? value;
        switch (kind)
        {
            case JourneyTriggers.Tag:
                value = EngageRules.Tag(r.TriggerValue);
                if (value is null) return "Enter the tag that starts the journey.";
                break;
            case JourneyTriggers.LeadStatus:
                value = Clean(r.TriggerValue, 20);
                if (value is null || !LeadStatuses.All.Contains(value)) return "Choose a valid lead status.";
                if (value is LeadStatuses.DoNotContact or LeadStatuses.Won) return "Choose an open lead status.";
                break;
            default:
                value = Clean(r.TriggerValue, 30);
                if (value is null || !Trials.TrialStates.All.Contains(value)) return "Choose a valid trial state.";
                break;
        }
        var inputs = r.Steps ?? [];
        var steps = inputs.Select(i => new JourneyStep
        {
            JourneyId = j.Id, Key = (i.Key ?? "").Trim().ToLowerInvariant(), Kind = (i.Kind ?? "").Trim().ToLowerInvariant(),
            Label = Same(i.Label, 200), ContentDraftId = i.ContentDraftId, WaitHours = i.WaitHours ?? 0, TimeoutHours = i.TimeoutHours ?? 0,
            ConditionKind = Same(i.ConditionKind, 30), ConditionValue = Same(i.ConditionValue, 60), RefKey = Same(i.RefKey, 40),
            TaskTitle = Same(i.TaskTitle, 300), NextKey = Same(i.NextKey, 40), YesKey = Same(i.YesKey, 40), NoKey = Same(i.NoKey, 40),
        }).ToList();
        var startKey = r.StartKey?.Trim().ToLowerInvariant();
        if (!stepsLocked)
        {
            var problems = JourneyRules.Validate(startKey, steps);
            if (problems.Count > 0) return string.Join(" ", problems.Take(3));
            var ids = steps.Select(s => s.ContentDraftId).OfType<Guid>().Distinct().ToList();
            var content = await db.Set<ContentDraft>().AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
            foreach (var s in steps.Where(s => s.Kind is JourneyStepKinds.Email or JourneyStepKinds.Sms))
            {
                var want = s.Kind == JourneyStepKinds.Sms ? ContentTypes.Sms : ContentTypes.Email;
                if (!content.TryGetValue(s.ContentDraftId!.Value, out var d) || d.Type != want)
                    return $"Step \"{s.Key}\" needs {(s.Kind == JourneyStepKinds.Sms ? "SMS" : "email")} content.";
            }
        }
        j.Name = name;
        j.TriggerKind = kind;
        j.TriggerValue = value;
        j.CampaignId = r.CampaignId;
        j.ExitOnCustomer = r.ExitOnCustomer ?? true;
        if (stepsLocked) return null;
        j.StartKey = startKey!;
        db.Set<JourneyStep>().RemoveRange(await db.Set<JourneyStep>().Where(s => s.JourneyId == j.Id).ToListAsync(ct));
        db.Set<JourneyStep>().AddRange(steps);
        return null;
    }

    private static string StepSignature(JourneyStep s) =>
        string.Join('|', s.Key, s.Kind, s.ContentDraftId, s.WaitHours, s.TimeoutHours, s.ConditionKind, s.ConditionValue, s.RefKey,
            s.TaskTitle, s.NextKey, s.YesKey, s.NoKey);

    private static async Task<IResult> CreateJourney(JourneyRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Bad("Enter the journey's details.");
        var now = Now(clock);
        var j = new Journey { CreatedBy = StaffName(user), CreatedUtc = now, UpdatedUtc = now };
        if (await GateAsync(gate, request.CampaignId, CampaignChannels.Email, n => j.CampaignName = n, ct) is { } refused) return refused;
        if (await ApplyJourneyAsync(db, j, request, false, ct) is { } error) return Bad(error);
        db.Set<Journey>().Add(j);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Sequence, $"journey {j.Id}", AuditStatus.Success, "create");
        return Results.Ok(await JourneyDtoAsync(db, j, ct));
    }

    /// <summary>Steps can change only until someone has joined; after that, pause it or copy it to a new version.</summary>
    private static async Task<IResult> UpdateJourney(Guid id, JourneyRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var j = await db.Set<Journey>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (j is null) return NotFound("journey");
        if (request is null) return Bad("Enter the journey's details.");
        if (request.CampaignId != j.CampaignId &&
            await GateAsync(gate, request.CampaignId, CampaignChannels.Email, n => j.CampaignName = n, ct) is { } refused) return refused;
        if (request.CampaignId is null) j.CampaignName = null;
        var locked = await db.Set<JourneyEnrolment>().AnyAsync(e => e.JourneyId == id, ct);
        if (locked && request.Steps is not null)
        {
            var current = (await db.Set<JourneyStep>().AsNoTracking().Where(s => s.JourneyId == id).ToListAsync(ct))
                .Select(StepSignature).OrderBy(x => x).ToList();
            var asked = request.Steps.Select(i => StepSignature(new JourneyStep
            {
                Key = (i.Key ?? "").Trim().ToLowerInvariant(), Kind = (i.Kind ?? "").Trim().ToLowerInvariant(), ContentDraftId = i.ContentDraftId,
                WaitHours = i.WaitHours ?? 0, TimeoutHours = i.TimeoutHours ?? 0, ConditionKind = Same(i.ConditionKind, 30),
                ConditionValue = Same(i.ConditionValue, 60), RefKey = Same(i.RefKey, 40), TaskTitle = Same(i.TaskTitle, 300),
                NextKey = Same(i.NextKey, 40), YesKey = Same(i.YesKey, 40), NoKey = Same(i.NoKey, 40),
            })).OrderBy(x => x).ToList();
            if (!current.SequenceEqual(asked) || (request.StartKey?.Trim().ToLowerInvariant() ?? j.StartKey) != j.StartKey)
                return Problem(StatusCodes.Status409Conflict,
                    "People have already joined this journey, so its steps can't change. Pause it, or copy it to a new version.");
        }
        if (await ApplyJourneyAsync(db, j, request, locked, ct) is { } error) return Bad(error);
        j.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Sequence, $"journey {j.Id}", AuditStatus.Success, "update");
        return Results.Ok(await JourneyDtoAsync(db, j, ct));
    }

    private static async Task<IResult> ActivateJourney(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, ICampaignGate gate,
        EngageSender sender, MarketingSettings m, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var j = await db.Set<Journey>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (j is null) return NotFound("journey");
        var steps = await db.Set<JourneyStep>().AsNoTracking().Where(s => s.JourneyId == id).ToListAsync(ct);
        var problems = JourneyRules.Validate(j.StartKey, steps);
        if (problems.Count > 0) return Problem(StatusCodes.Status409Conflict, string.Join(" ", problems.Take(3)));
        if (steps.Any(s => s.Kind == JourneyStepKinds.Email) && sender.EmailBlocked() is { } blocked)
            return Problem(StatusCodes.Status409Conflict, blocked);
        var ids = steps.Select(s => s.ContentDraftId).OfType<Guid>().ToList();
        var content = await db.Set<ContentDraft>().AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        foreach (var step in steps.Where(s => s.Kind is JourneyStepKinds.Email or JourneyStepKinds.Sms))
        {
            var channel = step.Kind == JourneyStepKinds.Sms ? "sms" : "email";
            var draft = content.GetValueOrDefault(step.ContentDraftId!.Value);
            if (EngageRules.CannotSendContent(draft, channel) is { } why) return Problem(StatusCodes.Status409Conflict, $"Step \"{step.Key}\": {why}");
            if (channel == "sms" && EngageRules.ComposeSms(m.SenderName, draft!.Body).Problem is { } tooLong)
                return Problem(StatusCodes.Status409Conflict, $"Step \"{step.Key}\": {tooLong}");
        }
        if (j.CampaignId is not null)
        {
            if (await GateAsync(gate, j.CampaignId, CampaignChannels.Email, n => j.CampaignName = n, ct) is { } refused) return refused;
            if (steps.Any(s => s.Kind == JourneyStepKinds.Sms) &&
                await GateAsync(gate, j.CampaignId, CampaignChannels.Sms, _ => { }, ct) is { } refusedSms) return refusedSms;
        }
        j.Status = SequenceStatuses.Active;
        j.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Sequence, $"journey {j.Id}", AuditStatus.Success, "activate");
        return Results.Ok(await JourneyDtoAsync(db, j, ct));
    }

    private static async Task<IResult> PauseJourney(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var j = await db.Set<Journey>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (j is null) return NotFound("journey");
        j.Status = SequenceStatuses.Paused;
        j.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Sequence, $"journey {j.Id}", AuditStatus.Success, "pause");
        return Results.Ok(await JourneyDtoAsync(db, j, ct));
    }

    /// <summary>A new draft with the same steps and settings, so a locked journey can be changed without touching the people in it.</summary>
    private static async Task<IResult> CopyJourney(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var j = await db.Set<Journey>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (j is null) return NotFound("journey");
        var now = Now(clock);
        var baseName = System.Text.RegularExpressions.Regex.Replace(j.Name, @" \(version \d+\)$", "");
        var copy = new Journey
        {
            Name = $"{baseName} (version {j.Version + 1})", Status = SequenceStatuses.Draft, TriggerKind = j.TriggerKind,
            TriggerValue = j.TriggerValue, CampaignId = j.CampaignId, CampaignName = j.CampaignName, ExitOnCustomer = j.ExitOnCustomer,
            StartKey = j.StartKey, Version = j.Version + 1, CopiedFromId = j.Id, TemplateKey = j.TemplateKey,
            CreatedBy = StaffName(user), CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<Journey>().Add(copy);
        foreach (var s in await db.Set<JourneyStep>().AsNoTracking().Where(s => s.JourneyId == id).ToListAsync(ct))
            db.Set<JourneyStep>().Add(new JourneyStep
            {
                JourneyId = copy.Id, Key = s.Key, Kind = s.Kind, Label = s.Label, ContentDraftId = s.ContentDraftId, WaitHours = s.WaitHours,
                TimeoutHours = s.TimeoutHours, ConditionKind = s.ConditionKind, ConditionValue = s.ConditionValue, RefKey = s.RefKey,
                TaskTitle = s.TaskTitle, NextKey = s.NextKey, YesKey = s.YesKey, NoKey = s.NoKey,
            });
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Sequence, $"journey {copy.Id}", AuditStatus.Success, $"copy of {id}");
        return Results.Ok(await JourneyDtoAsync(db, copy, ct));
    }

    private static async Task<IResult> RemoveFromJourney(Guid id, Guid enrolmentId, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var e = await db.Set<JourneyEnrolment>().FirstOrDefaultAsync(x => x.Id == enrolmentId && x.JourneyId == id, ct);
        if (e is null) return NotFound("person in this journey");
        JourneyEngine.RemoveByStaff(db, e, StaffName(user), Now(clock));
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, EngageAuditActions.Sequence, $"journey {id}", AuditStatus.Success, "remove person");
        return Results.Ok(new { e.Id, e.Status, e.ExitReason });
    }
}
