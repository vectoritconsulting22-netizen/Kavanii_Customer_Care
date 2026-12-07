using System.Globalization;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Pricing;

/// <summary>
/// A plan price change booked for a date (Phase 3). New sign-ups get the new price from the effective date; customers
/// already paying move at their first renewal on or after it, with no proration. A rise needs a second person to approve
/// (D16). Customers must be told by <see cref="NotifyByUtc"/> (the notices themselves are Phase 4).
/// </summary>
public sealed class PriceMove
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string PlanCode { get; set; } = "";

    /// <summary>month or year.</summary>
    public string Interval { get; set; } = BillingIntervals.Month;

    /// <summary>The plan's price for the interval when the move was booked, ex GST.</summary>
    public long FromCents { get; set; }

    public long ToCents { get; set; }

    /// <summary>The day the new price starts (midnight UTC).</summary>
    public DateTime EffectiveUtc { get; set; }

    /// <summary>Affected customers must be told by this day (<see cref="EffectiveUtc"/> less <see cref="NoticeDays"/>).</summary>
    public DateTime NotifyByUtc { get; set; }

    public int NoticeDays { get; set; }

    /// <summary>One of <see cref="PriceMoveStatuses"/>.</summary>
    public string Status { get; set; } = PriceMoveStatuses.PendingApproval;

    public string? Note { get; set; }

    public string CreatedById { get; set; } = "";

    public string CreatedBy { get; set; } = "";

    public DateTime CreatedUtc { get; set; }

    public string? ApprovedById { get; set; }

    public string? ApprovedBy { get; set; }

    public DateTime? ApprovedUtc { get; set; }

    public string? RejectedReason { get; set; }

    public string? CancelledBy { get; set; }

    public DateTime? CancelledUtc { get; set; }

    /// <summary>The new Stripe price, made when the move starts.</summary>
    public string? StripePriceId { get; set; }

    /// <summary>When the plan's price for new sign-ups changed (a new price version).</summary>
    public DateTime? AppliedToPlanUtc { get; set; }

    public int? AppliedVersion { get; set; }

    public DateTime? CompletedUtc { get; set; }

    public string? LastError { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public bool IsRise => ToCents > FromCents;
}

/// <summary>One customer moved (or not yet, after a failure) by a <see cref="PriceMove"/>.</summary>
public sealed class PriceMoveAccount
{
    public long Id { get; set; }

    public Guid MoveId { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>moved or failed.</summary>
    public string Status { get; set; } = PriceMoveAccountStatuses.Moved;

    public string? OldPriceId { get; set; }

    public string? Error { get; set; }

    public int Attempts { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public static class PriceMoveStatuses
{
    public const string PendingApproval = "pending-approval";
    public const string Scheduled = "scheduled";
    public const string Started = "started";
    public const string Done = "done";
    public const string Cancelled = "cancelled";
    public const string Rejected = "rejected";

    /// <summary>Booked and not yet begun: can still be cancelled.</summary>
    public static readonly string[] Waiting = [PendingApproval, Scheduled];

    /// <summary>Holds the plan and interval: only one of these at a time.</summary>
    public static readonly string[] Open = [PendingApproval, Scheduled, Started];

    public static string Label(string status) => status switch
    {
        PendingApproval => "Waiting for approval",
        Scheduled => "Scheduled",
        Started => "Moving customers",
        Done => "Done",
        Cancelled => "Cancelled",
        Rejected => "Not approved",
        _ => status,
    };
}

public static class PriceMoveAccountStatuses
{
    public const string Moved = "moved";
    public const string Failed = "failed";
}

/// <summary>How far ahead a price move must be booked (BillingSetting; default 30 days).</summary>
public static class PriceMoveSettings
{
    public const string NoticeDaysKey = "Policy:PriceMoveNoticeDays";
    public const int DefaultNoticeDays = 30;
    public const int MaxNoticeDays = 365;

    public static async Task<int> NoticeDaysAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var value = (await db.BillingSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == NoticeDaysKey, ct))?.Value;
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days) && days is >= 0 and <= MaxNoticeDays
            ? days
            : DefaultNoticeDays;
    }
}

public sealed record PriceMoveRunResult(int Started, int Applied, int Moved, int Failed, int Done);

/// <summary>
/// Runs booked price moves (hourly). From a day before the effective date: makes the new Stripe price and moves each
/// paying customer on the plan and interval whose next renewal is on or after the effective date, with no proration. On
/// the effective date: the plan's price for new sign-ups changes (a new price version). Customers renewing just before
/// the date are moved after that renewal. Done once every renewal has passed.
/// </summary>
public sealed class PriceMoveJob(BackOfficeDbContext db, IStripeGateway stripe, BillingService billing, AuditLog audit,
    TimeProvider clock, ILogger<PriceMoveJob> logger)
{
    public const string JobName = "Scheduled price moves";

    /// <summary>Customers are moved from this long before the effective date, so nobody renews at the old price on the day.</summary>
    public static readonly TimeSpan StartBefore = TimeSpan.FromDays(1);

    public async Task<PriceMoveRunResult> RunAsync(CancellationToken ct)
    {
        int started = 0, applied = 0, moved = 0, failed = 0, done = 0;
        var now = clock.GetUtcNow().UtcDateTime;
        var due = await db.Set<PriceMove>()
            .Where(m => (m.Status == PriceMoveStatuses.Scheduled && m.EffectiveUtc <= now + StartBefore) ||
                        m.Status == PriceMoveStatuses.Started)
            .OrderBy(m => m.EffectiveUtc).ToListAsync(ct);

        foreach (var move in due)
        {
            if (move.Status == PriceMoveStatuses.Scheduled)
            {
                move.Status = PriceMoveStatuses.Started;
                move.UpdatedUtc = now;
                await db.SaveChangesAsync(ct);
                started++;
                await audit.WriteAsync(AuditActorTypes.System, "billing-price-moves", JobName, PricingAuditActions.PriceMoveStart,
                    Target(move), AuditStatus.Success, $"Started moving customers to {Describe(move)}.");
            }

            var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == move.PlanCode, ct);
            if (plan is null) continue;

            try
            {
                if (stripe.IsConfigured && move.StripePriceId is null && plan.StripeProductId is not null)
                {
                    move.StripePriceId = await stripe.CreateKeyedPriceAsync(new StripeKeyedPriceRequest(plan.StripeProductId,
                        move.ToCents, move.Interval,
                        $"{plan.Code} {(move.Interval == BillingIntervals.Year ? "annual" : "monthly")} from {move.EffectiveUtc:yyyy-MM-dd}",
                        new Dictionary<string, string>
                        {
                            [StripeGateway.PlanCodeKey] = plan.Code, ["interval"] = move.Interval,
                            ["price_move_id"] = move.Id.ToString(),
                        },
                        $"price-move-{move.Id:N}"), ct);
                    move.LastError = null;
                    move.UpdatedUtc = now;
                    await db.SaveChangesAsync(ct);
                }
            }
            catch (StripeGatewayException e)
            {
                move.LastError = Cut(e.Message, 500);
                move.UpdatedUtc = now;
                await db.SaveChangesAsync(ct);
                logger.LogWarning("Couldn't make the Stripe price for price move {Id}: {Error}", move.Id, e.Message);
                failed++;
                continue;
            }

            if (move.StripePriceId is not null)
            {
                var (m, f) = await MoveCustomersAsync(move, now, ct);
                moved += m;
                failed += f;
            }

            if (move.AppliedToPlanUtc is null && now >= move.EffectiveUtc)
            {
                await ApplyToPlanAsync(move, plan, now, ct);
                applied++;
            }

            // Every customer has renewed once since the effective date: nothing left to move.
            var allRenewed = move.EffectiveUtc.AddDays(move.Interval == BillingIntervals.Year ? 367 : 32);
            if (move.AppliedToPlanUtc is not null && now >= allRenewed)
            {
                move.Status = PriceMoveStatuses.Done;
                move.CompletedUtc = now;
                move.UpdatedUtc = now;
                await db.SaveChangesAsync(ct);
                done++;
                await audit.WriteAsync(AuditActorTypes.System, "billing-price-moves", JobName, PricingAuditActions.PriceMoveDone,
                    Target(move), AuditStatus.Success, $"Finished {Describe(move)}.");
            }
        }
        return new PriceMoveRunResult(started, applied, moved, failed, done);
    }

    /// <summary>Paying Stripe customers on the plan and interval who aren't on the new price yet and renew on or after the date.</summary>
    private async Task<(int Moved, int Failed)> MoveCustomersAsync(PriceMove move, DateTime now, CancellationToken ct)
    {
        var paying = BillingStatuses.PayingStatuses;
        var done = await db.Set<PriceMoveAccount>().Where(x => x.MoveId == move.Id && x.Status == PriceMoveAccountStatuses.Moved)
            .Select(x => x.AccountId).ToListAsync(ct);
        var accounts = await db.BillingAccounts
            .Where(a => a.PlanCode == move.PlanCode && a.Interval == move.Interval && paying.Contains(a.Status) &&
                        a.StripeSubscriptionId != null && a.CurrentPeriodEndUtc >= move.EffectiveUtc &&
                        (a.StripePriceId == null || a.StripePriceId != move.StripePriceId) && !done.Contains(a.Id))
            .OrderBy(a => a.PracticeName).ToListAsync(ct);

        int moved = 0, failed = 0;
        var taxRate = accounts.Count == 0 ? null : await billing.GstTaxRateIdAsync(ct);
        foreach (var account in accounts)
        {
            var row = await db.Set<PriceMoveAccount>().FirstOrDefaultAsync(x => x.MoveId == move.Id && x.AccountId == account.Id, ct);
            if (row is null)
            {
                row = new PriceMoveAccount { MoveId = move.Id, AccountId = account.Id, CreatedUtc = now };
                db.Set<PriceMoveAccount>().Add(row);
            }
            row.Attempts++;
            row.UpdatedUtc = now;
            row.OldPriceId ??= account.StripePriceId;
            try
            {
                var updated = await stripe.ChangePriceAtRenewalAsync(account.StripeSubscriptionId!, move.StripePriceId!, taxRate,
                    $"price-move-{move.Id:N}-{account.Id:N}", ct);
                row.Status = PriceMoveAccountStatuses.Moved;
                row.Error = null;
                account.StripePriceId = updated.PriceId ?? move.StripePriceId;
                account.UpdatedUtc = now;
                db.SubscriptionChanges.Add(new SubscriptionChange
                {
                    AccountId = account.Id,
                    Field = SubscriptionChangeFields.Price,
                    OldValue = Money(move.FromCents),
                    NewValue = Money(move.ToCents),
                    ChangedBy = SubscriptionChangeActors.Job,
                    ChangedByName = JobName,
                    Reason = Cut($"Scheduled price move: {Describe(move)}. New price from the renewal on {account.CurrentPeriodEndUtc:d MMM yyyy}, no proration.", 500),
                    ChangedUtc = now,
                });
                moved++;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(AuditActorTypes.System, "billing-price-moves", JobName, PricingAuditActions.PriceMoveCustomer,
                    $"{account.PracticeName} ({account.PracticeId})", AuditStatus.Success,
                    $"Moved to {Describe(move)} from the renewal on {account.CurrentPeriodEndUtc:d MMM yyyy}. No proration.");
            }
            catch (StripeGatewayException e)
            {
                row.Status = PriceMoveAccountStatuses.Failed;
                row.Error = Cut(e.Message, 500);
                failed++;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(AuditActorTypes.System, "billing-price-moves", JobName, PricingAuditActions.PriceMoveCustomer,
                    $"{account.PracticeName} ({account.PracticeId})", AuditStatus.Failure,
                    $"Couldn't move to {Describe(move)}: {e.Message} It will be tried again.");
            }
        }
        return (moved, failed);
    }

    /// <summary>New sign-ups get the new price: a new price version and the Plan row's price. Saves and audits.</summary>
    private async Task ApplyToPlanAsync(PriceMove move, Plan plan, DateTime now, CancellationToken ct)
    {
        await PricingVersions.EnsureAsync(db, await PricingPolicies.ReadAsync(db, ct), now, ct);
        var versions = await db.Set<PlanPriceVersion>().Where(v => v.PlanCode == plan.Code).ToListAsync(ct);
        var current = versions.Where(v => v.IsCurrent).MaxBy(v => v.Version) ?? versions.MaxBy(v => v.Version);
        var yearly = move.Interval == BillingIntervals.Year;
        var next = new PlanPriceVersion
        {
            PlanCode = plan.Code,
            Version = (versions.Count == 0 ? 0 : versions.Max(v => v.Version)) + 1,
            MonthlyExGstCents = yearly ? plan.MonthlyExGstCents : move.ToCents,
            AnnualExGstCents = yearly ? move.ToCents : plan.AnnualExGstCents,
            IncludedPractitioners = plan.Practitioners,
            ExtraPractitionerCents = current?.ExtraPractitionerCents ?? 0,
            IncludedLocations = current?.IncludedLocations ?? 1,
            CreatedUtc = now,
            CreatedBy = Cut($"Scheduled price move (booked by {move.CreatedBy}{(move.ApprovedBy is null ? "" : $", approved by {move.ApprovedBy}")})", 200),
            IsCurrent = true,
        };
        if (current is not null) current.IsCurrent = false;

        var oldPrice = yearly ? plan.StripeAnnualPriceId : plan.StripeMonthlyPriceId;
        if (yearly) plan.AnnualExGstCents = move.ToCents;
        else plan.MonthlyExGstCents = move.ToCents;
        if (move.StripePriceId is not null)
        {
            // The new Stripe price is already made: checkouts use it straight away, no sync needed.
            if (yearly)
            {
                plan.StripeAnnualPriceId = move.StripePriceId;
                plan.StripeAnnualCents = move.ToCents;
                next.StripeAnnualPriceId = move.StripePriceId;
                next.StripeMonthlyPriceId = current?.StripeMonthlyPriceId;
            }
            else
            {
                plan.StripeMonthlyPriceId = move.StripePriceId;
                plan.StripeMonthlyCents = move.ToCents;
                next.StripeMonthlyPriceId = move.StripePriceId;
                next.StripeAnnualPriceId = current?.StripeAnnualPriceId;
            }
        }
        else
        {
            plan.NeedsSync = true;
        }
        db.Set<PlanPriceVersion>().Add(next);
        move.AppliedToPlanUtc = now;
        move.AppliedVersion = next.Version;
        move.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);

        if (move.StripePriceId is not null && oldPrice is not null && oldPrice != move.StripePriceId)
        {
            try
            {
                // Archiving only stops new checkouts using it; customers still on it keep paying it until moved.
                await stripe.ArchivePriceAsync(oldPrice, ct);
            }
            catch (StripeGatewayException e)
            {
                logger.LogWarning("Couldn't archive the old Stripe price {Price}: {Error}", oldPrice, e.Message);
            }
        }

        await audit.WriteAsync(AuditActorTypes.System, "billing-price-moves", JobName, PricingAuditActions.PriceMoveApplied,
            Target(move), AuditStatus.Success,
            $"New sign-ups now get {Describe(move)}. New price version v{next.Version}." +
            (move.StripePriceId is null ? " Needs syncing to Stripe." : ""));
    }

    public static string Target(PriceMove m) => $"{m.PlanCode} {(m.Interval == BillingIntervals.Year ? "annual" : "monthly")}";

    public static string Describe(PriceMove m) =>
        $"{m.PlanCode} {(m.Interval == BillingIntervals.Year ? "annual" : "monthly")} price {Money(m.FromCents)} to {Money(m.ToCents)} ex GST from {m.EffectiveUtc:d MMM yyyy}";

    private static string Money(long cents) => PricingEndpoints.Money(cents);

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}

public sealed class PriceMoveConfiguration : IEntityTypeConfiguration<PriceMove>
{
    public void Configure(EntityTypeBuilder<PriceMove> e)
    {
        e.ToTable("PriceMove");
        e.HasKey(x => x.Id);
        e.Property(x => x.PlanCode).HasMaxLength(20).IsRequired();
        e.Property(x => x.Interval).HasMaxLength(10).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.Note).HasMaxLength(500);
        e.Property(x => x.CreatedById).HasMaxLength(64).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.Property(x => x.ApprovedById).HasMaxLength(64);
        e.Property(x => x.ApprovedBy).HasMaxLength(200);
        e.Property(x => x.RejectedReason).HasMaxLength(500);
        e.Property(x => x.CancelledBy).HasMaxLength(200);
        e.Property(x => x.StripePriceId).HasMaxLength(100);
        e.Property(x => x.LastError).HasMaxLength(500);
        e.Ignore(x => x.IsRise);
        e.HasIndex(x => new { x.Status, x.EffectiveUtc });
        e.HasIndex(x => new { x.PlanCode, x.Interval });
        e.HasOne<Plan>().WithMany().HasForeignKey(x => x.PlanCode).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class PriceMoveAccountConfiguration : IEntityTypeConfiguration<PriceMoveAccount>
{
    public void Configure(EntityTypeBuilder<PriceMoveAccount> e)
    {
        e.ToTable("PriceMoveAccount");
        e.HasKey(x => x.Id);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.OldPriceId).HasMaxLength(100);
        e.Property(x => x.Error).HasMaxLength(500);
        e.HasIndex(x => new { x.MoveId, x.AccountId }).IsUnique();
        e.HasOne<PriceMove>().WithMany().HasForeignKey(x => x.MoveId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
