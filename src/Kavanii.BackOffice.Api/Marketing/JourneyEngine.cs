using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record JourneyRunResult(int Enrolled, int Sent, int Tasks, int Exited, int Completed, int Waiting);

/// <summary>
/// Runs journeys inside the 15-minute Engage loop. Each person has one current step and a next run time; a run moves
/// them along until they have to wait. Emails and SMS go through <see cref="EngageSender"/> (consent, unsubscribe,
/// emergency stop, usage caps and the never-sent-twice key), so a repeat run can never send twice. Advisory mode for
/// email sequences means nothing runs.
/// </summary>
public static class JourneyEngine
{
    public const string MessageKind = "journey";
    public const string TaskKind = "journey";
    public const int MaxSendsPerRun = 500;
    public const int MaxStepsPerVisit = 25;

    public static async Task<JourneyRunResult> RunAsync(IServiceProvider sp, CancellationToken ct, DateTime? at = null)
    {
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var sender = sp.GetRequiredService<EngageSender>();
        var gate = sp.GetRequiredService<ICampaignGate>();
        var now = at ?? sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var tally = new Tally();

        if (await Automation.ModeAsync(db, AutomationActivities.EmailSequences, ct) == AutomationModes.Advisory)
            return new JourneyRunResult(0, 0, 0, 0, 0, await db.Set<JourneyEnrolment>().CountAsync(e => e.Status == EnrolmentStatuses.Active, ct));

        var journeys = await db.Set<Journey>().Where(j => j.Status == SequenceStatuses.Active).ToListAsync(ct);
        var suppressedEmail = await sender.SuppressedAsync("email", ct);
        var suppressedPhone = await sender.SuppressedAsync("sms", ct);
        foreach (var journey in journeys)
        {
            var steps = await db.Set<JourneyStep>().AsNoTracking().Where(s => s.JourneyId == journey.Id).ToListAsync(ct);
            if (JourneyRules.Validate(journey.StartKey, steps).Count > 0) continue;
            if (journey.CampaignId is { } cid)
            {
                var channels = steps.Any(s => s.Kind == JourneyStepKinds.Sms)
                    ? new[] { CampaignChannels.Email, CampaignChannels.Sms } : new[] { CampaignChannels.Email };
                var blocked = false;
                foreach (var channel in channels)
                {
                    var check = await gate.CheckAsync(cid, channel, ct);
                    if (!check.Allowed) { blocked = true; break; }
                    journey.CampaignName = check.CampaignName;
                }
                if (blocked)
                {
                    tally.Waiting += await db.Set<JourneyEnrolment>().CountAsync(e => e.JourneyId == journey.Id && e.Status == EnrolmentStatuses.Active, ct);
                    continue;
                }
            }
            tally.Enrolled += await EnrolAsync(db, journey, steps, suppressedEmail, now, ct);

            var due = await db.Set<JourneyEnrolment>()
                .Where(e => e.JourneyId == journey.Id && e.Status == EnrolmentStatuses.Active && e.NextRunUtc <= now)
                .OrderBy(e => e.NextRunUtc).Take(MaxSendsPerRun).ToListAsync(ct);
            if (due.Count > 0)
            {
                var ctx = await LoadAsync(db, journey, steps, due, sp.GetRequiredService<MarketingSettings>().SenderName, ct);
                foreach (var e in due)
                {
                    if (tally.Sent >= MaxSendsPerRun) break;
                    await AdvanceAsync(db, sender, ctx, e, suppressedEmail, suppressedPhone, now, tally, ct);
                    await db.SaveChangesAsync(ct);
                }
            }
            await db.SaveChangesAsync(ct);
        }
        await db.SaveChangesAsync(ct);
        return new JourneyRunResult(tally.Enrolled, tally.Sent, tally.Tasks, tally.Exited, tally.Completed, tally.Waiting);
    }

    private sealed class Tally
    {
        public int Enrolled, Sent, Tasks, Exited, Completed, Waiting;
    }

    private sealed class Context
    {
        public required Journey Journey { get; init; }
        public string? SenderName { get; init; }
        public required Dictionary<string, JourneyStep> Steps { get; init; }
        public required Dictionary<Guid, MarketingSubscriber> Subscribers { get; init; }
        public required Dictionary<Guid, Lead> Leads { get; init; }
        public required Dictionary<Guid, BillingAccount> Accounts { get; init; }
        public required Dictionary<Guid, ContentDraft> Content { get; init; }
        public required Dictionary<(Guid Subscriber, Guid Step), MarketingMessage> Messages { get; init; }
    }

    private static async Task<Context> LoadAsync(BackOfficeDbContext db, Journey journey, List<JourneyStep> steps,
        List<JourneyEnrolment> due, string? senderName, CancellationToken ct)
    {
        var subIds = due.Select(e => e.SubscriberId).ToList();
        var subs = await db.Set<MarketingSubscriber>().Where(s => subIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var leadIds = subs.Values.Select(s => s.LeadId).OfType<Guid>().ToList();
        var leads = await db.Set<Lead>().AsNoTracking().Where(l => leadIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var accountIds = leads.Values.Select(l => l.LinkedAccountId).OfType<Guid>().ToList();
        var accounts = await db.BillingAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var contentIds = steps.Select(s => s.ContentDraftId).OfType<Guid>().Distinct().ToList();
        var content = await db.Set<ContentDraft>().AsNoTracking().Where(d => contentIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        var emailStepIds = steps.Where(s => s.Kind == JourneyStepKinds.Email).Select(s => s.Id).ToList();
        var messages = (await db.Set<MarketingMessage>().AsNoTracking()
                .Where(m => m.StepId != null && emailStepIds.Contains(m.StepId.Value) && subIds.Contains(m.SubscriberId) &&
                            m.Kind == MessageKind).ToListAsync(ct))
            .ToDictionary(m => (m.SubscriberId, m.StepId!.Value));
        return new Context
        {
            Journey = journey, SenderName = senderName, Steps = steps.ToDictionary(s => s.Key), Subscribers = subs, Leads = leads, Accounts = accounts,
            Content = content, Messages = messages,
        };
    }

    public static string EmailKey(Guid journeyId, Guid stepId, Guid subscriberId) => $"journey:{journeyId:N}:{stepId:N}:{subscriberId:N}";

    private static void Log(BackOfficeDbContext db, JourneyEnrolment e, string stepKey, string outcome, DateTime now) =>
        db.Set<JourneyEvent>().Add(new JourneyEvent
        {
            EnrolmentId = e.Id, JourneyId = e.JourneyId, Seq = e.Logged++, StepKey = stepKey, Outcome = Cut(outcome, 200), AtUtc = now,
        });

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    private static async Task AdvanceAsync(BackOfficeDbContext db, EngageSender sender, Context c, JourneyEnrolment e,
        HashSet<string> suppressedEmail, HashSet<string> suppressedPhone, DateTime now, Tally tally, CancellationToken ct)
    {
        var sub = c.Subscribers.GetValueOrDefault(e.SubscriberId);
        var lead = sub?.LeadId is { } lid ? c.Leads.GetValueOrDefault(lid) : null;
        var account = lead?.LinkedAccountId is { } aid ? c.Accounts.GetValueOrDefault(aid) : null;
        if (JourneyRules.ExitReason(sub, lead, account, sub?.Email is not null && suppressedEmail.Contains(sub.Email),
                c.Journey.ExitOnCustomer) is { } exit)
        {
            Exit(db, e, c, exit, now);
            tally.Exited++;
            return;
        }
        var s = sub!;

        for (var visit = 0; visit < MaxStepsPerVisit; visit++)
        {
            if (!c.Steps.TryGetValue(e.CurrentKey, out var step))
            {
                Exit(db, e, c, "Step missing", now);
                tally.Exited++;
                return;
            }
            // Moves on to the next step (or finishes) and records what happened here.
            void Move(string? next, string outcome)
            {
                Log(db, e, step.Key, outcome, now);
                e.CurrentKey = next ?? step.Key;
                e.StepEnteredUtc = now;
                e.NextRunUtc = now;
                e.Note = null;
                e.UpdatedUtc = now;
            }
            void Hold(string note, DateTime? until = null)
            {
                e.Note = Cut(note, 300);
                if (until is { } u) e.NextRunUtc = u;
                e.UpdatedUtc = now;
                tally.Waiting++;
            }

            switch (step.Kind)
            {
                case JourneyStepKinds.End:
                    Log(db, e, step.Key, "Finished", now);
                    e.Status = EnrolmentStatuses.Completed;
                    e.Note = null;
                    e.UpdatedUtc = now;
                    tally.Completed++;
                    return;

                case JourneyStepKinds.Wait:
                    Move(step.NextKey, $"Waited {WaitText(step.WaitHours)}");
                    e.NextRunUtc = now.AddHours(step.WaitHours);
                    return;

                case JourneyStepKinds.WaitUntil:
                {
                    var facts = Facts(c, s, lead, account, now);
                    if (JourneyRules.Evaluate(step, facts)) { Move(step.YesKey, $"Met: {JourneyRules.Describe(step)}"); continue; }
                    var deadline = e.StepEnteredUtc.AddHours(step.TimeoutHours);
                    if (now >= deadline) { Move(step.NoKey, $"Timed out after {WaitText(step.TimeoutHours)}"); continue; }
                    e.Note = null;
                    e.NextRunUtc = deadline < now.AddHours(1) ? deadline : now.AddHours(1);
                    e.UpdatedUtc = now;
                    tally.Waiting++;
                    return;
                }

                case JourneyStepKinds.Branch:
                {
                    var yes = JourneyRules.Evaluate(step, Facts(c, s, lead, account, now));
                    Move(yes ? step.YesKey : step.NoKey, (yes ? "Yes: " : "No: ") + JourneyRules.Describe(step));
                    continue;
                }

                case JourneyStepKinds.Task:
                {
                    if (lead is null) { Move(step.NextKey, "Skipped: no lead to attach a task to"); continue; }
                    var title = (step.TaskTitle ?? "Follow up").Replace("{practice}", lead.PracticeName, StringComparison.OrdinalIgnoreCase);
                    db.Set<SalesTask>().Add(new SalesTask
                    {
                        AccountId = lead.LinkedAccountId ?? lead.Id, AssigneeId = lead.OwnerId, Kind = TaskKind,
                        Title = Cut(title, 300), DueUtc = now.AddDays(1), CreatedBy = Cut("Journey: " + c.Journey.Name, 200), CreatedUtc = now,
                    });
                    tally.Tasks++;
                    Move(step.NextKey, "Task created for the owner");
                    continue;
                }

                case JourneyStepKinds.Email:
                {
                    var draft = step.ContentDraftId is { } did ? c.Content.GetValueOrDefault(did) : null;
                    if (sender.EmailBlocked() is { } blocked) { Hold(blocked); return; }
                    if (EngageRules.CannotSendContent(draft, "email") is { } bad) { Hold(bad); return; }
                    var outcome = await sender.EmailAsync(s, draft!, new MessagePlan(MessageKind, EmailKey(c.Journey.Id, step.Id, s.Id),
                        c.Journey.CampaignId, StepId: step.Id), false, ct);
                    if (!outcome.Sent && outcome.Skipped != "Already sent") { Hold(outcome.Skipped ?? "Not sent"); return; }
                    if (outcome.Sent) tally.Sent++;
                    var message = await db.Set<MarketingMessage>().AsNoTracking()
                        .FirstOrDefaultAsync(m => m.DedupeKey == EmailKey(c.Journey.Id, step.Id, s.Id), ct);
                    if (message is not null) c.Messages[(s.Id, step.Id)] = message;
                    Move(step.NextKey, outcome.Sent ? "Email sent" : "Email already sent");
                    continue;
                }

                case JourneyStepKinds.Sms:
                {
                    var draft = step.ContentDraftId is { } did ? c.Content.GetValueOrDefault(did) : null;
                    var phoneOff = s.Mobile is not null && suppressedPhone.Contains(s.Mobile);
                    if (EngageRules.CannotMessage(s, "sms", phoneOff) is { } why)
                    {
                        Move(step.NextKey, $"Skipped SMS: {why.ToLowerInvariant()}");
                        continue;
                    }
                    if (!JourneyRules.SmsHoursOpen(now))
                    {
                        Hold("Waiting for SMS hours (8am to 8pm Sydney time)", JourneyRules.NextSmsWindow(now));
                        return;
                    }
                    if (EngageRules.CannotSendContent(draft, "sms") is { } bad) { Hold(bad); return; }
                    var composed = EngageRules.ComposeSms(c.SenderName, draft!.Body);
                    if (composed.Problem is { } tooLong) { Move(step.NextKey, "Skipped SMS: " + tooLong); continue; }
                    var outcome = await sender.SmsAsync(s, draft, new MessagePlan(MessageKind, EmailKey(c.Journey.Id, step.Id, s.Id),
                        c.Journey.CampaignId, StepId: step.Id), phoneOff, ct);
                    if (!outcome.Sent && outcome.Skipped != "Already sent") { Hold(outcome.Skipped ?? "Not sent"); return; }
                    if (outcome.Sent) tally.Sent++;
                    Move(step.NextKey, outcome.Sent ? "SMS sent" : "SMS already sent");
                    continue;
                }

                default:
                    Exit(db, e, c, "Unknown step", now);
                    tally.Exited++;
                    return;
            }
        }
        // Too many instant steps in one go (should not happen: loops need a wait). Carry on next run.
        e.NextRunUtc = now;
    }

    private static JourneyFacts Facts(Context c, MarketingSubscriber s, Lead? lead, BillingAccount? account, DateTime now) =>
        new(now, s, lead, account, key => c.Steps.TryGetValue(key, out var st) ? c.Messages.GetValueOrDefault((s.Id, st.Id)) : null);

    private static string WaitText(int hours) => hours % 24 == 0 ? $"{hours / 24} day{(hours / 24 == 1 ? "" : "s")}" : $"{hours} hour{(hours == 1 ? "" : "s")}";

    private static void Exit(BackOfficeDbContext db, JourneyEnrolment e, Context c, string reason, DateTime now)
    {
        Log(db, e, e.CurrentKey, "Left: " + reason, now);
        e.Status = EnrolmentStatuses.Stopped;
        e.ExitReason = Cut(reason, 200);
        e.Note = null;
        e.UpdatedUtc = now;
    }

    /// <summary>Takes a person out by hand (staff).</summary>
    public static void RemoveByStaff(BackOfficeDbContext db, JourneyEnrolment e, string who, DateTime now)
    {
        if (e.Status != EnrolmentStatuses.Active) return;
        Log(db, e, e.CurrentKey, "Left: removed by " + who, now);
        e.Status = EnrolmentStatuses.Stopped;
        e.ExitReason = Cut("Removed by " + who, 200);
        e.Note = null;
        e.UpdatedUtc = now;
    }

    /// <summary>
    /// Enrols everyone who matches the trigger and isn't in the journey yet. Lead and trial triggers make subscriber rows
    /// from leads with email consent (consent copied from the lead).
    /// </summary>
    public static async Task<int> EnrolAsync(BackOfficeDbContext db, Journey journey, IReadOnlyList<JourneyStep> steps,
        HashSet<string> suppressed, DateTime now, CancellationToken ct)
    {
        var already = (await db.Set<JourneyEnrolment>().Where(e => e.JourneyId == journey.Id).Select(e => e.SubscriberId).ToListAsync(ct)).ToHashSet();
        var candidates = new List<MarketingSubscriber>();
        switch (journey.TriggerKind)
        {
            case JourneyTriggers.Tag:
            {
                var key = "," + journey.TriggerValue + ",";
                candidates.AddRange(await db.Set<MarketingSubscriber>().Where(s => s.Tags.Contains(key) && s.EmailConsent).ToListAsync(ct));
                break;
            }
            case JourneyTriggers.LeadStatus:
            {
                var leads = await db.Set<Lead>().Where(l => l.Status == journey.TriggerValue && l.ContactEmail != null && l.EmailConsent &&
                                                           l.LinkedAccountId == null).ToListAsync(ct);
                foreach (var lead in leads)
                    if (await EngageAudience.EnsureFromLeadAsync(db, lead, "journey enrolment", now, ct) is { } s) candidates.Add(s);
                break;
            }
            case JourneyTriggers.TrialState:
            {
                var trials = (await db.BillingAccounts.AsNoTracking()
                        .Where(a => BillingStatuses.TrialStatuses.Contains(a.Status) || a.Status == BillingStatuses.TrialExpired)
                        .ToListAsync(ct))
                    .Where(a => TrialStates.InState(a, journey.TriggerValue, now)).Select(a => a.Id).ToList();
                var leads = await db.Set<Lead>().Where(l => l.LinkedAccountId != null && trials.Contains(l.LinkedAccountId.Value) &&
                                                           l.ContactEmail != null && l.EmailConsent &&
                                                           l.Status != LeadStatuses.DoNotContact).ToListAsync(ct);
                foreach (var lead in leads)
                    if (await EngageAudience.EnsureFromLeadAsync(db, lead, "journey enrolment", now, ct) is { } s) candidates.Add(s);
                break;
            }
        }
        var count = 0;
        foreach (var s in candidates.DistinctBy(s => s.Id))
        {
            if (already.Contains(s.Id)) continue;
            if (s.Email is null || suppressed.Contains(s.Email) || EngageRules.CannotMessage(s, "email", false) is not null) continue;
            db.Set<JourneyEnrolment>().Add(new JourneyEnrolment
            {
                JourneyId = journey.Id, SubscriberId = s.Id, CurrentKey = journey.StartKey, StepEnteredUtc = now, NextRunUtc = now,
                EnrolledUtc = now, UpdatedUtc = now,
            });
            already.Add(s.Id);
            count++;
        }
        if (count > 0 || db.ChangeTracker.HasChanges()) await db.SaveChangesAsync(ct);
        return count;
    }
}
