using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record EngageRunResult(int Enrolled, int Sent, int Stopped, int Completed, int Waiting, bool ReviewsChecked);

/// <summary>
/// The nurture loop (every 15 minutes, or "Run now"): enrols people into active sequences by tag or lead stage, sends
/// each enrolment's due step, and stops enrolments of people who unsubscribed, lost consent or converted. Also checks
/// Google reviews once a day. Safe to run at the same time as itself: the never-twice key stops double sends.
/// </summary>
public static class EngageJobs
{
    /// <summary>Most messages sent per run, so one run can't hold the loop for long.</summary>
    public const int MaxPerRun = 500;

    public static async Task<EngageRunResult> RunAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var result = await RunSequencesAsync(sp, ct);
        await JourneyEngine.RunAsync(sp, ct); // journeys: branching email, SMS and task flows
        var reviews = await ReviewsJobs.RefreshIfDueAsync(sp, ct);
        await BlogRunner.RunAsync(sp, ct); // the blog schedule: drafts, reminders, missed slots, posts due
        await WebsitePublishing.PublishDueAsync(sp, ct); // scheduled blog posts and landing pages
        await BacklinkOutreachJobs.RunAsync(sp, ct); // due outreach follow-ups (drafted, or sent in autopilot)
        await MailchimpJobs.PullReportsIfDueAsync(sp, ct); // Mailchimp campaign reports
        await SocialPublishing.PublishDueAsync(sp, ct); // scheduled LinkedIn, Facebook and Instagram posts
        return result with { ReviewsChecked = reviews };
    }

    public static async Task<EngageRunResult> RunSequencesAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var sender = sp.GetRequiredService<EngageSender>();
        var gate = sp.GetRequiredService<ICampaignGate>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        int enrolled = 0, sent = 0, stopped = 0, completed = 0, waiting = 0;

        // Advisory mode: sequences don't send on their own (the emergency stop is checked per message by the sender).
        if (await Automation.ModeAsync(db, AutomationActivities.EmailSequences, ct) == AutomationModes.Advisory)
            return new EngageRunResult(0, 0, 0, 0, await db.Set<NurtureSequence>().CountAsync(s => s.Status == SequenceStatuses.Active, ct), false);
        var sequences = await db.Set<NurtureSequence>().Where(s => s.Status == SequenceStatuses.Active).ToListAsync(ct);
        var suppressed = await sender.SuppressedAsync("email", ct);
        foreach (var seq in sequences)
        {
            // A sequence tied to a campaign runs only while that campaign is approved and not paused.
            if (seq.CampaignId is { } cid)
            {
                var check = await gate.CheckAsync(cid, CampaignChannels.Email, ct);
                if (!check.Allowed) { waiting++; continue; }
                seq.CampaignName = check.CampaignName;
            }
            var steps = await db.Set<NurtureStep>().AsNoTracking().Where(s => s.SequenceId == seq.Id)
                .OrderBy(s => s.Position).ToListAsync(ct);
            if (steps.Count == 0) continue;
            enrolled += await EnrolAsync(db, seq, steps[0], suppressed, now, ct);

            var due = await db.Set<NurtureEnrolment>()
                .Where(e => e.SequenceId == seq.Id && e.Status == EnrolmentStatuses.Active && e.NextDueUtc <= now)
                .OrderBy(e => e.NextDueUtc).Take(MaxPerRun).ToListAsync(ct);
            if (due.Count == 0) continue;
            var subscriberIds = due.Select(e => e.SubscriberId).ToList();
            var subscribers = await db.Set<MarketingSubscriber>().Where(s => subscriberIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
            var leadIds = subscribers.Values.Select(s => s.LeadId).OfType<Guid>().ToList();
            var leads = await db.Set<Lead>().AsNoTracking().Where(l => leadIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
            var accountIds = leads.Values.Select(l => l.LinkedAccountId).OfType<Guid>().ToList();
            var accounts = seq.EnrolTrialState is null ? []
                : await db.BillingAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
            var contentIds = steps.Select(s => s.ContentDraftId).Distinct().ToList();
            var content = await db.Set<ContentDraft>().AsNoTracking().Where(d => contentIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);

            foreach (var e in due)
            {
                if (sent >= MaxPerRun) break;
                var s = subscribers.GetValueOrDefault(e.SubscriberId);
                var lead = s?.LeadId is { } lid ? leads.GetValueOrDefault(lid) : null;
                var stop = s is null ? "Removed from the list"
                    : seq.EnrolTrialState is { } trialState
                        ? LifecycleStopReason(s, lead, lead?.LinkedAccountId is { } aid ? accounts.GetValueOrDefault(aid) : null,
                            trialState, s.Email is not null && suppressed.Contains(s.Email), now)
                        : StopReason(s, lead, s.Email is not null && suppressed.Contains(s.Email));
                if (stop is not null)
                {
                    Stop(e, stop, now);
                    stopped++;
                    continue;
                }
                var step = steps.FirstOrDefault(x => x.Position == e.NextPosition);
                if (step is null)
                {
                    e.Status = EnrolmentStatuses.Completed;
                    e.UpdatedUtc = now;
                    completed++;
                    continue;
                }
                var draft = content.GetValueOrDefault(step.ContentDraftId);
                if (EngageRules.CannotSendContent(draft, "email") is not null || sender.EmailBlocked() is not null)
                {
                    // Content sent back for changes, or email not set up: wait, and try again next run.
                    waiting++;
                    continue;
                }
                var outcome = await sender.EmailAsync(s!, draft!, new MessagePlan(MessageKinds.Sequence,
                    $"seq:{step.Id:N}:{s!.Id:N}", seq.CampaignId, SequenceId: seq.Id, StepId: step.Id), false, ct);
                if (!outcome.Sent && outcome.Skipped != "Already sent")
                {
                    if (outcome.Skipped == "Sending failed") { waiting++; continue; }
                    Stop(e, outcome.Skipped!, now);
                    stopped++;
                    continue;
                }
                if (outcome.Sent) sent++;
                // Move on to the next step (an already-sent step is never sent again).
                var next = steps.FirstOrDefault(x => x.Position > step.Position);
                if (next is null) e.Status = EnrolmentStatuses.Completed;
                else
                {
                    e.NextPosition = next.Position;
                    e.NextDueUtc = now.AddDays(next.DelayDays);
                }
                if (next is null) completed++;
                e.UpdatedUtc = now;
            }
            await db.SaveChangesAsync(ct);
        }
        await db.SaveChangesAsync(ct);
        return new EngageRunResult(enrolled, sent, stopped, completed, waiting, false);
    }

    private static void Stop(NurtureEnrolment e, string reason, DateTime now)
    {
        e.Status = EnrolmentStatuses.Stopped;
        e.StopReason = reason.Length > 200 ? reason[..200] : reason;
        e.UpdatedUtc = now;
    }

    /// <summary>Why someone leaves a sequence: unsubscribed, no consent, or their practice converted or asked not to be contacted.</summary>
    public static string? StopReason(MarketingSubscriber s, Lead? lead, bool suppressed)
    {
        if (suppressed) return "Unsubscribed";
        if (EngageRules.CannotMessage(s, "email", false) is { } reason) return reason;
        if (lead is not null)
        {
            if (lead.Status == LeadStatuses.DoNotContact) return "Lead marked do not contact";
            if (lead.Status is LeadStatuses.Won or LeadStatuses.Trial || lead.LinkedAccountId is not null) return "Converted";
        }
        return null;
    }

    /// <summary>
    /// Trial lifecycle sequences are for practices in a trial, so being linked to an account isn't "converted": they stop
    /// when the practice pays, the trial state no longer fits, or the usual consent and do-not-contact rules say so.
    /// </summary>
    public static string? LifecycleStopReason(MarketingSubscriber s, Lead? lead, Billing.BillingAccount? account, string state,
        bool suppressed, DateTime now)
    {
        if (suppressed) return "Unsubscribed";
        if (EngageRules.CannotMessage(s, "email", false) is { } reason) return reason;
        if (lead?.Status == LeadStatuses.DoNotContact) return "Lead marked do not contact";
        return Trials.TrialStates.StopReason(account, state, now);
    }

    /// <summary>
    /// Enrols everyone who matches the sequence and isn't in it yet (nobody joins the same sequence twice). By lead
    /// stage, leads with email consent but no subscriber row get one, with their consent copied from the lead.
    /// </summary>
    private static async Task<int> EnrolAsync(BackOfficeDbContext db, NurtureSequence seq, NurtureStep first,
        HashSet<string> suppressed, DateTime now, CancellationToken ct)
    {
        var already = (await db.Set<NurtureEnrolment>().Where(e => e.SequenceId == seq.Id).Select(e => e.SubscriberId)
            .ToListAsync(ct)).ToHashSet();
        var candidates = new List<MarketingSubscriber>();
        if (seq.EnrolTag is { } tag)
        {
            var key = "," + tag + ",";
            candidates.AddRange(await db.Set<MarketingSubscriber>().Where(s => s.Tags.Contains(key) && s.EmailConsent).ToListAsync(ct));
        }
        if (seq.EnrolLeadStatus is { } status)
        {
            var leads = await db.Set<Lead>().Where(l => l.Status == status && l.ContactEmail != null && l.EmailConsent &&
                                                       l.LinkedAccountId == null).ToListAsync(ct);
            foreach (var lead in leads)
            {
                var s = await EngageAudience.EnsureFromLeadAsync(db, lead, "nurture enrolment", now, ct);
                if (s is not null) candidates.Add(s);
            }
        }
        if (seq.EnrolTrialState is { } trialState)
        {
            // Practices in the trial state; their contacts are the leads linked to the account, with email consent.
            var trials = (await db.BillingAccounts.AsNoTracking()
                    .Where(a => Billing.BillingStatuses.TrialStatuses.Contains(a.Status) || a.Status == Billing.BillingStatuses.TrialExpired)
                    .ToListAsync(ct))
                .Where(a => Trials.TrialStates.InState(a, trialState, now)).Select(a => a.Id).ToList();
            var leads = await db.Set<Lead>().Where(l => l.LinkedAccountId != null && trials.Contains(l.LinkedAccountId.Value) &&
                                                       l.ContactEmail != null && l.EmailConsent &&
                                                       l.Status != LeadStatuses.DoNotContact).ToListAsync(ct);
            foreach (var lead in leads)
            {
                var s = await EngageAudience.EnsureFromLeadAsync(db, lead, "trial lifecycle enrolment", now, ct);
                if (s is not null) candidates.Add(s);
            }
        }
        var count = 0;
        foreach (var s in candidates.DistinctBy(s => s.Id))
        {
            if (already.Contains(s.Id)) continue;
            if (s.Email is null || suppressed.Contains(s.Email) || EngageRules.CannotMessage(s, "email", false) is not null) continue;
            db.Set<NurtureEnrolment>().Add(new NurtureEnrolment
            {
                SequenceId = seq.Id, SubscriberId = s.Id, NextPosition = first.Position, NextDueUtc = now.AddDays(first.DelayDays),
                EnrolledUtc = now, UpdatedUtc = now,
            });
            already.Add(s.Id);
            count++;
        }
        if (count > 0 || db.ChangeTracker.HasChanges()) await db.SaveChangesAsync(ct);
        return count;
    }
}
