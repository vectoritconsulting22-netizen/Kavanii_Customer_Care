using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Retention;

/// <summary>
/// Where the reason for a scheduled cancellation comes from. Phase 4 records reasons with the codes in
/// <see cref="CancellationReasons"/>; it can register its own source, and the Retention page uses it unchanged.
/// </summary>
public interface ICancellationReasonSource
{
    /// <summary>The latest reason code for each account that has one.</summary>
    Task<IReadOnlyDictionary<Guid, string>> LatestAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken ct);
}

/// <summary>
/// Reads a reason code from the subscription history: the reason recorded when the account moved to
/// cancellation_scheduled or cancelled, when it holds one of the codes (or its words, such as "too expensive").
/// </summary>
public sealed class HistoryCancellationReasonSource(BackOfficeDbContext db) : ICancellationReasonSource
{
    public async Task<IReadOnlyDictionary<Guid, string>> LatestAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken ct)
    {
        if (accountIds.Count == 0) return new Dictionary<Guid, string>();
        var rows = await db.SubscriptionChanges.AsNoTracking()
            .Where(c => accountIds.Contains(c.AccountId) && c.Field == SubscriptionChangeFields.Status &&
                        (c.NewValue == BillingStatuses.CancellationScheduled || c.NewValue == BillingStatuses.Cancelled) &&
                        c.Reason != null)
            .Select(c => new { c.AccountId, c.Reason, c.ChangedUtc, c.Id })
            .ToListAsync(ct);
        var result = new Dictionary<Guid, string>();
        foreach (var r in rows.OrderBy(r => r.ChangedUtc).ThenBy(r => r.Id))
            if (Parse(r.Reason) is { } code) result[r.AccountId] = code;
        return result;
    }

    /// <summary>A reason code found in free text: the code itself or its plain words.</summary>
    public static string? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.ToLowerInvariant().Replace('-', '_');
        foreach (var code in CancellationReasons.All)
            if (t.Contains(code) || t.Contains(code.Replace('_', ' '))) return code;
        foreach (var (code, label) in CancellationReasons.Labels)
            if (code != CancellationReasons.Other && t.Contains(label.ToLowerInvariant())) return code;
        return null;
    }
}

/// <summary>
/// The reason the owner picked when they cancelled (Phase 4 <see cref="Billing.CancellationRecord"/>, not withdrawn), and for
/// accounts without one, the reason in the subscription history. The codes are the same in both.
/// </summary>
public sealed class CancellationRecordReasonSource(BackOfficeDbContext db, HistoryCancellationReasonSource history)
    : ICancellationReasonSource
{
    public async Task<IReadOnlyDictionary<Guid, string>> LatestAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken ct)
    {
        if (accountIds.Count == 0) return new Dictionary<Guid, string>();
        var result = new Dictionary<Guid, string>(await history.LatestAsync(accountIds, ct));
        var records = await db.Set<Billing.CancellationRecord>().AsNoTracking()
            .Where(r => accountIds.Contains(r.AccountId) && r.WithdrawnUtc == null)
            .Select(r => new { r.AccountId, r.Reason, r.RequestedUtc, r.Id })
            .ToListAsync(ct);
        foreach (var r in records.OrderBy(r => r.RequestedUtc).ThenBy(r => r.Id))
            if (CancellationReasons.All.Contains(r.Reason)) result[r.AccountId] = r.Reason;
        return result;
    }
}

public sealed record RetentionRunResult(int Scored, int HighRisk, int SomeRisk, int UsageRead, int UsageFailed,
    string? UsageNote);

/// <summary>Works out every paying customer's churn-risk score and keeps it (<see cref="RetentionSignal"/>).</summary>
public sealed class RetentionSignalService(BackOfficeDbContext db, ICancellationReasonSource reasons,
    KavaniiServiceClient kavanii, IConfiguration configuration, TimeProvider clock,
    ILogger<RetentionSignalService> logger)
{
    public const string UsageChecksKey = "Retention:UsageChecksPerRun";
    public const int DefaultUsageChecks = 300;
    public static readonly TimeSpan FreshFor = TimeSpan.FromHours(6);

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Recomputes when the scores are older than <see cref="FreshFor"/> (without calling Kavanii).</summary>
    public async Task EnsureFreshAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var newest = await db.Set<RetentionSignal>().AsNoTracking().MaxAsync(s => (DateTime?)s.ComputedUtc, ct);
        var paying = await db.BillingAccounts.AsNoTracking().AnyAsync(a => BillingStatuses.PayingStatuses.Contains(a.Status), ct);
        if (newest is { } n && now - n < FreshFor) return;
        if (newest is null && !paying) return;
        await RunAsync(readUsage: false, ct);
    }

    /// <summary>
    /// Scores every paying account. With <paramref name="readUsage"/> (the nightly job and "Check now"), also reads each
    /// practice's usage from Kavanii (up to <c>Retention:UsageChecksPerRun</c>), so a drop shows next time.
    /// </summary>
    public async Task<RetentionRunResult> RunAsync(bool readUsage, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try { return await RunLockedAsync(readUsage, ct); }
        finally { Gate.Release(); }
    }

    private async Task<RetentionRunResult> RunLockedAsync(bool readUsage, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var accounts = await db.BillingAccounts.AsNoTracking()
            .Where(a => BillingStatuses.PayingStatuses.Contains(a.Status)).ToListAsync(ct);
        var ids = accounts.Select(a => a.Id).ToList();
        var practiceIds = accounts.Select(a => a.PracticeId).ToList();
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);

        var yearAgo = now.AddDays(-365);
        var history = (await db.SubscriptionChanges.AsNoTracking()
                .Where(c => ids.Contains(c.AccountId) && c.ChangedUtc >= yearAgo).ToListAsync(ct))
            .ToLookup(c => c.AccountId);
        var since90 = now.AddDays(-90);
        var tickets = (await db.SupportTickets.AsNoTracking()
                .Where(t => t.PracticeId != null && practiceIds.Contains(t.PracticeId.Value) && t.CreatedUtc >= since90 &&
                            t.Status != TicketStatuses.Duplicate && t.Status != TicketStatuses.Junk)
                .Select(t => new { PracticeId = t.PracticeId!.Value, t.Severity }).ToListAsync(ct))
            .ToLookup(t => t.PracticeId);
        var reasonCodes = await reasons.LatestAsync(ids, ct);
        var existing = await db.Set<RetentionSignal>().ToDictionaryAsync(s => s.AccountId, ct);
        var keepFrom = now.AddDays(-RetentionRules.UsageKeepDays);
        await db.Set<RetentionUsageReading>().Where(r => r.Utc < keepFrom).ExecuteDeleteAsync(ct);
        var readings = (await db.Set<RetentionUsageReading>().AsNoTracking()
            .Where(r => ids.Contains(r.AccountId)).ToListAsync(ct)).ToLookup(r => r.AccountId);

        var maxUsage = Math.Clamp(configuration.GetValue(UsageChecksKey, DefaultUsageChecks), 0, 5000);
        var canRead = readUsage && kavanii.IsConfigured && maxUsage > 0;
        int usageRead = 0, usageFailed = 0, high = 0, some = 0;

        foreach (var a in accounts.OrderBy(a => existing.GetValueOrDefault(a.Id)?.UsageUtc ?? DateTime.MinValue))
        {
            if (!existing.TryGetValue(a.Id, out var row))
            {
                row = new RetentionSignal { AccountId = a.Id };
                db.Set<RetentionSignal>().Add(row);
            }
            else row.PreviousScore = row.Score;

            if (canRead && usageRead + usageFailed < maxUsage)
            {
                try
                {
                    var summary = await kavanii.GetPracticeSummaryAsync(a.PracticeId, ct);
                    if (summary is not null)
                    {
                        row.SmsLast30Days = summary.SmsSentLast30Days;
                        row.ActiveStaff = summary.ActiveStaff;
                        row.UsageUtc = now;
                        db.Set<RetentionUsageReading>().Add(new RetentionUsageReading
                        {
                            AccountId = a.Id, SmsLast30Days = summary.SmsSentLast30Days, ActiveStaff = summary.ActiveStaff,
                            Utc = now,
                        });
                    }
                    usageRead++;
                }
                catch (Exception e) when (e is KavaniiServiceException or HttpRequestException or TaskCanceledException)
                {
                    usageFailed++;
                    logger.LogInformation("Couldn't read usage for practice {Practice}: {Error}", a.PracticeId, e.Message);
                }
            }

            // The baseline: the newest reading at least a month before the latest one.
            var baseline = row.UsageUtc is { } latest
                ? readings[a.Id].Where(r => r.Utc <= latest.AddDays(-RetentionRules.UsageCompareDays))
                    .OrderByDescending(r => r.Utc).FirstOrDefault()
                : null;
            row.PreviousSmsLast30Days = baseline?.SmsLast30Days;
            row.PreviousActiveStaff = baseline?.ActiveStaff;
            row.PreviousUsageUtc = baseline?.Utc;

            var changes = history[a.Id].ToList();
            var mine = tickets[a.PracticeId].ToList();
            var usageComparable = baseline is not null;
            var inputs = new RetentionInputs(
                a.Status, a.CancelAtPeriodEnd, a.CurrentPeriodEndUtc, a.GraceEndsUtc, reasonCodes.GetValueOrDefault(a.Id),
                changes.Count(c => c.Field == SubscriptionChangeFields.Status && c.NewValue == BillingStatuses.PastDue &&
                                   c.ChangedUtc >= now.AddDays(-180)),
                changes.Any(c => c.Field == SubscriptionChangeFields.Status &&
                                 c.NewValue is BillingStatuses.GracePeriod or BillingStatuses.Suspended),
                changes.Any(c => c.Field == SubscriptionChangeFields.Plan && c.ChangedUtc >= since90 &&
                                 IsDowngrade(c.OldValue, c.NewValue, plans)),
                usageComparable ? row.SmsLast30Days : null, usageComparable ? row.PreviousSmsLast30Days : null,
                usageComparable ? row.ActiveStaff : null, usageComparable ? row.PreviousActiveStaff : null,
                mine.Count, mine.Count(t => t.Severity is TicketSeverities.S1 or TicketSeverities.S2),
                // Last used only counts when Kavanii's activity sync read it lately (today it covers trials only),
                // so a customer's last trial-day activity isn't mistaken for going quiet.
                a.ActivitySyncedUtc is { } synced && now - synced <= TimeSpan.FromDays(7) ? a.LastActiveUtc : null,
                a.LegacyPriceUntilUtc);
            var score = RetentionRules.Score(inputs, now);

            row.Score = score.Score;
            row.Band = score.Band;
            row.Reasons = RetentionRules.EncodeReasons(score.Reasons);
            row.Actions = RetentionRules.Cut(string.Join("\n", score.Actions), 2000);
            row.SuggestedOffer = score.SuggestedOffer;
            row.CancellationReason = inputs.CancellationReason;
            row.MrrCents = a.PlanCode is not null && plans.TryGetValue(a.PlanCode, out var plan)
                ? BillingMath.RoundCents(BillingMath.MrrCents(a, plan, now)) : 0;
            row.ComputedUtc = now;
            if (score.Band == RetentionBands.High) high++;
            else if (score.Band == RetentionBands.Medium) some++;
        }

        var paying = ids.ToHashSet();
        db.Set<RetentionSignal>().RemoveRange(existing.Values.Where(s => !paying.Contains(s.AccountId)));
        await db.SaveChangesAsync(ct);

        string? note = readUsage && !kavanii.IsConfigured
            ? "Usage wasn't checked: the Kavanii connection isn't set up."
            : usageFailed > 0 ? $"Usage couldn't be read for {usageFailed} practices; it will be tried again." : null;
        return new RetentionRunResult(accounts.Count, high, some, usageRead, usageFailed, note);
    }

    /// <summary>A move to a plan with a lower monthly price.</summary>
    public static bool IsDowngrade(string? from, string? to, IReadOnlyDictionary<string, Plan> plans) =>
        from is not null && to is not null && plans.TryGetValue(from, out var a) && plans.TryGetValue(to, out var b) &&
        b.MonthlyExGstCents < a.MonthlyExGstCents;
}
