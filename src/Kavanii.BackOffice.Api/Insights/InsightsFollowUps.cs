using System.Collections;
using System.Reflection;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Insights;

/// <param name="Key">Stable id for the screen: "trial:{accountId}", "at-risk:{accountId}" or "lead:{leadId}".</param>
public sealed record FollowUpSuggestionDto(string Key, string Kind, Guid? AccountId, Guid? LeadId, string OrgNumber,
    string PracticeName, string Reason, string Action, int Priority, Guid? DraftId);

public sealed record FollowUpDraftDto(Guid Id, string Kind, Guid? AccountId, Guid? LeadId, string PracticeName,
    string? ContactName, string Reason, string Subject, string Body, string Source, string Status, string CreatedByName,
    DateTime CreatedUtc, DateTime UpdatedUtc);

public sealed record FollowUpsDto(IReadOnlyList<FollowUpSuggestionDto> Suggestions, IReadOnlyList<FollowUpDraftDto> Drafts,
    bool AiAvailable, string Note);

public sealed record FollowUpDraftRequest(string? Kind, Guid? AccountId, Guid? LeadId);

public sealed record FollowUpDraftUpdate(string? Subject, string? Body, string? Status);

/// <summary>
/// Sales follow-ups: who to contact next (trials, at-risk customers and, when the Marketing module has them, open
/// leads), with a short email drafted for a person to edit and send from their own mailbox. Nothing is ever sent from
/// the Back Office: there's no send action, and drafts only change when a person edits them.
/// </summary>
public sealed class FollowUpService(BackOfficeDbContext db, IAiClient ai, IAiFeatures features)
{
    public const string NeverSent =
        "Drafts are never sent from the Back Office. Edit it, copy it into your own email and send it yourself, then mark it done.";

    public async Task<FollowUpsDto> ListAsync(DateTime now, CancellationToken ct)
    {
        var suggestions = new List<FollowUpSuggestionDto>();
        var trialDays = await TrialRules.TrialDaysAsync(db, ct);
        var drafts = await db.Set<SalesFollowUpDraft>().AsNoTracking()
            .Where(d => d.Status == FollowUpStatuses.Draft).OrderByDescending(d => d.CreatedUtc).Take(100).ToListAsync(ct);

        Guid? DraftFor(string kind, Guid? account, Guid? lead) =>
            drafts.FirstOrDefault(d => d.Kind == kind && d.AccountId == account && d.LeadId == lead)?.Id;

        foreach (var a in await db.BillingAccounts.AsNoTracking().Where(a => BillingStatuses.TrialStatuses.Contains(a.Status)).ToListAsync(ct))
        {
            if (TrialSuggestion(a, now, trialDays) is not { } s) continue;
            suggestions.Add(new FollowUpSuggestionDto($"trial:{a.Id}", FollowUpKinds.Trial, a.Id, null,
                OrgNumbers.Format(a.OrgNumber), a.PracticeName, s.Reason, s.Action, s.Priority,
                DraftFor(FollowUpKinds.Trial, a.Id, null)));
        }

        foreach (var h in (await new CustomerHealthService(db).ScoreAllAsync(now, ct))
                 .Where(h => h.Band == HealthBands.AtRisk && !BillingStatuses.TrialStatuses.Contains(h.Status)))
        {
            suggestions.Add(new FollowUpSuggestionDto($"at-risk:{h.AccountId}", FollowUpKinds.AtRisk, h.AccountId, null,
                h.OrgNumber, h.PracticeName, $"Health {h.Score}/100: {string.Join("; ", h.Reasons.Take(2).Select(r => r.Label))}",
                h.Actions.FirstOrDefault() ?? "Check in with them.", 1, DraftFor(FollowUpKinds.AtRisk, h.AccountId, null)));
        }

        foreach (var lead in await OpenLeadsAsync(ct))
        {
            suggestions.Add(new FollowUpSuggestionDto($"lead:{lead.Id}", FollowUpKinds.Lead, null, lead.Id, "",
                lead.PracticeName, $"Open lead ({lead.Status}), score {lead.Score}",
                lead.Status == "new" ? "Make first contact: introduce Kavanii and offer a demo." : "Follow up and offer a trial or demo.",
                3, DraftFor(FollowUpKinds.Lead, null, lead.Id)));
        }

        return new FollowUpsDto(suggestions.OrderBy(s => s.Priority).ThenBy(s => s.PracticeName).Take(100).ToList(),
            drafts.Select(Dto).ToList(), features.IsAvailable(AiPurposes.SalesFollowUp, customerSensitive: true), NeverSent);
    }

    public static (string Reason, string Action, int Priority)? TrialSuggestion(BillingAccount a, DateTime now, int trialDays)
    {
        var lane = TrialRules.LaneFor(a, now, trialDays);
        var likely = TrialRules.Score(a, now, trialDays).Score;
        var left = TrialRules.DaysLeft(TrialRules.EndsUtc(a, trialDays), now);
        return lane switch
        {
            TrialLanes.Ending when likely >= TrialRules.LikelyThreshold =>
                ($"Trial ends in {left} days; likely to convert ({likely}/100)", "Send the subscribe link and offer help choosing a plan.", 1),
            TrialLanes.Ending =>
                ($"Trial ends in {left} days; likelihood {likely}/100", "Call before the trial ends; offer an extension if they need more time.", 1),
            TrialLanes.AtRisk =>
                ($"Trial at risk (onboarding {a.OnboardingPercent ?? 0}%)", "Offer a short onboarding session; they've stalled.", 2),
            _ when likely >= TrialRules.LikelyThreshold =>
                ($"Likely to convert ({likely}/100)", "Check in and answer any questions about plans.", 2),
            _ => null,
        };
    }

    /// <summary>Makes and saves a draft. AI writes it when available; otherwise a plain template. Never sent.</summary>
    public async Task<(SalesFollowUpDraft? Draft, string? Problem)> DraftAsync(FollowUpDraftRequest request, Guid staffId,
        string staffName, DateTime now, CancellationToken ct)
    {
        if (!FollowUpKinds.IsValid(request.Kind)) return (null, "kind must be trial, at-risk or lead.");
        string practice, reason, action;
        string? contact = null;
        if (request.Kind == FollowUpKinds.Lead)
        {
            var lead = (await OpenLeadsAsync(ct, request.LeadId)).FirstOrDefault();
            if (lead is null) return (null, "That lead wasn't found (or the Marketing module isn't installed).");
            practice = lead.PracticeName;
            contact = lead.ContactName;
            reason = $"Open lead ({lead.Status})";
            action = "Introduce Kavanii and offer a demo or a free trial.";
        }
        else
        {
            var a = request.AccountId is { } id ? await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) : null;
            if (a is null) return (null, "That customer wasn't found.");
            practice = a.PracticeName;
            contact = await db.Set<CustomerContact>().AsNoTracking()
                .Where(c => c.AccountId == a.Id && !c.IsArchived)
                .OrderByDescending(c => c.IsPrimary).ThenBy(c => c.CreatedUtc).Select(c => c.Name).FirstOrDefaultAsync(ct);
            if (request.Kind == FollowUpKinds.Trial)
            {
                var trialDays = await TrialRules.TrialDaysAsync(db, ct);
                var s = TrialSuggestion(a, now, trialDays) ??
                        ($"Trial, {TrialRules.DaysLeft(TrialRules.EndsUtc(a, trialDays), now)} days left", "Check in on how the trial is going.", 2);
                (reason, action) = (s.Reason, s.Action);
            }
            else
            {
                var h = (await new CustomerHealthService(db).ScoreAllAsync(now, ct, a.Id)).FirstOrDefault();
                reason = h is null ? "Customer check-in" : $"Health {h.Score}/100: {string.Join("; ", h.Reasons.Take(3).Select(r => r.Label))}";
                action = h?.Actions.FirstOrDefault() ?? "Check in with them.";
            }
        }

        var firstName = contact?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var (subject, body, source) = await WriteAsync(request.Kind!, practice, firstName, reason, action, staffName, ct);
        var draft = new SalesFollowUpDraft
        {
            AccountId = request.Kind == FollowUpKinds.Lead ? null : request.AccountId,
            LeadId = request.Kind == FollowUpKinds.Lead ? request.LeadId : null,
            Kind = request.Kind!, PracticeName = Cut(practice, 300), ContactName = contact is null ? null : Cut(contact, 200),
            Reason = Cut($"{reason}. Next: {action}", 500), Subject = Cut(subject, 200), Body = Cut(body, 4000), Source = source,
            CreatedById = staffId, CreatedByName = Cut(staffName, 200), CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<SalesFollowUpDraft>().Add(draft);
        await db.SaveChangesAsync(ct);
        return (draft, null);
    }

    private async Task<(string Subject, string Body, string Source)> WriteAsync(string kind, string practice, string? firstName,
        string reason, string action, string staffName, CancellationToken ct)
    {
        var greeting = firstName is null ? "Hi there," : $"Hi {firstName},";
        var template = kind switch
        {
            FollowUpKinds.Lead => ($"Kavanii for {practice}",
                $"{greeting}\n\nI'm {staffName} from Kavanii, practice management software built for Australian allied health practices. " +
                "Would a 20-minute demo be useful, or would you like to try it free for 30 days?\n\nKind regards,\n" + staffName),
            FollowUpKinds.AtRisk => ($"Checking in from Kavanii",
                $"{greeting}\n\nI wanted to check how Kavanii is working for {practice}. If anything is getting in the way, I'd " +
                "like to help sort it out. Is there a good time for a quick call this week?\n\nKind regards,\n" + staffName),
            _ => ($"How's your Kavanii trial going?",
                $"{greeting}\n\nI'm checking in on {practice}'s Kavanii trial. Is there anything I can help with, such as setting " +
                "up your team or choosing a plan? Happy to jump on a quick call.\n\nKind regards,\n" + staffName),
        };
        if (!features.IsAvailable(AiPurposes.SalesFollowUp, customerSensitive: true))
            return (template.Item1, template.Item2, "template");

        var system =
            "You write short, friendly sales follow-up emails for Kavanii staff (practice management software for " +
            "Australian allied health practices). Plain Australian English, under 120 words, no hype, no discounts or " +
            "prices unless given, no promises about features. Never mention internal scores, health ratings or that a " +
            "system suggested the email. Sign off with the staff member's name. A person will edit and send it.";
        var user = $"Practice: {practice}\nContact first name: {firstName ?? "(unknown)"}\nSituation (internal, don't quote): {reason}\n" +
                   $"Goal: {action}\nStaff member: {staffName}\nKind: {kind}";
        var schema = JsonSerializer.Serialize(new
        {
            type = "object",
            properties = new { subject = new { type = "string" }, body = new { type = "string" } },
            required = new[] { "subject", "body" },
            additionalProperties = false,
        });
        var result = await ai.CompleteAsync(new AiRequest(AiPurposes.SalesFollowUp, system, [new AiMessage("user", user)],
            MaxTokens: 2000, CustomerSensitive: true, JsonSchema: schema), ct);
        if (result.Ok)
        {
            try
            {
                var answer = JsonSerializer.Deserialize<EmailAnswer>(result.Text, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                if (!string.IsNullOrWhiteSpace(answer?.Subject) && !string.IsNullOrWhiteSpace(answer.Body))
                    return (answer.Subject.Trim(), answer.Body.Trim(), "ai");
            }
            catch (JsonException) { }
        }
        return (template.Item1, template.Item2, "template");
    }

    private sealed record EmailAnswer(string? Subject, string? Body);

    public static FollowUpDraftDto Dto(SalesFollowUpDraft d) => new(d.Id, d.Kind, d.AccountId, d.LeadId, d.PracticeName,
        d.ContactName, d.Reason, d.Subject, d.Body, d.Source, d.Status, d.CreatedByName, d.CreatedUtc, d.UpdatedUtc);

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    // ---------- Leads (only when the Marketing module provides them) ----------

    public sealed record LeadInfo(Guid Id, string PracticeName, string? ContactName, string Status, int Score);

    private static readonly string[] OpenLeadStatuses = ["new", "researching", "contacted", "demo-booked"];

    /// <summary>
    /// Open leads, best first, read through the EF model so Insights doesn't depend on the Marketing module's code:
    /// with no entity called Lead in the Marketing namespace, there are simply no lead suggestions. Contact details other
    /// than the name are never read.
    /// </summary>
    private async Task<List<LeadInfo>> OpenLeadsAsync(CancellationToken ct, Guid? only = null)
    {
        var type = db.Model.GetEntityTypes().Select(t => t.ClrType)
            .FirstOrDefault(t => t.Name == "Lead" && t.Namespace == "Kavanii.BackOffice.Api.Marketing");
        PropertyInfo? Prop(string name) => type?.GetProperty(name);
        if (type is null || Prop("Id") is not { } id || Prop("PracticeName") is not { } name || Prop("Status") is not { } status)
            return [];
        var score = Prop("Score");
        var contact = Prop("ContactName");
        var set = typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!.MakeGenericMethod(type).Invoke(db, null)!;
        var take = typeof(Queryable).GetMethods().First(m => m.Name == nameof(Queryable.Take) &&
                                                             m.GetParameters()[1].ParameterType == typeof(int))
            .MakeGenericMethod(type);
        var rows = (IQueryable)take.Invoke(null, [set, 2000])!;
        var list = new List<LeadInfo>();
        foreach (var row in (IEnumerable)rows)
        {
            var s = status.GetValue(row) as string ?? "";
            var leadId = (Guid)id.GetValue(row)!;
            if (!OpenLeadStatuses.Contains(s) || (only is not null && leadId != only)) continue;
            list.Add(new LeadInfo(leadId, name.GetValue(row) as string ?? "", contact?.GetValue(row) as string, s,
                score?.GetValue(row) is int n ? n : 0));
        }
        return list.OrderByDescending(l => l.Score).Take(only is null ? 15 : 1).ToList();
    }
}
