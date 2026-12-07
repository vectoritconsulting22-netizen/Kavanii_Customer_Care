using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>Sydney calendar dates: Kavanii's usage feed and the margin months use them.</summary>
public static class SydneyDates
{
    public static readonly TimeZoneInfo Zone = Support.SupportHours.FindZone("Australia/Sydney") ?? TimeZoneInfo.Utc;

    public static DateOnly Today(TimeProvider clock) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Zone).DateTime);

    /// <summary>The first moment after <paramref name="day"/> ends in Sydney, as UTC.</summary>
    public static DateTime EndUtc(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), Zone);

    public static (DateOnly From, DateOnly To) Month(int year, int month) =>
        (new DateOnly(year, month, 1), new DateOnly(year, month, 1).AddMonths(1).AddDays(-1));
}

// ---------------------------------------------------------------- Usage pull

public sealed record UsagePullResult(DateOnly From, DateOnly To, int Practices, int Rows, int Removed);

/// <summary>The last usage pull, kept in <see cref="BillingSetting"/> so staff can see it.</summary>
public sealed record UsagePullOutcome(DateTime AtUtc, bool Ok, DateOnly From, DateOnly To, int Practices, int Rows, string? Error);

/// <summary>
/// Pulls Kavanii's usage feed (contract 10.2) into <see cref="PracticeUsageDay"/>: one row per practice and day, replaced on
/// every pull, so pulling the same days again changes nothing. Recent days are pulled again each day because AI holds
/// settle after the day they started.
/// </summary>
public sealed class UsagePullService(BackOfficeDbContext db, KavaniiServiceClient kavanii, TimeProvider clock,
    ILogger<UsagePullService> logger)
{
    /// <summary>The daily pull covers today and the three days before it.</summary>
    public const int RecentDays = 3;
    public const int WindowDays = 31;
    public const int MaxDays = 400;
    public const int PageSize = 200;
    public const int MaxPages = 1000;
    public const string LastPullKey = "Usage:LastPull";

    private static readonly SemaphoreSlim Running = new(1, 1);

    public Task<UsagePullResult> PullRecentAsync(CancellationToken ct)
    {
        var today = SydneyDates.Today(clock);
        return PullAsync(today.AddDays(-RecentDays), today, ct);
    }

    public async Task<UsagePullResult> PullAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from) throw new ArgumentException("The end date is before the start date.");
        if (to.DayNumber - from.DayNumber + 1 > MaxDays) throw new ArgumentException($"Pull at most {MaxDays} days at a time.");
        if (!kavanii.IsConfigured) throw new KavaniiServiceException("The Kavanii connection isn't set up yet.");

        await Running.WaitAsync(ct);
        try
        {
            int rows = 0, removed = 0;
            var practices = new HashSet<Guid>();
            try
            {
                for (var start = from; start <= to; start = start.AddDays(WindowDays))
                {
                    var end = start.AddDays(WindowDays - 1) > to ? to : start.AddDays(WindowDays - 1);
                    var (r, rem, seen) = await PullWindowAsync(start, end, ct);
                    rows += r;
                    removed += rem;
                    practices.UnionWith(seen);
                }
            }
            catch (Exception e) when (e is KavaniiServiceException or HttpRequestException or JsonException)
            {
                await RecordAsync(new UsagePullOutcome(clock.GetUtcNow().UtcDateTime, false, from, to, practices.Count, rows,
                    Cut(e.Message, 200)), ct);
                throw;
            }
            await RecordAsync(new UsagePullOutcome(clock.GetUtcNow().UtcDateTime, true, from, to, practices.Count, rows, null), ct);
            return new UsagePullResult(from, to, practices.Count, rows, removed);
        }
        finally
        {
            Running.Release();
        }
    }

    private async Task<(int Rows, int Removed, HashSet<Guid> Seen)> PullWindowAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var seen = new HashSet<Guid>();
        var rows = 0;
        for (var page = 1; page <= MaxPages; page++)
        {
            var result = await kavanii.GetUsageAsync(from, to, page, PageSize, ct);
            var practices = (result.Practices ?? []).Where(p => p.PracticeId != Guid.Empty).DistinctBy(p => p.PracticeId).ToList();
            if (practices.Count == 0) break;
            rows += await UpsertAsync(practices.Select(p => (p.PracticeId, (IReadOnlyList<KavaniiUsageDay>)(p.Days ?? []))), from, to, ct);
            seen.UnionWith(practices.Select(p => p.PracticeId));
            if (result.PageSize <= 0 || page * result.PageSize >= result.Total) break;
        }

        // Kavanii lists only practices with activity: any other practice's rows in the window are out of date.
        var seenIds = seen.ToList();
        var removed = await db.PracticeUsageDays
            .Where(r => r.Date >= from && r.Date <= to && !seenIds.Contains(r.PracticeId))
            .ExecuteDeleteAsync(ct);
        return (rows, removed, seen);
    }

    /// <summary>Refreshes one practice from the per-practice feed (contract 10.1). Null when Kavanii doesn't know it.</summary>
    public async Task<int?> PullPracticeAsync(Guid practiceId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from || to.DayNumber - from.DayNumber + 1 > MaxDays) throw new ArgumentException("That date range isn't valid.");
        var usage = await kavanii.GetPracticeUsageAsync(practiceId, from, to, ct);
        if (usage is null) return null;
        return await UpsertAsync([(practiceId, usage.Days ?? [])], from, to, ct);
    }

    private async Task<int> UpsertAsync(IEnumerable<(Guid PracticeId, IReadOnlyList<KavaniiUsageDay> Days)> practices,
        DateOnly from, DateOnly to, CancellationToken ct)
    {
        var list = practices.ToList();
        var ids = list.Select(p => p.PracticeId).ToList();
        var existing = await db.PracticeUsageDays
            .Where(r => ids.Contains(r.PracticeId) && r.Date >= from && r.Date <= to)
            .ToDictionaryAsync(r => (r.PracticeId, r.Date), ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var count = 0;
        foreach (var (practiceId, days) in list)
        {
            foreach (var day in days)
            {
                if (day.Date is not { } date || date < from || date > to) continue;
                if (!existing.TryGetValue((practiceId, date), out var row))
                {
                    row = new PracticeUsageDay { PracticeId = practiceId, Date = date };
                    db.PracticeUsageDays.Add(row);
                    existing[(practiceId, date)] = row;
                }
                Apply(row, day);
                row.PulledUtc = now;
                count++;
            }
        }
        await db.SaveChangesAsync(ct);
        return count;
    }

    /// <summary>Copies one day of the feed onto a row. Missing parts count as zero.</summary>
    public static void Apply(PracticeUsageDay row, KavaniiUsageDay d)
    {
        row.SmsSent = Math.Max(0, d.SmsSent);
        row.PhoneMinutes = Math.Max(0, d.PhoneMinutes);
        row.VideoMinutes = Math.Max(0, d.VideoMinutes);
        var sms = d.Sms ?? new KavaniiCreditDay(0, 0, 0, 0, 0, 0, row.SmsClosingBalance);
        row.SmsUsed = sms.Used;
        row.SmsPurchased = sms.Purchased;
        row.SmsAutoTopUp = sms.AutoTopUp;
        row.SmsPromotion = sms.Promotion;
        row.SmsAdjustment = sms.Adjustment;
        row.SmsRefunded = sms.Refunded;
        row.SmsClosingBalance = sms.ClosingBalance;
        var ai = d.Ai ?? new KavaniiCreditDay(0, 0, 0, 0, 0, 0, row.AiClosingBalance);
        row.AiUsed = ai.Used;
        row.AiPurchased = ai.Purchased;
        row.AiAutoTopUp = ai.AutoTopUp;
        row.AiPromotion = ai.Promotion;
        row.AiAdjustment = ai.Adjustment;
        row.AiRefunded = ai.Refunded;
        row.AiClosingBalance = ai.ClosingBalance;
        var f = d.AiByFeature ?? new KavaniiAiByFeature(0, 0, 0, 0, 0, 0);
        row.AiNotes = f.Notes;
        row.AiDictation = f.Dictation;
        row.AiReceptionist = f.Receptionist;
        row.AiTelehealthVideo = f.TelehealthVideo;
        row.AiCopilot = f.Copilot;
        row.AiOther = f.Other;
        var m = d.Money ?? new KavaniiUsageMoney(0, 0, 0, 0, 0);
        row.Purchases = m.Purchases;
        row.PurchaseSubtotalCents = m.SubtotalCents;
        row.PurchaseGstCents = m.GstCents;
        row.PurchaseTotalCents = m.TotalCents;
        row.PurchaseRefundedCents = m.RefundedCents;
    }

    private async Task RecordAsync(UsagePullOutcome outcome, CancellationToken ct)
    {
        try
        {
            var value = JsonSerializer.Serialize(outcome, JsonSerializerOptions.Web);
            var row = await db.BillingSettings.FirstOrDefaultAsync(s => s.Key == LastPullKey, ct);
            if (row is null) db.BillingSettings.Add(row = new BillingSetting { Key = LastPullKey });
            row.Value = value.Length <= 500 ? value : value[..500];
            row.UpdatedUtc = outcome.AtUtc;
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e)
        {
            logger.LogWarning(e, "Couldn't record the usage pull outcome.");
        }
    }

    public static async Task<UsagePullOutcome?> LastAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var value = await db.BillingSettings.AsNoTracking().Where(s => s.Key == LastPullKey).Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(value)) return null;
        try { return JsonSerializer.Deserialize<UsagePullOutcome>(value, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}

// ---------------------------------------------------------------- Usage totals

public sealed record CreditTotals(long Used, long Purchased, long AutoTopUp, long Promotion, long Adjustment, long Refunded,
    long? ClosingBalance);

public sealed record AiFeatureTotals(long Notes, long Dictation, long Receptionist, long TelehealthVideo, long Copilot, long Other);

public sealed record MoneyTotals(int Purchases, long SubtotalCents, long GstCents, long TotalCents, long RefundedCents);

/// <summary>Usage added up over some days. Phone and video minutes are kept apart from AI credits (D4).</summary>
public sealed record UsageTotals(DateOnly From, DateOnly To, int DaysWithData, int SmsSent, decimal PhoneMinutes,
    decimal VideoMinutes, CreditTotals Sms, CreditTotals Ai, AiFeatureTotals AiByFeature, MoneyTotals Money)
{
    public static UsageTotals Of(DateOnly from, DateOnly to, IReadOnlyCollection<PracticeUsageDay> rows)
    {
        var last = rows.OrderBy(r => r.Date).LastOrDefault();
        return new UsageTotals(from, to, rows.Count, rows.Sum(r => r.SmsSent), rows.Sum(r => r.PhoneMinutes),
            rows.Sum(r => r.VideoMinutes),
            new CreditTotals(rows.Sum(r => r.SmsUsed), rows.Sum(r => r.SmsPurchased), rows.Sum(r => r.SmsAutoTopUp),
                rows.Sum(r => r.SmsPromotion), rows.Sum(r => r.SmsAdjustment), rows.Sum(r => r.SmsRefunded), last?.SmsClosingBalance),
            new CreditTotals(rows.Sum(r => r.AiUsed), rows.Sum(r => r.AiPurchased), rows.Sum(r => r.AiAutoTopUp),
                rows.Sum(r => r.AiPromotion), rows.Sum(r => r.AiAdjustment), rows.Sum(r => r.AiRefunded), last?.AiClosingBalance),
            new AiFeatureTotals(rows.Sum(r => r.AiNotes), rows.Sum(r => r.AiDictation), rows.Sum(r => r.AiReceptionist),
                rows.Sum(r => r.AiTelehealthVideo), rows.Sum(r => r.AiCopilot), rows.Sum(r => r.AiOther)),
            new MoneyTotals(rows.Sum(r => r.Purchases), rows.Sum(r => r.PurchaseSubtotalCents), rows.Sum(r => r.PurchaseGstCents),
                rows.Sum(r => r.PurchaseTotalCents), rows.Sum(r => r.PurchaseRefundedCents)));
    }
}

// ---------------------------------------------------------------- Credit notices

public sealed record CreditNoticeRunResult(int Checked, int Sent, int Failed, int Covered);

/// <summary>What a credit notice says. The Back Office owns the wording (D17).</summary>
public sealed record CreditNoticeWording(string Kind, string Severity, string Title, string Message, IReadOnlyList<string> Channels);

/// <summary>
/// Credit notices at 50, 75, 90 and 100% (D17). Reads every wallet's balance and cycle from Kavanii (contract 10.3), works
/// out how much of the credits the practice had after its last top-up are used, and sends only the highest threshold newly
/// passed (lower ones passed at the same time are marked covered and never sent that cycle). 100% means the balance reached
/// zero: critical, so it may go by SMS too. A failed send is tried again on the next run with the same notice id.
/// </summary>
public sealed class CreditNoticeJob(BackOfficeDbContext db, KavaniiServiceClient kavanii, TimeProvider clock,
    ILogger<CreditNoticeJob> logger)
{
    public static readonly int[] Thresholds = [50, 75, 90, 100];
    public const int MaxAttempts = 24;
    public const int PageSize = 500;
    public const int MaxPages = 200;
    public const string Link = "/credits";

    private static readonly SemaphoreSlim Running = new(1, 1);

    /// <summary>The thresholds passed: used share of the cycle's starting balance; 100 only when the balance is 0 or less.</summary>
    public static int[] Crossed(long cycleStartBalance, long balance)
    {
        if (cycleStartBalance <= 0) return [];
        var usedPercent = (decimal)(cycleStartBalance - balance) * 100m / cycleStartBalance;
        return Thresholds.Where(t => t == 100 ? balance <= 0 : usedPercent >= t).ToArray();
    }

    /// <summary>Same practice, credit type, cycle and threshold give the same id (at most 80 characters).</summary>
    public static string NoticeIdFor(Guid practiceId, string creditType, string cycleReference, int threshold)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{practiceId:N}|{creditType}|{cycleReference}|{threshold}")))
            .ToLowerInvariant()[..32];
        return $"credits-{creditType}-{threshold}-{hash}";
    }

    public static CreditNoticeWording Wording(string creditType, int threshold, long balance)
    {
        var ai = creditType == "ai";
        var name = ai ? "AI credits" : "SMS credits";
        var left = $"{Math.Max(0, balance):N0} left.";
        var keepGoing = ai ? "so AI features keep working" : "so texts to patients keep sending";
        var email = new[] { "bell", "email" };
        return threshold switch
        {
            100 => new CreditNoticeWording("credits.empty", "critical", $"You've run out of {name}",
                (ai
                    ? "Your practice has no AI credits left. AI features won't start until you buy more. Telehealth calls already running are not cut off."
                    : "Your practice has no SMS credits left. Texts to patients won't send until you buy more.")
                + " Go to Settings, Credits to buy more or turn on automatic top-up.",
                ["bell", "email", "sms"]),
            90 => new CreditNoticeWording("credits.low", "warning", $"Your {name} are nearly gone",
                $"Your practice has used 90% of the {name} it had after its last top-up. {left} Buy more soon {keepGoing}, or turn on automatic top-up in Settings, Credits.",
                email),
            _ => new CreditNoticeWording("credits.used", "info",
                threshold == 50 ? $"You've used half your {name}" : $"You've used {threshold}% of your {name}",
                $"Your practice has used {(threshold == 50 ? "half" : threshold + "%")} of the {name} it had after its last top-up. {left} You can buy more in Settings, Credits.",
                email),
        };
    }

    public async Task<CreditNoticeRunResult> RunAsync(CancellationToken ct)
    {
        if (!kavanii.IsConfigured) return new CreditNoticeRunResult(0, 0, 0, 0);
        await Running.WaitAsync(ct);
        try
        {
            int checkedCount = 0, sent = 0, failed = 0, covered = 0;
            for (var page = 1; page <= MaxPages; page++)
            {
                var result = await kavanii.GetCreditBalancesAsync(page, PageSize, ct);
                var items = (result.Items ?? [])
                    .Where(i => i.PracticeId != Guid.Empty && i.CreditType is "sms" or "ai" && !string.IsNullOrWhiteSpace(i.CycleReference))
                    .ToList();
                if (items.Count > 0)
                {
                    var ids = items.Select(i => i.PracticeId).Distinct().ToList();
                    var ended = await db.BillingAccounts.AsNoTracking()
                        .Where(a => ids.Contains(a.PracticeId) && BillingStatuses.EndedStatuses.Contains(a.Status))
                        .Select(a => a.PracticeId).ToListAsync(ct);
                    var notices = await db.CreditNotices.Where(n => ids.Contains(n.PracticeId)).ToListAsync(ct);
                    foreach (var item in items)
                    {
                        checkedCount++;
                        // No notices for a practice whose subscription has ended (cancelled, suspended, trial expired).
                        if (ended.Contains(item.PracticeId)) continue;
                        var (s, f, c) = await HandleAsync(item, notices, ct);
                        sent += s;
                        failed += f;
                        covered += c;
                    }
                }
                if ((result.Items ?? []).Count == 0 || result.PageSize <= 0 || page * result.PageSize >= result.Total) break;
            }
            return new CreditNoticeRunResult(checkedCount, sent, failed, covered);
        }
        finally
        {
            Running.Release();
        }
    }

    private async Task<(int Sent, int Failed, int Covered)> HandleAsync(KavaniiCreditBalance item, List<CreditNotice> all, CancellationToken ct)
    {
        var cycle = item.CycleReference!.Trim();
        if (cycle.Length > 40) cycle = cycle[..40];
        var existing = all.Where(n => n.PracticeId == item.PracticeId && n.CreditType == item.CreditType && n.CycleReference == cycle).ToList();
        var now = clock.GetUtcNow().UtcDateTime;

        var candidates = new List<CreditNotice>();
        foreach (var t in Crossed(item.CycleStartBalance, item.Balance))
        {
            if (existing.Any(n => n.Threshold == t)) continue;
            var row = new CreditNotice
            {
                PracticeId = item.PracticeId, CreditType = item.CreditType, CycleReference = cycle, Threshold = t,
                NoticeId = NoticeIdFor(item.PracticeId, item.CreditType, cycle, t), Status = CreditNoticeStatuses.Failed,
                CreatedUtc = now, UpdatedUtc = now,
            };
            db.CreditNotices.Add(row);
            all.Add(row);
            candidates.Add(row);
        }
        candidates.AddRange(existing.Where(n => n.Status is CreditNoticeStatuses.Failed or CreditNoticeStatuses.PartlySent));
        if (candidates.Count == 0) return (0, 0, 0);

        foreach (var row in candidates)
        {
            row.Balance = item.Balance;
            row.CycleStartBalance = item.CycleStartBalance;
        }

        var highestSent = existing.Where(n => n.Status == CreditNoticeStatuses.Sent).Select(n => n.Threshold).DefaultIfEmpty(0).Max();
        var top = candidates.MaxBy(n => n.Threshold)!;
        var covered = 0;
        foreach (var row in candidates.Where(n => n != top || n.Threshold <= highestSent))
        {
            row.Status = CreditNoticeStatuses.Covered;
            row.UpdatedUtc = now;
            covered++;
        }
        if (top.Status == CreditNoticeStatuses.Covered)
        {
            await db.SaveChangesAsync(ct);
            return (0, 0, covered);
        }

        var words = Wording(item.CreditType, top.Threshold, item.Balance);
        top.Attempts++;
        top.UpdatedUtc = now;
        var ok = false;
        try
        {
            var answer = await kavanii.PostNoticeAsync(item.PracticeId,
                new KavaniiNoticeRequest(top.NoticeId, words.Kind, words.Severity, words.Title, words.Message, Link, words.Channels), ct);
            var deliveries = answer.Deliveries ?? [];
            top.DeliverySummary = Cut(deliveries.Count == 0
                ? "Kavanii found no one to tell."
                : string.Join(", ", deliveries.GroupBy(d => (d.Channel, d.Status)).Select(g => $"{g.Key.Channel} {g.Key.Status} {g.Count()}")), 300);
            top.LastError = null;
            top.SentUtc ??= now;
            top.Status = deliveries.Any(d => string.Equals(d.Status, "failed", StringComparison.OrdinalIgnoreCase))
                ? CreditNoticeStatuses.PartlySent : CreditNoticeStatuses.Sent;
            ok = top.Status == CreditNoticeStatuses.Sent;
        }
        catch (Exception e) when (e is KavaniiServiceException or HttpRequestException or JsonException)
        {
            top.LastError = Cut(e.Message, 500);
            top.Status = CreditNoticeStatuses.Failed;
            logger.LogWarning("Credit notice {NoticeId} for practice {PracticeId} not sent (try {Attempts}): {Error}",
                top.NoticeId, item.PracticeId, top.Attempts, e.Message);
            // Kavanii refused the notice itself: sending it again won't help.
            if (e is KavaniiServiceException { Status: System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.NotFound })
                top.Status = CreditNoticeStatuses.GaveUp;
        }
        if (top.Status is CreditNoticeStatuses.Failed or CreditNoticeStatuses.PartlySent && top.Attempts >= MaxAttempts)
            top.Status = CreditNoticeStatuses.GaveUp;
        await db.SaveChangesAsync(ct);
        return ok ? (1, 0, covered) : (0, 1, covered);
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}

// ---------------------------------------------------------------- Costs and margin

/// <summary>Unit costs with effective dates: the cost in force on a day is the newest row dated on or before it.</summary>
public sealed class CostTable(IEnumerable<UnitCost> rows)
{
    private readonly Dictionary<string, List<UnitCost>> _byKey = rows
        .GroupBy(r => r.Key)
        .ToDictionary(g => g.Key, g => g.OrderBy(r => r.EffectiveFrom).ToList());

    public decimal At(string key, DateOnly day)
    {
        if (!_byKey.TryGetValue(key, out var list)) return 0;
        decimal value = 0;
        foreach (var r in list)
        {
            if (r.EffectiveFrom > day) break;
            value = r.Value;
        }
        return value;
    }

    /// <summary>True when the key has a cost in force at some point in the range.</summary>
    public bool Has(string key, DateOnly to) => _byKey.TryGetValue(key, out var list) && list.Any(r => r.EffectiveFrom <= to);
}

public sealed record MarginRow(Guid PracticeId, Guid? AccountId, string PracticeName, string? PlanCode, string PlanName,
    string? Status, long SubscriptionRevenueCents, long CreditRevenueCents, long RevenueCents, long SmsCostCents,
    long AiCostCents, long PhoneCostCents, long VideoCostCents, long StripeFeeCents, long CostCents, long MarginCents,
    decimal? MarginPercent, long SmsCreditsUsed, long AiCreditsUsed, decimal PhoneMinutes, decimal VideoMinutes);

public sealed record MarginPlanRow(string? PlanCode, string PlanName, int Practices, long RevenueCents, long CostCents,
    long MarginCents, decimal? MarginPercent);

public sealed record MarginTotals(int Practices, long SubscriptionRevenueCents, long CreditRevenueCents, long RevenueCents,
    long SmsCostCents, long AiCostCents, long PhoneCostCents, long VideoCostCents, long StripeFeeCents, long CostCents,
    long MarginCents, decimal? MarginPercent, long SmsCreditsUsed, long AiCreditsUsed, decimal PhoneMinutes, decimal VideoMinutes);

public sealed record MarginReport(string Month, DateOnly From, DateOnly To, MarginTotals Totals,
    IReadOnlyList<MarginPlanRow> ByPlan, IReadOnlyList<MarginRow> Practices, IReadOnlyList<string> MissingCosts,
    UsagePullOutcome? LastPull, DateTime GeneratedUtc);

/// <summary>
/// Estimated margin per practice for a month: revenue (subscription plus credit purchases) minus estimated costs.
///
/// Subscription revenue: the Back Office keeps no copy of Stripe's invoices (they're read live, one practice at a time), so
/// the month's subscription revenue is the account's monthly recurring revenue (<see cref="BillingMath.MrrCents"/>: plan
/// price ex GST, annual / 12, legacy discount applied, paying statuses only) using the status and plan the account had at the
/// end of the month (or now, for the current month), rebuilt from <see cref="SubscriptionChange"/> history. It's recognised
/// revenue, not cash: an annual payment counts a twelfth each month.
///
/// Credit revenue: purchases ex GST from the usage feed, less refunds (the feed's refunds include GST, so GST is taken off).
/// Costs: each day's usage at the cost in force that day; Stripe fees on the subscription (one charge a month, a twelfth of a
/// charge for annual plans) and on each credit purchase.
/// </summary>
public static class MarginCalculator
{
    public sealed record PracticeInput(Guid PracticeId, Guid? AccountId, string PracticeName, string? PlanCode, string PlanName,
        string? Status, string Interval, long SubscriptionRevenueCents);

    public static MarginRow Row(PracticeInput p, IReadOnlyCollection<PracticeUsageDay> days, CostTable costs, DateOnly monthEnd)
    {
        decimal sms = 0, aiCost = 0, phone = 0, video = 0, stripe = 0;
        long creditRevenue = 0;
        foreach (var d in days)
        {
            sms += d.SmsUsed * costs.At(UnitCostKeys.Sms, d.Date);
            aiCost += d.AiNotes * costs.At(UnitCostKeys.AiNotes, d.Date)
                      + d.AiDictation * costs.At(UnitCostKeys.AiDictation, d.Date)
                      + d.AiReceptionist * costs.At(UnitCostKeys.AiReceptionist, d.Date)
                      + d.AiTelehealthVideo * costs.At(UnitCostKeys.AiTelehealthVideo, d.Date)
                      + d.AiCopilot * costs.At(UnitCostKeys.AiCopilot, d.Date)
                      + d.AiOther * costs.At(UnitCostKeys.AiOther, d.Date);
            phone += d.PhoneMinutes * costs.At(UnitCostKeys.PhoneMinute, d.Date);
            video += d.VideoMinutes * costs.At(UnitCostKeys.VideoMinute, d.Date);
            stripe += d.PurchaseTotalCents * costs.At(UnitCostKeys.StripePercent, d.Date) / 100m
                      + d.Purchases * costs.At(UnitCostKeys.StripeFixed, d.Date);
            creditRevenue += d.PurchaseSubtotalCents - ExGst(d.PurchaseRefundedCents);
        }
        if (p.SubscriptionRevenueCents > 0)
        {
            var charges = p.Interval == BillingIntervals.Year ? 1m / 12m : 1m;
            stripe += BillingMath.IncGst(p.SubscriptionRevenueCents) * costs.At(UnitCostKeys.StripePercent, monthEnd) / 100m
                      + charges * costs.At(UnitCostKeys.StripeFixed, monthEnd);
        }

        long smsC = Round(sms), aiC = Round(aiCost), phoneC = Round(phone), videoC = Round(video), stripeC = Round(stripe);
        var revenue = p.SubscriptionRevenueCents + creditRevenue;
        var cost = smsC + aiC + phoneC + videoC + stripeC;
        return new MarginRow(p.PracticeId, p.AccountId, p.PracticeName, p.PlanCode, p.PlanName, p.Status,
            p.SubscriptionRevenueCents, creditRevenue, revenue, smsC, aiC, phoneC, videoC, stripeC, cost, revenue - cost,
            Percent(revenue - cost, revenue), days.Sum(d => d.SmsUsed), days.Sum(d => d.AiUsed),
            days.Sum(d => d.PhoneMinutes), days.Sum(d => d.VideoMinutes));
    }

    public static MarginTotals Totals(IReadOnlyCollection<MarginRow> rows)
    {
        var revenue = rows.Sum(r => r.RevenueCents);
        var margin = rows.Sum(r => r.MarginCents);
        return new MarginTotals(rows.Count, rows.Sum(r => r.SubscriptionRevenueCents), rows.Sum(r => r.CreditRevenueCents), revenue,
            rows.Sum(r => r.SmsCostCents), rows.Sum(r => r.AiCostCents), rows.Sum(r => r.PhoneCostCents), rows.Sum(r => r.VideoCostCents),
            rows.Sum(r => r.StripeFeeCents), rows.Sum(r => r.CostCents), margin, Percent(margin, revenue),
            rows.Sum(r => r.SmsCreditsUsed), rows.Sum(r => r.AiCreditsUsed), rows.Sum(r => r.PhoneMinutes), rows.Sum(r => r.VideoMinutes));
    }

    public static IReadOnlyList<MarginPlanRow> ByPlan(IReadOnlyCollection<MarginRow> rows) =>
        rows.GroupBy(r => (r.PlanCode, r.PlanName))
            .Select(g => new MarginPlanRow(g.Key.PlanCode, g.Key.PlanName, g.Count(), g.Sum(r => r.RevenueCents), g.Sum(r => r.CostCents),
                g.Sum(r => r.MarginCents), Percent(g.Sum(r => r.MarginCents), g.Sum(r => r.RevenueCents))))
            .OrderByDescending(p => p.RevenueCents).ToList();

    /// <summary>The value a field had at <paramref name="at"/>: the old value of the first change after it, else the current value.</summary>
    public static string? AsAt(string? current, IEnumerable<SubscriptionChange> changes, string field, DateTime at)
    {
        var next = changes.Where(c => c.Field == field && c.ChangedUtc > at).OrderBy(c => c.ChangedUtc).ThenBy(c => c.Id).FirstOrDefault();
        return next is null ? current : next.OldValue;
    }

    public static async Task<MarginReport> BuildAsync(BackOfficeDbContext db, int year, int month, TimeProvider clock, CancellationToken ct)
    {
        var (from, to) = SydneyDates.Month(year, month);
        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var endUtc = SydneyDates.EndUtc(to);
        var at = endUtc < nowUtc ? endUtc.AddTicks(-1) : nowUtc;

        var costs = new CostTable(await db.UnitCosts.AsNoTracking().ToListAsync(ct));
        var usage = (await db.PracticeUsageDays.AsNoTracking().Where(r => r.Date >= from && r.Date <= to).ToListAsync(ct))
            .GroupBy(r => r.PracticeId).ToDictionary(g => g.Key, g => (IReadOnlyCollection<PracticeUsageDay>)g.ToList());
        var accounts = await db.BillingAccounts.AsNoTracking().ToListAsync(ct);
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);
        var changes = (await db.SubscriptionChanges.AsNoTracking().Where(c => c.ChangedUtc > at).ToListAsync(ct))
            .GroupBy(c => c.AccountId).ToDictionary(g => g.Key, g => g.ToList());

        var rows = new List<MarginRow>();
        var seen = new HashSet<Guid>();
        foreach (var a in accounts)
        {
            // An account that didn't exist yet at the end of the month has nothing to count.
            if (a.CreatedUtc > at && !usage.ContainsKey(a.PracticeId)) continue;
            var history = changes.TryGetValue(a.Id, out var list) ? list : [];
            var status = MarginCalculator.AsAt(a.Status, history, SubscriptionChangeFields.Status, at);
            var planCode = MarginCalculator.AsAt(a.PlanCode, history, SubscriptionChangeFields.Plan, at);
            var plan = planCode is not null && plans.TryGetValue(planCode, out var p) ? p : null;
            var asAt = new BillingAccount
            {
                Status = status ?? a.Status, PlanCode = planCode, Interval = a.Interval, LegacyAmountOffCents = a.LegacyAmountOffCents,
                LegacyPercentOff = a.LegacyPercentOff, LegacyPriceUntilUtc = a.LegacyPriceUntilUtc,
            };
            var subscription = BillingMath.RoundCents(BillingMath.MrrCents(asAt, plan, at));
            usage.TryGetValue(a.PracticeId, out var days);
            if (subscription == 0 && days is null) continue;
            seen.Add(a.PracticeId);
            rows.Add(Row(new PracticeInput(a.PracticeId, a.Id, a.PracticeName, plan?.Code, plan?.Name ?? "No plan", status, a.Interval, subscription),
                days ?? [], costs, to));
        }
        foreach (var (practiceId, days) in usage.Where(u => !seen.Contains(u.Key)))
            rows.Add(Row(new PracticeInput(practiceId, null, "Practice not in billing yet", null, "No plan", null, BillingIntervals.Month, 0),
                days, costs, to));

        rows = rows.OrderByDescending(r => r.RevenueCents).ThenBy(r => r.PracticeName).ToList();
        var missing = UnitCostKeys.All.Where(k => !costs.Has(k.Key, to)).Select(k => $"{k.Label} ({k.Unit})").ToList();
        return new MarginReport($"{year:D4}-{month:D2}", from, to, Totals(rows), ByPlan(rows), rows, missing,
            await UsagePullService.LastAsync(db, ct), nowUtc);
    }

    public static string Csv(MarginReport report)
    {
        var sb = new StringBuilder();
        sb.Append("Practice,Plan,Status,Subscription revenue,Credit revenue,Total revenue,SMS cost,AI cost,Phone cost,Video cost,")
          .Append("Stripe fees,Total cost,Margin,Margin %,SMS credits used,AI credits used,Phone minutes,Video minutes\r\n");
        foreach (var r in report.Practices)
            sb.Append(string.Join(',', Field(r.PracticeName), Field(r.PlanName), Field(r.Status is null ? "" : BillingStatuses.Label(r.Status)),
                Dollars(r.SubscriptionRevenueCents), Dollars(r.CreditRevenueCents), Dollars(r.RevenueCents), Dollars(r.SmsCostCents),
                Dollars(r.AiCostCents), Dollars(r.PhoneCostCents), Dollars(r.VideoCostCents), Dollars(r.StripeFeeCents),
                Dollars(r.CostCents), Dollars(r.MarginCents), r.MarginPercent?.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) ?? "",
                r.SmsCreditsUsed, r.AiCreditsUsed, Number(r.PhoneMinutes), Number(r.VideoMinutes))).Append("\r\n");
        var t = report.Totals;
        sb.Append(string.Join(',', "Total", "", "", Dollars(t.SubscriptionRevenueCents), Dollars(t.CreditRevenueCents), Dollars(t.RevenueCents),
            Dollars(t.SmsCostCents), Dollars(t.AiCostCents), Dollars(t.PhoneCostCents), Dollars(t.VideoCostCents), Dollars(t.StripeFeeCents),
            Dollars(t.CostCents), Dollars(t.MarginCents), t.MarginPercent?.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            t.SmsCreditsUsed, t.AiCreditsUsed, Number(t.PhoneMinutes), Number(t.VideoMinutes))).Append("\r\n");
        return sb.ToString();
    }

    private static string Dollars(long cents) => (cents / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    private static string Number(decimal value) => value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Quotes a text field and stops spreadsheets running it as a formula.</summary>
    private static string Field(string value)
    {
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    public static long ExGst(long incGstCents) =>
        incGstCents <= 0 ? 0 : (long)Math.Round(incGstCents / (1 + BillingMath.GstRate), MidpointRounding.AwayFromZero);

    private static long Round(decimal cents) => (long)Math.Round(cents, MidpointRounding.AwayFromZero);

    private static decimal? Percent(long part, long whole) => whole == 0 ? null : Math.Round(part * 100m / whole, 1);
}
