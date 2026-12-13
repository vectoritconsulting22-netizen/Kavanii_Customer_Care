using System.Text;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.ContactCentre;

/// <summary>What placing the next call did: the call, or why nothing was dialled.</summary>
public sealed record SalesDialResult(bool Placed, Guid? CallId, Guid? TargetId, IReadOnlyList<string> Reasons);

/// <summary>Why one lead in a campaign can or can't be called now.</summary>
public sealed record SalesTargetCheck(bool Allowed, IReadOnlyList<string> Reasons, bool Permanent);

/// <summary>
/// Runs AI sales call campaigns, one call at a time across all campaigns. Nothing dials unless every check passes:
/// the compliance sign-off, the outbound emergency stop, the "ai-sales-calls" automation mode (advisory by default),
/// the outbound AI gate (switch, recorded consent, Do Not Call, calling hours where the person is, national and listed
/// public holidays), the Do Not Call Register wash, Twilio and AI being connected, and no other sales call in progress.
/// </summary>
public sealed class SalesCallRunner(BackOfficeDbContext db, ContactCentreService cc, IOutboundConsentSource consents,
    IDncrWashClient dncr, ILogger<SalesCallRunner> logger)
{
    public const string AiPurpose = "sales-call";
    public const string SummaryPurpose = "sales-call-summary";
    public const string LeadEventKind = "ai-call";
    public const string By = "AI sales call";
    public const string StartPath = ContactCentreWebhooks.Prefix + "/sales/start";

    public const int MaxEnrol = 1000;

    // ---------- Enrolment ----------

    /// <summary>Adds the campaign's matching leads (with a phone number) that aren't in it yet.</summary>
    public async Task<int> EnrolAsync(SalesCallCampaign campaign, CancellationToken ct)
    {
        var statuses = SalesCallRules.Statuses(campaign.LeadStatuses);
        if (statuses.Count == 0) return 0;
        var already = db.Set<SalesCallTarget>().Where(t => t.CampaignId == campaign.Id).Select(t => t.LeadId);
        var q = db.Set<Lead>().AsNoTracking()
            .Where(l => statuses.Contains(l.Status) && l.PhoneDigits != null && l.PhoneDigits != "" && !l.DoNotCall &&
                        !already.Contains(l.Id));
        if (campaign.OwnerId is { } owner) q = q.Where(l => l.OwnerId == owner);
        var ids = await q.OrderByDescending(l => l.Score).Select(l => l.Id).Take(MaxEnrol).ToListAsync(ct);
        var now = cc.Now;
        foreach (var id in ids)
            db.Set<SalesCallTarget>().Add(new SalesCallTarget { CampaignId = campaign.Id, LeadId = id, CreatedUtc = now, UpdatedUtc = now });
        await db.SaveChangesAsync(ct);
        return ids.Count;
    }

    // ---------- Checks ----------

    /// <summary>The checks that apply to every call, whoever's being called.</summary>
    public async Task<List<string>> ProgrammeBlocksAsync(bool scheduled, CancellationToken ct)
    {
        var reasons = new List<string>();
        var (_, locked) = await SalesCallRules.SignOffAsync(db, ct);
        if (locked is not null) reasons.Add(locked);
        if (await Automation.StoppedAsync(db, AutomationStops.Outbound, ct) is { } stopped) reasons.Add(stopped);
        var mode = await Automation.ModeAsync(db, AutomationActivities.AiSalesCalls, ct);
        if (mode == AutomationModes.Advisory)
            reasons.Add("AI sales calls are advisory (Command centre → Automation): campaigns show who would be called, but nothing dials.");
        else if (scheduled && mode != AutomationModes.Autopilot)
            reasons.Add("AI sales calls need a person to press Call next (approval mode).");
        if (!cc.Options.AiOutboundEnabled) reasons.Add("Outbound AI calling is switched off (ContactCentre:AiOutboundEnabled).");
        if (!cc.Twilio.IsConfigured) reasons.Add("Twilio isn't connected on this server.");
        if (!cc.Ai.IsConfigured) reasons.Add("AI isn't connected on this server.");
        if (await LiveCallAsync(ct) is not null) reasons.Add("Another AI sales call is in progress (one at a time).");
        return reasons;
    }

    /// <summary>The sales call in progress, if any (one at a time).</summary>
    public async Task<CallRecord?> LiveCallAsync(CancellationToken ct)
    {
        var since = cc.Now - SalesCallRules.CallTimeout;
        var calling = db.Set<SalesCallTarget>().Where(t => t.State == SalesTargetStates.Calling && t.LastCallId != null)
            .Select(t => t.LastCallId);
        return await db.Set<CallRecord>().AsNoTracking()
            .Where(c => calling.Contains(c.Id) && CallStates.Live.Contains(c.State) && c.StartedUtc >= since)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>The checks for one lead: status, number, consent, Do Not Call, calling hours, the Register wash.</summary>
    public async Task<SalesTargetCheck> CheckAsync(Lead lead, CancellationToken ct)
    {
        var now = cc.Now;
        var e164 = E164.From(lead.ContactPhone ?? lead.PhoneDigits);
        var digits = Customers.PhoneNumbers.Normalise(e164) ?? "";
        if (digits.Length == 0) return new(false, ["No phone number on the lead."], true);
        if (!SalesCallRules.CallableStatuses.Contains(lead.Status))
            return new(false, [$"The lead is {lead.Status.Replace('-', ' ')}."], true);
        var consent = await consents.GetAsync(CallRelatedTypes.Lead, lead.Id.ToString(), digits, ct);
        var gate = OutboundAiGate.Check(true, consent, e164, SalesCallRules.ZoneForState(lead.State), now,
            SalesCallRules.Holidays(cc.Options.PublicHolidays, now));
        var reasons = gate.Reasons.ToList();
        var wash = await db.Set<DncrWashResult>().AsNoTracking().FirstOrDefaultAsync(w => w.PhoneDigits == digits, ct);
        if (SalesCallRules.WashBlock(wash, dncr.IsConfigured, now) is { } washBlock) reasons.Add(washBlock);
        var permanent = consent?.DoNotCall == true || wash is { Registered: true } && wash.ExpiresUtc > now;
        return new(reasons.Count == 0, reasons, permanent);
    }

    // ---------- Dialling ----------

    /// <summary>
    /// Places the next call, or says why not. <paramref name="scheduled"/> is the autopilot tick (needs autopilot mode);
    /// otherwise a person pressed Call next (approval or autopilot).
    /// </summary>
    public async Task<SalesDialResult> PlaceNextAsync(Guid? campaignId, bool scheduled, string by, CancellationToken ct)
    {
        await FinaliseAsync(ct);
        var blocks = await ProgrammeBlocksAsync(scheduled, ct);
        if (blocks.Count > 0) return new(false, null, null, blocks);

        var now = cc.Now;
        var campaigns = await db.Set<SalesCallCampaign>()
            .Where(c => c.Status == SalesCampaignStatuses.Active && (campaignId == null || c.Id == campaignId)).ToListAsync(ct);
        if (campaigns.Count == 0) return new(false, null, null, ["No active campaign."]);
        var ids = campaigns.Select(c => c.Id).ToList();
        var due = await db.Set<SalesCallTarget>()
            .Where(t => ids.Contains(t.CampaignId) && t.State == SalesTargetStates.Pending &&
                        (t.NextAttemptUtc == null || t.NextAttemptUtc <= now))
            .OrderBy(t => t.Attempts).ThenBy(t => t.CreatedUtc).Take(200).ToListAsync(ct);
        if (due.Count == 0) return new(false, null, null, ["Nobody is due a call."]);

        var leadIds = due.Select(t => t.LeadId).ToList();
        var leads = await db.Set<Lead>().Where(l => leadIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        if (dncr.IsConfigured)
        {
            try
            {
                await DncrWash.WashStaleAsync(db, dncr, leads.Values.Select(l => l.PhoneDigits ?? ""), by, now, ct);
            }
            catch (DncrException e)
            {
                return new(false, null, null, [$"Couldn't wash numbers against the Do Not Call Register: {e.Message}"]);
            }
        }

        string? lastReason = null;
        foreach (var t in due)
        {
            if (!leads.TryGetValue(t.LeadId, out var lead))
            {
                Block(t, "The lead was deleted.", true, now);
                continue;
            }
            var check = await CheckAsync(lead, ct);
            if (!check.Allowed)
            {
                Block(t, string.Join(" ", check.Reasons), check.Permanent, now);
                lastReason = check.Reasons[0];
                continue;
            }
            var campaign = campaigns.First(c => c.Id == t.CampaignId);
            var result = await DialAsync(t, lead, campaign, by, ct);
            return result;
        }
        await db.SaveChangesAsync(ct);
        return new(false, null, null, [lastReason is null ? "Nobody can be called right now." : $"Nobody can be called right now. For example: {lastReason}"]);
    }

    private static void Block(SalesCallTarget t, string reason, bool permanent, DateTime now)
    {
        t.BlockedReason = ContactCentreService.Cut(reason, 500);
        if (permanent) t.State = SalesTargetStates.Blocked;
        t.UpdatedUtc = now;
    }

    private async Task<SalesDialResult> DialAsync(SalesCallTarget t, Lead lead, SalesCallCampaign campaign, string by,
        CancellationToken ct)
    {
        var now = cc.Now;
        var e164 = E164.From(lead.ContactPhone ?? lead.PhoneDigits)!;
        var call = new CallRecord
        {
            Direction = CallDirections.Outbound, From = cc.Twilio.CallerIdForSales, To = e164, Handler = CallHandlers.Ai,
            RelatedType = CallRelatedTypes.Lead, RelatedId = lead.Id.ToString(), LeadRef = lead.Id.ToString(),
            StaffName = ContactCentreService.Cut(by, 200), Queue = CallQueues.Sales, State = CallStates.Ringing,
            StartedUtc = now, UpdatedUtc = now,
        };
        db.Set<CallRecord>().Add(call);
        t.State = SalesTargetStates.Calling;
        t.Attempts++;
        t.LastAttemptUtc = now;
        t.LastCallId = call.Id;
        t.NextAttemptUtc = null;
        t.BlockedReason = null;
        t.Step = SalesCallSteps.Permission;
        t.UpdatedUtc = now;
        campaign.LastDialUtc = now;
        await db.SaveChangesAsync(ct);
        try
        {
            call.TwilioCallSid = await cc.Gateway.CreateCallAsync(e164, call.From, cc.CallUrl(StartPath, call.Id),
                cc.Url(ContactCentreWebhooks.Prefix + "/status"), ct);
        }
        catch (TwilioException e)
        {
            call.State = CallStates.Failed;
            SalesCallRules.AfterNoAnswer(t, campaign, now);
            t.BlockedReason = ContactCentreService.Cut($"Twilio couldn't place the call: {e.Message}", 500);
            await db.SaveChangesAsync(ct);
            return new(false, call.Id, t.Id, [t.BlockedReason]);
        }
        cc.AddEvent(call, "dial", "ai-sales", $"AI sales call (campaign {campaign.Name}, attempt {t.Attempts}).");
        await db.SaveChangesAsync(ct);
        await cc.AuditSystemAsync(call, "calls.ai-sales",
            $"AI sales call to {E164.Display(e164)} for lead {lead.PracticeName} (campaign {campaign.Name}, attempt {t.Attempts}, by {by}).", ct);
        return new(true, call.Id, t.Id, []);
    }

    // ---------- After the call ----------

    /// <summary>
    /// Settles calls that have ended: an unanswered call is retried later (or the lead is exhausted); a conversation that
    /// ended early is marked so; and every answered call gets its summary in the lead's history.
    /// </summary>
    public async Task<int> FinaliseAsync(CancellationToken ct)
    {
        var now = cc.Now;
        var open = await db.Set<SalesCallTarget>()
            .Where(t => t.LastCallId != null && (t.State == SalesTargetStates.Calling ||
                                                 (t.State == SalesTargetStates.Done && t.SummarisedUtc == null)))
            .Take(50).ToListAsync(ct);
        var done = 0;
        foreach (var t in open)
        {
            var call = await db.Set<CallRecord>().FirstOrDefaultAsync(c => c.Id == t.LastCallId, ct);
            var timedOut = call is null || call.StartedUtc < now - SalesCallRules.CallTimeout;
            if (t.State == SalesTargetStates.Calling)
            {
                if (call is not null && !CallStates.IsFinal(call.State) && !timedOut) continue;
                var campaign = await db.Set<SalesCallCampaign>().FirstOrDefaultAsync(c => c.Id == t.CampaignId, ct);
                if (call?.AnsweredUtc is null)
                {
                    if (campaign is not null) SalesCallRules.AfterNoAnswer(t, campaign, now);
                    else t.State = SalesTargetStates.Exhausted;
                    await db.SaveChangesAsync(ct);
                    done++;
                    continue;
                }
                t.State = SalesTargetStates.Done;
                t.Outcome ??= SalesCallOutcomes.Ended;
                t.UpdatedUtc = now;
            }
            if (call is not null && (CallStates.IsFinal(call.State) || timedOut || t.Step == SalesCallSteps.End))
            {
                await SummariseAsync(t, call, ct);
                done++;
            }
            await db.SaveChangesAsync(ct);
        }
        return done;
    }

    /// <summary>The after-call summary: AI (Australian-hosted route) when connected, else from the recorded answers.</summary>
    public async Task SummariseAsync(SalesCallTarget t, CallRecord call, CancellationToken ct)
    {
        var now = cc.Now;
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == t.LeadId, ct);
        var turns = await db.Set<CallAiTurn>().AsNoTracking().Where(x => x.CallId == call.Id).OrderBy(x => x.Turn).ToListAsync(ct);
        var transcript = new StringBuilder();
        foreach (var turn in turns)
        {
            if (turn.CallerText.Length > 0) transcript.Append("Caller: ").AppendLine(turn.CallerText);
            transcript.Append("AI: ").AppendLine(turn.AgentText);
        }
        var plain = $"Outcome: {SalesCallOutcomes.Label(t.Outcome)}." +
                    (t.Answers is { Length: > 0 } a ? " Answers: " + a.Replace('\n', ' ') : "");
        var summary = plain;
        if (cc.Ai.IsConfigured && transcript.Length > 0)
        {
            var result = await cc.Ai.CompleteAsync(new AiRequest(SummaryPurpose,
                "You summarise an AI sales call made for Kavanii (practice management software) to a practice. Write two " +
                "to four plain sentences for the sales team: who answered, what they said about their practice and current " +
                "software, their interest, and the outcome and next step. Never include patient information, card numbers " +
                "or anything about individual patients. Don't invent anything that isn't in the transcript.",
                [new AiMessage("user", $"Outcome: {SalesCallOutcomes.Label(t.Outcome)}\n\nTranscript:\n{transcript}")],
                MaxTokens: 300, CustomerSensitive: true), ct);
            if (result.Ok && !string.IsNullOrWhiteSpace(result.Text))
                summary = Support.PatientDataMask.Mask(result.Text.Trim(), out _);
            else logger.LogInformation("The AI sales call summary failed ({Error}); using the recorded answers.", result.Error);
        }
        t.Summary = ContactCentreService.Cut(summary, 2000);
        t.SummarisedUtc = now;
        t.UpdatedUtc = now;
        call.AiSummary ??= ContactCentreService.Cut(summary, 4000);
        if (lead is not null)
        {
            db.Set<LeadEvent>().Add(new LeadEvent
            {
                LeadId = lead.Id, Kind = LeadEventKind, Code = t.Outcome, Detail = ContactCentreService.Cut(summary, 1000),
                CreatedBy = By, OccurredUtc = now,
            });
            lead.LastContactedUtc = now;
            if (t.Outcome is SalesCallOutcomes.Interested or SalesCallOutcomes.HandedOff && lead.NextActionDueUtc is null)
            {
                lead.NextAction = "Follow up the AI sales call";
                lead.NextActionDueUtc = now.AddDays(1);
            }
            lead.UpdatedUtc = now;
        }
        await db.SaveChangesAsync(ct);
    }

    // ---------- Command centre ----------

    /// <summary>Follow-ups from AI sales calls, and the missing sign-off when a campaign is waiting on it.</summary>
    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var list = new List<RecommendationCandidate>();
        var (_, locked) = await SalesCallRules.SignOffAsync(db, ct);
        var waiting = await db.Set<SalesCallCampaign>().AsNoTracking().CountAsync(c => c.Status == SalesCampaignStatuses.Active, ct);
        if (locked is not null && waiting > 0)
            list.Add(new(RecommendationSources.FollowUp, "sales-calls:sign-off", "sales",
                "Complete the AI sales call compliance sign-off",
                $"{waiting} active AI sales call campaign{(waiting == 1 ? " is" : "s are")} waiting. {locked}",
                null, RecommendationImpacts.Medium, "none", false, true, "#/marketing/sales-calls", Urgency: 5));

        var since = now.AddDays(-14);
        var follow = await db.Set<SalesCallTarget>().AsNoTracking()
            .Where(t => t.State == SalesTargetStates.Done && t.SummarisedUtc != null && t.SummarisedUtc >= since &&
                        SalesCallOutcomes.FollowUp.Contains(t.Outcome!))
            .Join(db.Set<Lead>().AsNoTracking(), t => t.LeadId, l => l.Id, (t, l) => new { t, l })
            .Where(x => !PipelineRules.Closed.Contains(x.l.Status) && x.l.Status != Marketing.LeadStatuses.DemoBooked &&
                        (x.l.LastContactedUtc == null || x.l.LastContactedUtc <= x.t.SummarisedUtc))
            .OrderByDescending(x => x.t.SummarisedUtc).Take(CommandCentre.MaxPerSource).ToListAsync(ct);
        foreach (var x in follow)
            list.Add(new(RecommendationSources.FollowUp, $"sales-call:{x.t.Id}", "sales",
                $"Follow up {x.l.PracticeName} after their AI sales call",
                x.t.Outcome == SalesCallOutcomes.HandedOff
                    ? "They asked for a person during the AI call. Make sure someone spoke with them."
                    : "They were interested but didn't book a demo.",
                x.t.Summary, RecommendationImpacts.High, "none", false, true, $"#/marketing/leads/{x.l.Id}", Urgency: 8));
        return list;
    }
}

/// <summary>
/// Every minute (off when Jobs:SalesCalls is false): settles finished AI sales calls and writes their summaries; in
/// autopilot mode, also places the next due call when every check passes. Outside autopilot it runs on the shared idle
/// tick when nobody is using the Back Office (<see cref="Infrastructure.IdlePacer"/>); in autopilot it keeps to every
/// minute, so due calls aren't held back.
/// </summary>
public sealed class SalesCallScheduler(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock,
    Infrastructure.IdlePacer pacer, ILogger<SalesCallScheduler> logger) : BackgroundService
{
    public const string Enabled = "Jobs:SalesCalls";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue(Enabled, true)) return;
        var autopilot = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (autopilot) await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
                else await pacer.WaitAsync(TimeSpan.FromMinutes(1), stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var runner = scope.ServiceProvider.GetRequiredService<SalesCallRunner>();
                await runner.FinaliseAsync(stoppingToken);
                var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
                autopilot = await Automation.ModeAsync(db, AutomationActivities.AiSalesCalls, stoppingToken)
                            == AutomationModes.Autopilot;
                if (autopilot) await runner.PlaceNextAsync(null, scheduled: true, "Autopilot", stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e) { logger.LogWarning(e, "The AI sales call scheduler failed; it tries again in a minute."); }
        }
    }
}
