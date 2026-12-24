using System.Text.Json;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

public static class BillingJobSettings
{
    /// <summary>False turns both background loops off (tests drive them by hand). Default true.</summary>
    public const string Enabled = "Billing:BackgroundJobs";
    public const string KavaniiSyncMinutes = "Billing:KavaniiSyncMinutes";
    public const string OutboxSeconds = "Billing:OutboxSeconds";
    /// <summary>How often usage is pulled from Kavanii (recent days again each time). Default 24.</summary>
    public const string UsagePullHours = "Billing:UsagePullHours";
    /// <summary>How often credit balances are checked for 50/75/90/100% notices. Default 60.</summary>
    public const string CreditNoticeMinutes = "Billing:CreditNoticeMinutes";

    public const int DefaultKavaniiSyncMinutes = 15;
    public const int DefaultOutboxSeconds = 30;
    public const int DefaultUsagePullHours = 24;
    public const int DefaultCreditNoticeMinutes = 60;
}

public sealed record OutboxRunResult(int Sent, int Failed);

/// <summary>
/// Delivers queued subscription updates to Kavanii (contract 5.1). A failure waits 30 s, 1 min, 2 min, ... up to an
/// hour between tries and never gives up; the newest state for a practice replaces an undelivered older one.
/// </summary>
public sealed class KavaniiOutboxSender(BackOfficeDbContext db, KavaniiServiceClient kavanii, TimeProvider clock,
    ILogger<KavaniiOutboxSender> logger)
{
    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan LongestRetry = TimeSpan.FromHours(1);
    public const int BatchSize = 50;

    public static TimeSpan Backoff(int attempts)
    {
        var seconds = FirstRetry.TotalSeconds * Math.Pow(2, Math.Clamp(attempts - 1, 0, 20));
        return TimeSpan.FromSeconds(Math.Min(seconds, LongestRetry.TotalSeconds));
    }

    public async Task<OutboxRunResult> SendDueAsync(CancellationToken ct)
    {
        if (!kavanii.IsConfigured) return new OutboxRunResult(0, 0);

        var now = clock.GetUtcNow().UtcDateTime;
        // A practice deleted in Kavanii would only answer 404: its updates wait, and go if the practice comes back.
        var removed = db.BillingAccounts.IgnoreQueryFilters().Where(a => a.RemovedFromKavaniiUtc != null).Select(a => a.PracticeId);
        var due = await db.KavaniiOutbox
            .Where(o => o.SentUtc == null && o.NextAttemptUtc <= now && !removed.Contains(o.PracticeId))
            .OrderBy(o => o.Id)
            .Take(BatchSize)
            .ToListAsync(ct);

        int sent = 0, failed = 0;
        foreach (var row in due)
        {
            var attemptAt = clock.GetUtcNow().UtcDateTime;
            row.Attempts++;
            row.LastAttemptUtc = attemptAt;
            try
            {
                var update = JsonSerializer.Deserialize<KavaniiSubscriptionUpdate>(row.PayloadJson, BillingService.PayloadJson)
                             ?? throw new KavaniiServiceException("The queued update couldn't be read.");
                await kavanii.PutSubscriptionAsync(row.PracticeId, update, ct);
                row.SentUtc = attemptAt;
                row.LastError = null;
                sent++;
            }
            catch (Exception e) when (e is KavaniiServiceException or JsonException or HttpRequestException)
            {
                row.LastError = Cut(e.Message, 500);
                row.NextAttemptUtc = attemptAt + Backoff(row.Attempts);
                failed++;
                logger.LogWarning("Couldn't update Kavanii for practice {PracticeId} (try {Attempts}): {Error}",
                    row.PracticeId, row.Attempts, e.Message);
            }
            await db.SaveChangesAsync(ct);
        }
        return new OutboxRunResult(sent, failed);
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}

public sealed record KavaniiSyncResult(int Seen, int Created, int Renamed, int TrialsSent = 0, int Removed = 0, int Restored = 0);

/// <summary>
/// Picks up practices from Kavanii's list (contract 4). A practice the Back Office hasn't seen gets a billing account,
/// with its status and trial end from Kavanii. Known practices only have their name refreshed: after that, Stripe and
/// staff actions own the status. Never deletes: a practice deleted in Kavanii is marked removed (and hidden), and only
/// when the whole list was read, Kavanii had listed it before, and its summary now answers 404.
/// The Back Office owns the trial end: a trial without one gets Kavanii's date, or its start plus the trial length, and
/// every trial is sent to Kavanii once so both show the same days left.
/// </summary>
public sealed class KavaniiPracticeSync(BackOfficeDbContext db, KavaniiServiceClient kavanii, BillingService billing,
    TimeProvider clock, ILogger<KavaniiPracticeSync> logger, AuditLog audit)
{
    /// <summary>A trial end filled in now is never sooner than this, so nobody is locked out without the reminders.</summary>
    public const int MinimumDaysWhenFilled = 7;

    public const int PageSize = 100;
    public const int MaxPages = 1000;

    /// <summary>One run at a time, whether from the timer or the "Sync now" button.</summary>
    private static readonly SemaphoreSlim Running = new(1, 1);

    public async Task<KavaniiSyncResult> RunAsync(CancellationToken ct)
    {
        if (!kavanii.IsConfigured) throw new KavaniiServiceException("The Kavanii connection isn't set up yet.");

        await Running.WaitAsync(ct);
        try
        {
            int seen = 0, created = 0, renamed = 0, trialsSent = 0, restored = 0;
            var listed = new HashSet<Guid>();
            var readWholeList = false;
            var trialDays = await Trials.TrialRules.TrialDaysAsync(db, ct);
            for (var page = 1; page <= MaxPages; page++)
            {
                var result = await kavanii.GetPracticesAsync(page, PageSize, ct: ct);
                if (result.Items.Count == 0) { readWholeList = true; break; }

                var ids = result.Items.Select(p => p.PracticeId).ToList();
                listed.UnionWith(ids);
                // Removed accounts too: a practice that is back in Kavanii is restored, never added a second time.
                var known = await db.BillingAccounts.IgnoreQueryFilters().Where(a => ids.Contains(a.PracticeId))
                    .ToDictionaryAsync(a => a.PracticeId, ct);
                var everSent = (await db.KavaniiOutbox.Where(o => ids.Contains(o.PracticeId)).Select(o => o.PracticeId)
                    .Distinct().ToListAsync(ct)).ToHashSet();
                var now = clock.GetUtcNow().UtcDateTime;
                // Trial ends set here, for the audit log once the page is saved (defect 84).
                var trialEndsSet = new List<(BillingAccount Account, DateTime? FromKavanii)>();
                var restoredNow = new List<BillingAccount>();

                foreach (var practice in result.Items.DistinctBy(p => p.PracticeId))
                {
                    seen++;
                    var name = Cut((practice.Name ?? "").Trim(), 300);
                    if (known.TryGetValue(practice.PracticeId, out var account))
                    {
                        if (account.RemovedFromKavaniiUtc is not null)
                        {
                            account.RemovedFromKavaniiUtc = null;
                            account.UpdatedUtc = now;
                            restoredNow.Add(account);
                            restored++;
                        }
                        if (name.Length > 0 && account.PracticeName != name)
                        {
                            account.PracticeName = name;
                            account.UpdatedUtc = now;
                            renamed++;
                        }
                        account.LastKavaniiSyncUtc = now;
                        if (practice.CreatedUtc is { } registered && account.RegisteredUtc != AsUtc(registered))
                            account.RegisteredUtc = AsUtc(registered);
                        if (BillingStatuses.IsTrial(account.Status) && account.TrialEndsUtc is null)
                        {
                            var kavaniiSummary = await SummaryAsync(practice.PracticeId, ct);
                            db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.System, null, "Trial end filled in for Kavanii.");
                            account.TrialEndsUtc = FilledTrialEnd(account, kavaniiSummary?.Subscription?.TrialEndsAt, trialDays, now);
                            account.UpdatedUtc = now;
                            trialEndsSet.Add((account, kavaniiSummary?.Subscription?.TrialEndsAt));
                            await billing.EnqueuePushAsync(account, ct);
                            trialsSent++;
                        }
                        else if (BillingStatuses.IsTrial(account.Status) && !everSent.Contains(account.PracticeId))
                        {
                            // Kavanii has never had this trial from the Back Office: send it once.
                            await billing.EnqueuePushAsync(account, ct);
                            trialsSent++;
                        }
                        continue;
                    }

                    var summary = await SummaryAsync(practice.PracticeId, ct);
                    var status = BillingStatuses.FromKavanii(summary?.Subscription?.Status ?? practice.SubscriptionStatus);
                    // A new sign-up whose owner hasn't confirmed their email yet (contract 7.5).
                    if (status == BillingStatuses.Trial && summary?.OwnerActivated == false) status = BillingStatuses.PendingActivation;
                    db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Kavanii, null, "New practice found in Kavanii.");
                    var added = new BillingAccount
                    {
                        PracticeId = practice.PracticeId,
                        PracticeName = name.Length > 0 ? name : "Unnamed practice",
                        Status = status,
                        Places = 1,
                        Interval = BillingIntervals.Month,
                        TrialEndsUtc = summary?.Subscription?.TrialEndsAt is { } t && t.Year > 2000 ? TrialDates.FromKavanii(t) : null,
                        // A practice that was on Zoho Billing: kept for the Zoho imports and the owner's "add your card" note.
                        ZohoSubscriptionId = ZohoMove.ZohoId(summary?.Subscription?.Id),
                        MovedFromZohoUtc = ZohoMove.ZohoId(summary?.Subscription?.Id) is null ? null : now,
                        LastKavaniiSyncUtc = now,
                        RegisteredUtc = practice.CreatedUtc is { } signedUp ? AsUtc(signedUp) : null,
                        CreatedUtc = now,
                        UpdatedUtc = now,
                    };
                    // The plan Kavanii reports, or for a trial the plan that covers its practitioners.
                    await PlanAlignment.AlignAsync(db, added, summary, ct);
                    if (BillingStatuses.IsTrial(added.Status))
                    {
                        added.TrialEndsUtc = FilledTrialEnd(added, summary?.Subscription?.TrialEndsAt, trialDays, now);
                        trialEndsSet.Add((added, summary?.Subscription?.TrialEndsAt));
                        await billing.EnqueuePushAsync(added, ct);
                        trialsSent++;
                    }
                    db.BillingAccounts.Add(added);
                    // The owners the practice registered with become its first contacts.
                    await Customers.RegisteredContacts.AddOwnersAsync(db, added, summary?.Owners, now, ct);
                    created++;
                }

                await db.SaveChangesAsync(ct);
                foreach (var (account, fromKavanii) in trialEndsSet)
                    await audit.WriteAsync(AuditActorTypes.System, "billing-sync", "Kavanii sync", BillingAuditActions.TrialEnd,
                        $"{account.PracticeName} ({account.PracticeId})", AuditStatus.Success, TrialEndDetail(account.TrialEndsUtc, fromKavanii));
                foreach (var account in restoredNow)
                    await audit.WriteAsync(AuditActorTypes.System, "billing-sync", "Kavanii sync", BillingAuditActions.PracticeRestored,
                        $"{account.PracticeName} ({account.PracticeId})", AuditStatus.Success, "The practice is in Kavanii again, so it is shown again.");
                if (page * result.PageSize >= result.Total || result.PageSize <= 0) { readWholeList = true; break; }
            }

            // Only a complete read can say a practice is missing; an empty list is more likely a fault than no practices.
            var removed = readWholeList && listed.Count > 0 ? await RemoveDeletedAsync(listed, ct) : 0;

            return new KavaniiSyncResult(seen, created, renamed, trialsSent, removed, restored);
        }
        finally
        {
            Running.Release();
        }
    }

    /// <summary>
    /// Marks removed the accounts whose practice was deleted in Kavanii: Kavanii listed it before (so a website sign-up
    /// still waiting for its practice is never touched), it is missing from the whole list just read, and its summary now
    /// answers 404. Any other answer, or no answer, leaves the account as it is until the next run.
    /// </summary>
    private async Task<int> RemoveDeletedAsync(HashSet<Guid> listed, CancellationToken ct)
    {
        var everListed = await db.BillingAccounts.Where(a => a.LastKavaniiSyncUtc != null)
            .Select(a => a.PracticeId).ToListAsync(ct);
        var missing = everListed.Where(id => !listed.Contains(id)).ToList();

        var removed = 0;
        foreach (var practiceId in missing)
        {
            try
            {
                if (await kavanii.GetPracticeSummaryAsync(practiceId, ct) is not null) continue;
            }
            catch (Exception e) when (e is KavaniiServiceException or HttpRequestException or JsonException)
            {
                logger.LogWarning("Couldn't check whether practice {PracticeId} was deleted in Kavanii: {Error}", practiceId, e.Message);
                continue;
            }

            var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
            if (account is null) continue;
            var now = clock.GetUtcNow().UtcDateTime;
            account.RemovedFromKavaniiUtc = now;
            account.UpdatedUtc = now;
            await db.SaveChangesAsync(ct);
            removed++;
            logger.LogInformation("Practice {PracticeId} was deleted in Kavanii, so its account is hidden.", practiceId);
            var stripe = account.StripeSubscriptionId is null ? ""
                : $" It still has Stripe subscription {account.StripeSubscriptionId} ({account.Status}): cancel it in Stripe if it should stop.";
            await audit.WriteAsync(AuditActorTypes.System, "billing-sync", "Kavanii sync", BillingAuditActions.PracticeRemoved,
                $"{account.PracticeName} ({account.PracticeId})", AuditStatus.Success,
                "The practice was deleted in Kavanii, so it is hidden in the Back Office; its history is kept." + stripe);
        }
        return removed;
    }

    /// <summary>The summary adds the trial end and plan. If it fails, the list's status is enough to start with.</summary>
    private async Task<KavaniiPracticeSummary?> SummaryAsync(Guid practiceId, CancellationToken ct)
    {
        try
        {
            return await kavanii.GetPracticeSummaryAsync(practiceId, ct);
        }
        catch (KavaniiServiceException e)
        {
            logger.LogWarning("Couldn't read Kavanii's summary for practice {PracticeId}: {Error}", practiceId, e.Message);
            return null;
        }
    }

    /// <summary>
    /// The trial end for a trial without one: Kavanii's date when it has one; otherwise the day the practice registered (or
    /// the account was made) plus the trial length. A date it works out is never sooner than <see cref="MinimumDaysWhenFilled"/>
    /// days away, so an older trial isn't ended the moment it gets a date.
    /// </summary>
    public static DateTime FilledTrialEnd(BillingAccount account, DateTime? kavaniiTrialEnd, int trialDays, DateTime now)
    {
        if (account.TrialEndsUtc is { } existing) return existing;
        // Kavanii's value is the exact end, or (older Kavanii) the last day, which runs to the end of that day (defect 84).
        if (kavaniiTrialEnd is { } k && k.Year > 2000) return TrialDates.FromKavanii(k);
        var start = account.TrialStartedUtc ?? account.RegisteredUtc ?? account.CreatedUtc;
        if (start == default) start = now;
        var ends = start.AddDays(trialDays);
        var earliest = now.AddDays(MinimumDaysWhenFilled);
        return ends < earliest ? earliest : ends;
    }

    /// <summary>"Trial end set to 2026-12-26 13:00 UTC (last day 26 Dec 2026 in Sydney); Kavanii sent 2026-12-26 00:00."</summary>
    public static string TrialEndDetail(DateTime? endsUtc, DateTime? fromKavanii)
    {
        if (endsUtc is not { } ends) return "No trial end set.";
        var lastDay = TimeZoneInfo.ConvertTimeFromUtc(ends.AddSeconds(-1), TrialDates.Zone);
        var text = $"Trial end set to {ends:yyyy-MM-dd HH:mm} UTC (last day {lastDay:d MMM yyyy} in Sydney)";
        return fromKavanii is { } k && k.Year > 2000
            ? $"{text}; Kavanii sent {k:yyyy-MM-dd HH:mm}{(k.Kind == DateTimeKind.Utc ? " UTC" : "")}."
            : $"{text}; worked out from the trial start and length.";
    }

    private static DateTime AsUtc(DateTime t) =>
        t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc);

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}

/// <summary>
/// Runs the Kavanii practice sync every 15 minutes and the outbox sender every 30 seconds. When nobody is using the
/// Back Office the loop runs on the shared idle tick instead (<see cref="Infrastructure.IdlePacer"/>), and the timed
/// jobs run on the first tick after they are due.
/// </summary>
public sealed class BillingBackgroundService(IServiceScopeFactory scopes, IConfiguration configuration,
    TimeProvider clock, Infrastructure.IdlePacer pacer, ILogger<BillingBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue(BillingJobSettings.Enabled, true)) return;

        var syncEvery = TimeSpan.FromMinutes(Math.Max(1,
            configuration.GetValue(BillingJobSettings.KavaniiSyncMinutes, BillingJobSettings.DefaultKavaniiSyncMinutes)));
        var outboxEvery = TimeSpan.FromSeconds(Math.Max(5,
            configuration.GetValue(BillingJobSettings.OutboxSeconds, BillingJobSettings.DefaultOutboxSeconds)));
        var nextSync = clock.GetUtcNow();
        var nextActivity = clock.GetUtcNow() + TimeSpan.FromMinutes(2);
        var nextLifecycle = clock.GetUtcNow() + TimeSpan.FromMinutes(1);
        var nextPolicy = clock.GetUtcNow() + TimeSpan.FromMinutes(3);
        var nextReconcile = clock.GetUtcNow() + TimeSpan.FromMinutes(10);
        var nextReminders = clock.GetUtcNow() + TimeSpan.FromMinutes(20);
        var nextPriceMoves = clock.GetUtcNow() + TimeSpan.FromMinutes(6);
        var nextNotices = clock.GetUtcNow() + TimeSpan.FromMinutes(4);
        var nextChainCheck = clock.GetUtcNow() + TimeSpan.FromMinutes(15);
        var nextReferrals = clock.GetUtcNow() + TimeSpan.FromMinutes(25);
        var usageEvery = TimeSpan.FromHours(Math.Max(1,
            configuration.GetValue(BillingJobSettings.UsagePullHours, BillingJobSettings.DefaultUsagePullHours)));
        var noticesEvery = TimeSpan.FromMinutes(Math.Max(5,
            configuration.GetValue(BillingJobSettings.CreditNoticeMinutes, BillingJobSettings.DefaultCreditNoticeMinutes)));
        var nextUsage = clock.GetUtcNow() + TimeSpan.FromMinutes(4);
        var nextCreditNotices = clock.GetUtcNow() + TimeSpan.FromMinutes(6);

        while (!stoppingToken.IsCancellationRequested)
        {
            if (clock.GetUtcNow() >= nextSync)
            {
                nextSync = clock.GetUtcNow() + syncEvery;
                await RunSafely(stoppingToken, async sp =>
                {
                    var kavanii = sp.GetRequiredService<KavaniiServiceClient>();
                    if (!kavanii.IsConfigured) return;
                    var result = await sp.GetRequiredService<KavaniiPracticeSync>().RunAsync(stoppingToken);
                    if (result.Created > 0 || result.Renamed > 0 || result.Removed > 0 || result.Restored > 0)
                        await sp.GetRequiredService<AuditLog>().WriteAsync(AuditActorTypes.System, "billing-sync",
                            "Kavanii sync", BillingAuditActions.KavaniiSync, "GET /service/v1/practices",
                            AuditStatus.Success,
                            $"Checked {result.Seen} practices: {result.Created} new, {result.Renamed} renamed, " +
                            $"{result.Removed} removed (deleted in Kavanii), {result.Restored} back again.");
                });
            }

            if (clock.GetUtcNow() >= nextActivity)
            {
                nextActivity = clock.GetUtcNow() + TimeSpan.FromHours(1);
                await RunSafely(stoppingToken, sp =>
                    sp.GetRequiredService<global::Kavanii.BackOffice.Api.Trials.TrialActivitySync>().RunAsync(stoppingToken));
            }

            // Status changes that only time makes (trial ended, grace over ...): hourly.
            if (clock.GetUtcNow() >= nextLifecycle)
            {
                nextLifecycle = clock.GetUtcNow() + TimeSpan.FromHours(1);
                await RunSafely(stoppingToken, async sp =>
                {
                    var result = await sp.GetRequiredService<SubscriptionLifecycleJob>().RunAsync(stoppingToken);
                    if (result.Changes.Count > 0)
                        await sp.GetRequiredService<AuditLog>().WriteAsync(AuditActorTypes.System, "billing-lifecycle",
                            "Status check", BillingAuditActions.Lifecycle, "Billing accounts", AuditStatus.Success,
                            $"Checked {result.Checked} accounts: {result.Changes.Count} changed status.");
                });
            }

            // The policy goes to Kavanii when it changed (retried every 15 minutes) and once a day.
            if (clock.GetUtcNow() >= nextPolicy)
            {
                nextPolicy = clock.GetUtcNow() + TimeSpan.FromMinutes(5);
                await RunSafely(stoppingToken, sp => sp.GetRequiredService<SubscriptionPolicyService>().PushIfDueAsync(stoppingToken));
            }

            // Daily check against Stripe. Records differences only.
            if (clock.GetUtcNow() >= nextReconcile)
            {
                nextReconcile = clock.GetUtcNow() + TimeSpan.FromHours(24);
                await RunSafely(stoppingToken, async sp =>
                {
                    if (!sp.GetRequiredService<IStripeGateway>().IsConfigured) return;
                    var result = await sp.GetRequiredService<StripeReconciliation>().RunAsync(stoppingToken);
                    await sp.GetRequiredService<AuditLog>().WriteAsync(AuditActorTypes.System, "billing-reconcile",
                        "Stripe check", BillingAuditActions.Reconcile, "Stripe", AuditStatus.Success,
                        $"Checked {result.Checked} accounts: {result.Mismatches} differences ({result.New} new, {result.Closed} cleared, {result.Failed} not read).");
                });
            }

            // Daily reminders for unpaid invoices (D17). Each step is sent once per invoice.
            if (clock.GetUtcNow() >= nextReminders)
            {
                nextReminders = clock.GetUtcNow() + TimeSpan.FromHours(24);
                await RunSafely(stoppingToken, async sp =>
                {
                    var result = await sp.GetRequiredService<BillingReminderService>().RunAsync(stoppingToken);
                    if (result.Checked > 0)
                        await sp.GetRequiredService<AuditLog>().WriteAsync(AuditActorTypes.System, "billing-reminders",
                            BillingReminderService.JobName, MoneyAuditActions.Reminder, "Unpaid invoices", AuditStatus.Success,
                            $"Checked {result.Checked} unpaid invoices: {result.Sent} reminders sent, {result.Failed} failed, {result.Skipped} skipped.");
                });
            }

            // Scheduled price moves (D16): hourly.
            if (clock.GetUtcNow() >= nextPriceMoves)
            {
                nextPriceMoves = clock.GetUtcNow() + TimeSpan.FromHours(1);
                await RunSafely(stoppingToken, sp => sp.GetRequiredService<global::Kavanii.BackOffice.Api.Pricing.PriceMoveJob>().RunAsync(stoppingToken));
            }

            // Billing notices (D17): which are due, hourly; sending and retries, every tick.
            if (clock.GetUtcNow() >= nextNotices)
            {
                nextNotices = clock.GetUtcNow() + TimeSpan.FromHours(1);
                await RunSafely(stoppingToken, sp => sp.GetRequiredService<global::Kavanii.BackOffice.Api.Notices.NoticeEngine>().ScanAsync(stoppingToken));
            }
            await RunSafely(stoppingToken, sp => sp.GetRequiredService<global::Kavanii.BackOffice.Api.Notices.NoticeService>().DeliverDueAsync(stoppingToken));

            // The audit log's tamper check: seal any rows missed, every tick; walk the whole chain daily (alerts admins if broken).
            await RunSafely(stoppingToken, sp => AuditChain.SealPendingAsync(sp.GetRequiredService<BackOfficeDbContext>(),
                clock.GetUtcNow().UtcDateTime, logger, stoppingToken));
            if (clock.GetUtcNow() >= nextChainCheck)
            {
                nextChainCheck = clock.GetUtcNow() + TimeSpan.FromHours(24);
                await RunSafely(stoppingToken, sp => sp.GetRequiredService<AuditChain>().VerifyAsync(alert: true, stoppingToken));
            }

            // The referral program: each referral moved along from billing status, rewards onto invoices. Daily.
            if (clock.GetUtcNow() >= nextReferrals)
            {
                nextReferrals = clock.GetUtcNow() + TimeSpan.FromHours(24);
                await RunSafely(stoppingToken, async sp =>
                {
                    var result = await sp.GetRequiredService<global::Kavanii.BackOffice.Api.Referrals.ReferralService>().RunAsync(stoppingToken);
                    if (result.Moved > 0 || result.Applied > 0)
                        await sp.GetRequiredService<AuditLog>().WriteAsync(AuditActorTypes.System, "referrals", "Referral program",
                            global::Kavanii.BackOffice.Api.Referrals.ReferralAuditActions.Run, "Referral program", AuditStatus.Success,
                            $"Checked {result.Checked} open referrals: {result.Moved} moved, {result.Rewarded} rewarded, " +
                            $"{result.NeedsReview} need review, {result.Lapsed} lapsed; {result.Applied} discounts put on invoices.");
                });
            }

            // Usage from Kavanii (the last few days again, as AI holds settle late): daily by default.
            if (clock.GetUtcNow() >= nextUsage)
            {
                nextUsage = clock.GetUtcNow() + usageEvery;
                await RunSafely(stoppingToken, async sp =>
                {
                    if (!sp.GetRequiredService<KavaniiServiceClient>().IsConfigured) return;
                    var result = await sp.GetRequiredService<UsagePullService>().PullRecentAsync(stoppingToken);
                    await sp.GetRequiredService<AuditLog>().WriteAsync(AuditActorTypes.System, "billing-usage",
                        "Usage pull", UsageStaffEndpoints.AuditPull, "GET /service/v1/usage", AuditStatus.Success,
                        $"Pulled {result.Rows} days for {result.Practices} practices.");
                });
            }

            // Credit notices at 50/75/90/100% (D17): hourly by default.
            if (clock.GetUtcNow() >= nextCreditNotices)
            {
                nextCreditNotices = clock.GetUtcNow() + noticesEvery;
                await RunSafely(stoppingToken, async sp =>
                {
                    var result = await sp.GetRequiredService<CreditNoticeJob>().RunAsync(stoppingToken);
                    if (result.Sent > 0 || result.Failed > 0)
                        await sp.GetRequiredService<AuditLog>().WriteAsync(AuditActorTypes.System, "billing-credit-notices",
                            "Credit notices", UsageStaffEndpoints.AuditNotices, "POST /service/v1/practices/{id}/notices",
                            result.Failed > 0 ? AuditStatus.Failure : AuditStatus.Success,
                            $"Checked {result.Checked} balances: {result.Sent} sent, {result.Failed} not sent.");
                });
            }

            await RunSafely(stoppingToken, sp => sp.GetRequiredService<KavaniiOutboxSender>().SendDueAsync(stoppingToken));
            // Website trial sign-ups waiting for Kavanii, and the day 2 and day 5 confirmation reminders (contract 11).
            await RunSafely(stoppingToken, sp =>
                sp.GetRequiredService<global::Kavanii.BackOffice.Api.Trials.WebsiteSignupSender>().RunAsync(stoppingToken));
            // Likely-to-convert trials get a sales task (once each).
            await RunSafely(stoppingToken, sp => global::Kavanii.BackOffice.Api.Trials.TrialTasks.RunAsync(
                sp.GetRequiredService<BackOfficeDbContext>(), clock, stoppingToken));

            try { await pacer.WaitAsync(outboxEvery, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RunSafely(CancellationToken ct, Func<IServiceProvider, Task> work)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await work(scope.ServiceProvider);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            // A failed run is retried on the next tick; never let it stop the loop.
            logger.LogWarning(e, "A billing background job failed; it will run again.");
        }
    }
}

public static class BillingAuditActions
{
    public const string KavaniiSync = "billing.kavanii-sync";
    public const string KavaniiRefresh = "billing.kavanii-refresh";
    /// <summary>A practice deleted in Kavanii, hidden by the sync; or one that came back.</summary>
    public const string PracticeRemoved = "billing.practice-removed";
    public const string PracticeRestored = "billing.practice-restored";
    public const string Webhook = "billing.stripe-webhook";
    public const string ExtendTrial = "billing.extend-trial";
    /// <summary>A trial end set by the Kavanii sync (defect 84).</summary>
    public const string TrialEnd = "billing.trial-end";
    public const string LegacyPrice = "billing.legacy-price";
    public const string CancelAtPeriodEnd = "billing.cancel-at-period-end";
    public const string Resume = "billing.resume";
    public const string CheckoutLink = "billing.checkout-link";
    public const string PlanUpdate = "billing.plan-update";
    public const string PlanSync = "billing.plan-sync";
    public const string ZohoMove = "billing.zoho-move";
    public const string Policy = "billing.policy";
    public const string PolicyPush = "billing.policy-push";
    public const string TrialCredits = "billing.trial-credits";
    public const string BillingDetails = "billing.details";
    public const string Reconcile = "billing.reconcile";
    public const string MismatchResolve = "billing.mismatch-resolve";
    public const string Lifecycle = "billing.lifecycle";
}
