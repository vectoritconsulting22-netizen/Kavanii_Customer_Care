using System.Globalization;
using System.Net;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Pricing;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

public sealed record LifecycleChange(Guid AccountId, string PracticeName, string From, string To, string Reason);

public sealed record LifecycleRunResult(int Checked, IReadOnlyList<LifecycleChange> Changes);

/// <summary>
/// Moves accounts along the lifecycle as dates pass (contract 7.1, D1). Stripe's own events move them too; this job
/// covers what only time changes. Every change is queued for Kavanii and written to the history as "job".
/// <list type="bullet">
/// <item>A trial past its end with no Stripe subscription: trial_expired.</item>
/// <item>past_due for longer than the payment retry days: grace_period, with graceEndsAt = now + GraceDays.</item>
/// <item>grace_period past graceEndsAt: suspended.</item>
/// <item>cancellation_scheduled past the period end: cancelled.</item>
/// <item>reactivated for 30 days: active.</item>
/// </list>
/// </summary>
public sealed class SubscriptionLifecycleJob(BackOfficeDbContext db, BillingService billing, IConfiguration configuration,
    TimeProvider clock)
{
    public const string PaymentRetryDaysKey = "Billing:PaymentRetryDays";

    /// <summary>Stripe's default smart retries run for up to two weeks.</summary>
    public const int DefaultPaymentRetryDays = 14;

    public const int ReactivatedDays = 30;

    public int PaymentRetryDays => Math.Clamp(configuration.GetValue(PaymentRetryDaysKey, DefaultPaymentRetryDays), 1, 60);

    public async Task<LifecycleRunResult> RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var policy = await PricingPolicies.ReadAsync(db, ct);
        string[] watched =
        [
            .. BillingStatuses.TrialStatuses, BillingStatuses.PastDue, BillingStatuses.GracePeriod,
            BillingStatuses.CancellationScheduled, BillingStatuses.Reactivated,
        ];
        var accounts = await db.BillingAccounts.Where(a => watched.Contains(a.Status)).ToListAsync(ct);
        db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Job, null, "Daily status check.");

        var changes = new List<LifecycleChange>();
        foreach (var a in accounts)
        {
            var next = Next(a, now, policy.GraceDays, PaymentRetryDays);
            if (next is null) continue;
            var (status, reason) = next.Value;
            var from = a.Status;
            billing.SetStatus(a, status, reason, policy.GraceDays);
            // A grace period with no end date (from before the end date was kept) gets one now.
            if (status == BillingStatuses.GracePeriod) a.GraceEndsUtc ??= now.AddDays(policy.GraceDays);
            a.UpdatedUtc = now;
            await billing.EnqueuePushAsync(a, ct);
            changes.Add(new LifecycleChange(a.Id, a.PracticeName, from, status, reason));
        }

        if (changes.Count > 0) await db.SaveChangesAsync(ct);
        return new LifecycleRunResult(accounts.Count, changes);
    }

    /// <summary>The status the account should move to now, and why; null when it stays.</summary>
    public static (string Status, string Reason)? Next(BillingAccount a, DateTime now, int graceDays, int retryDays)
    {
        var since = a.StatusChangedUtc ?? a.UpdatedUtc;
        switch (a.Status)
        {
            case var s when BillingStatuses.IsTrial(s):
                if (a.TrialEndsUtc is { } ends && ends <= now && a.StripeSubscriptionId is null)
                    return (BillingStatuses.TrialExpired, $"The trial ended on {Day(ends)} without a plan.");
                return null;

            case BillingStatuses.PastDue:
                if (since.AddDays(retryDays) <= now)
                    return (BillingStatuses.GracePeriod,
                        $"Still unpaid after {retryDays} days of payment retries. {graceDays} days' grace to pay.");
                return null;

            case BillingStatuses.GracePeriod:
                if ((a.GraceEndsUtc ?? since.AddDays(graceDays)) <= now)
                    return (BillingStatuses.Suspended, "The grace period ended without payment.");
                return null;

            case BillingStatuses.CancellationScheduled:
                if (a.CurrentPeriodEndUtc is { } end && end <= now)
                    return (BillingStatuses.Cancelled, $"The subscription ended at the period end ({Day(end)}).");
                return null;

            case BillingStatuses.Reactivated:
                if (since.AddDays(ReactivatedDays) <= now)
                    return (a.CancelAtPeriodEnd ? BillingStatuses.CancellationScheduled : BillingStatuses.Active,
                        $"{ReactivatedDays} days since paying again.");
                return null;

            default:
                return null;
        }
    }

    private static string Day(DateTime value) => value.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}

public sealed record ReconcileRunResult(int Checked, int Mismatches, int New, int Closed, int Failed, DateTime RanUtc);

/// <summary>
/// The daily check against Stripe: each account's status, plan and period end compared with its Stripe subscription.
/// Differences are recorded for staff to review. Nothing is changed in either system, and no money moves.
/// </summary>
public sealed class StripeReconciliation(BackOfficeDbContext db, IStripeGateway stripe, TimeProvider clock,
    ILogger<StripeReconciliation> logger)
{
    public const string LastRunKey = "Reconcile:LastRunUtc";

    /// <summary>Period ends this close are the same (Stripe and the Back Office may round differently).</summary>
    public static readonly TimeSpan PeriodEndTolerance = TimeSpan.FromHours(1);

    public async Task<ReconcileRunResult> RunAsync(CancellationToken ct)
    {
        if (!stripe.IsConfigured) throw new StripeGatewayException(BillingMessages.NotConnected);
        var now = clock.GetUtcNow().UtcDateTime;
        var accounts = await db.BillingAccounts.AsNoTracking().Where(a => a.StripeSubscriptionId != null)
            .OrderBy(a => a.PracticeName).ToListAsync(ct);
        var plans = await db.Plans.AsNoTracking().ToListAsync(ct);
        var open = await db.StripeMismatches.Where(m => m.ResolvedUtc == null).ToListAsync(ct);

        int mismatches = 0, created = 0, closed = 0, failed = 0;
        foreach (var a in accounts)
        {
            StripeSubscriptionInfo? s;
            try
            {
                s = await stripe.GetSubscriptionAsync(a.StripeSubscriptionId!, ct);
            }
            catch (StripeGatewayException e)
            {
                failed++;
                logger.LogWarning("Couldn't read Stripe subscription for practice {PracticeId}: {Error}", a.PracticeId, e.Message);
                continue;
            }

            var found = Compare(a, s, plans);
            mismatches += found.Count;
            foreach (var (field, ours, theirs) in found)
            {
                var row = open.FirstOrDefault(m => m.AccountId == a.Id && m.Field == field);
                if (row is null)
                {
                    row = new StripeMismatch { AccountId = a.Id, Field = field, FoundUtc = now };
                    db.StripeMismatches.Add(row);
                    open.Add(row);
                    created++;
                }
                row.BackOfficeValue = Cut(ours, 100);
                row.StripeValue = Cut(theirs, 100);
                row.LastSeenUtc = now;
            }

            foreach (var row in open.Where(m => m.AccountId == a.Id && m.ResolvedUtc == null && m.Id != 0 &&
                                                found.All(f => f.Field != m.Field)))
            {
                row.ResolvedUtc = now;
                row.ResolvedBy = "check";
                row.ResolutionNote = "The Back Office and Stripe agree again.";
                closed++;
            }
        }

        var setting = await db.BillingSettings.FirstOrDefaultAsync(x => x.Key == LastRunKey, ct);
        var stamp = now.ToString("O", CultureInfo.InvariantCulture);
        if (setting is null) db.BillingSettings.Add(new BillingSetting { Key = LastRunKey, Value = stamp, UpdatedUtc = now });
        else
        {
            setting.Value = stamp;
            setting.UpdatedUtc = now;
        }
        await db.SaveChangesAsync(ct);
        return new ReconcileRunResult(accounts.Count, mismatches, created, closed, failed, now);
    }

    /// <summary>The fields that differ: (field, Back Office value, Stripe value). Pure; no network.</summary>
    public static List<(string Field, string? Ours, string? Theirs)> Compare(BillingAccount a, StripeSubscriptionInfo? s,
        IReadOnlyList<Plan> plans)
    {
        var found = new List<(string, string?, string?)>();
        if (s is null)
        {
            found.Add((StripeMismatchFields.Subscription, BillingStaffEndpoints.Mask(a.StripeSubscriptionId), "Not found in Stripe"));
            return found;
        }

        var expected = BillingStatuses.FromStripe(s.Status, a.Status, s.CancelAtPeriodEnd);
        if (expected is not null && expected != a.Status)
            found.Add((StripeMismatchFields.Status, BillingStatuses.Label(a.Status),
                $"{BillingStatuses.Label(expected)} ({s.Status}{(s.CancelAtPeriodEnd ? ", cancels at period end" : "")})"));

        var plan = plans.FirstOrDefault(p => p.Code == s.PlanCode)
                   ?? plans.FirstOrDefault(p => s.PriceId is not null &&
                                                (p.StripeMonthlyPriceId == s.PriceId || p.StripeAnnualPriceId == s.PriceId));
        var interval = BillingIntervals.IsValid(s.Interval) ? s.Interval
            : plan is not null && s.PriceId == plan.StripeAnnualPriceId ? BillingIntervals.Year
            : plan is not null && s.PriceId == plan.StripeMonthlyPriceId ? BillingIntervals.Month
            : null;
        if (plan is not null && (plan.Code != a.PlanCode || (interval is not null && interval != a.Interval)))
            found.Add((StripeMismatchFields.Plan, PlanText(a.PlanCode, a.Interval), PlanText(plan.Code, interval ?? a.Interval)));

        if (s.CurrentPeriodEnd is { } theirs &&
            (a.CurrentPeriodEndUtc is not { } ours || (ours - theirs).Duration() > PeriodEndTolerance))
            found.Add((StripeMismatchFields.PeriodEnd, a.CurrentPeriodEndUtc?.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture) ?? "None",
                theirs.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture)));
        return found;
    }

    private static string PlanText(string? code, string interval) =>
        code is null ? "None" : $"{code}, {(interval == BillingIntervals.Year ? "annual" : "monthly")}";

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}

public sealed record PolicyPushState(bool Pending, DateTime? LastSentUtc, string? LastError);

public sealed record PolicySaveResult(PricingPolicyValues Values, bool Changed, bool Sent, string? PushMessage);

/// <summary>
/// The subscription policy Kavanii also uses (contract 7.3): checked against the contract's ranges, saved, audited and sent
/// to Kavanii straight away. If Kavanii can't be reached it stays pending and the background job tries again, and it is
/// sent once a day regardless.
/// </summary>
public sealed class SubscriptionPolicyService(BackOfficeDbContext db, KavaniiServiceClient kavanii, AuditLog audit,
    TimeProvider clock, ILogger<SubscriptionPolicyService> logger)
{
    public const string PendingKey = "Policy:PushPending";
    public const string LastSentKey = "Policy:LastPushUtc";
    public const string LastErrorKey = "Policy:LastPushError";
    public const string NextAttemptKey = "Policy:NextPushUtc";

    public static readonly TimeSpan Daily = TimeSpan.FromHours(24);
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(15);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Plain message for the first value outside the contract 7.3 range, or null when all are fine.</summary>
    public static string? Check(int? trialDays, int? graceDays, int? trialAiCredits, int? retentionDays)
    {
        if (trialDays is < 1 or > 90) return "Trial length must be between 1 and 90 days.";
        if (graceDays is < 0 or > 60) return "Payment grace must be between 0 and 60 days.";
        if (trialAiCredits is < 0 or > 100_000) return "Trial AI credits must be between 0 and 100,000.";
        if (retentionDays is < 7 or > 365) return "Unused trials must be kept between 7 and 365 days.";
        return null;
    }

    public static KavaniiSubscriptionSettings ForKavanii(PricingPolicyValues v) =>
        new(v.TrialDays, v.GraceDays, v.TrialAiCredits, v.UnusedTrialRetentionDays);

    /// <summary>Saves the new values (already checked), writes one audit entry and sends them to Kavanii when they changed.</summary>
    public async Task<PolicySaveResult> SaveAsync(ClaimsPrincipal user, string auditAction, PricingPolicyValues before,
        PricingPolicyValues after, CancellationToken ct)
    {
        if (after == before) return new PolicySaveResult(after, false, false, null);

        await PricingPolicies.WriteAsync(db, after, Now, ct);
        var kavaniiChanged = ForKavanii(after) != ForKavanii(before);
        if (kavaniiChanged) await SetAsync(PendingKey, "true", ct);
        await db.SaveChangesAsync(ct);

        await audit.WriteStaffAsync(user, auditAction, "Subscription policies", AuditStatus.Success,
            "Changed " + string.Join("; ", Describe(before, after)) + ".");

        if (!kavaniiChanged) return new PolicySaveResult(after, true, false, null);
        var (sent, error) = await PushAsync(ct);
        return new PolicySaveResult(after, true, sent, sent ? "Sent to Kavanii." : $"Saved. Kavanii will get it when it can be reached ({error})");
    }

    public static List<string> Describe(PricingPolicyValues before, PricingPolicyValues after)
    {
        var changes = new List<string>();
        if (after.TrialDays != before.TrialDays) changes.Add($"trial {before.TrialDays} to {after.TrialDays} days");
        if (after.GraceDays != before.GraceDays) changes.Add($"payment grace {before.GraceDays} to {after.GraceDays} days");
        if (after.TrialAiCredits != before.TrialAiCredits)
            changes.Add($"trial AI credits {before.TrialAiCredits:N0} to {after.TrialAiCredits:N0}");
        if (after.UnusedTrialRetentionDays != before.UnusedTrialRetentionDays)
            changes.Add($"unused trials kept {before.UnusedTrialRetentionDays} to {after.UnusedTrialRetentionDays} days");
        if (after.CancelAtPeriodEnd != before.CancelAtPeriodEnd)
            changes.Add(after.CancelAtPeriodEnd ? "cancel at period end on" : "cancel at period end off");
        if (after.IncludedLocations != before.IncludedLocations)
            changes.Add($"included locations {before.IncludedLocations} to {after.IncludedLocations}");
        if (after.ExtraLocationCents != before.ExtraLocationCents)
            changes.Add($"extra location {(before.ExtraLocationCents / 100m):$#,##0.00} to {(after.ExtraLocationCents / 100m):$#,##0.00} ex GST");
        return changes;
    }

    /// <summary>Sends the current policy to Kavanii now and records the outcome. Never throws for a Kavanii failure.</summary>
    public async Task<(bool Sent, string? Error)> PushAsync(CancellationToken ct)
    {
        string? error;
        if (!kavanii.IsConfigured) error = "the Kavanii connection isn't set up";
        else
        {
            try
            {
                var values = await PricingPolicies.ReadAsync(db, ct);
                await kavanii.PutSubscriptionSettingsAsync(ForKavanii(values), ct);
                await SetAsync(PendingKey, "false", ct);
                await SetAsync(LastSentKey, Now.ToString("O", CultureInfo.InvariantCulture), ct);
                await SetAsync(LastErrorKey, null, ct);
                await SetAsync(NextAttemptKey, null, ct);
                await db.SaveChangesAsync(ct);
                return (true, null);
            }
            catch (Exception e) when (e is KavaniiServiceException or HttpRequestException)
            {
                error = e.Message;
                logger.LogWarning("Couldn't send the subscription policy to Kavanii: {Error}", e.Message);
            }
        }

        await SetAsync(PendingKey, "true", ct);
        await SetAsync(LastErrorKey, Cut(error, 500), ct);
        await SetAsync(NextAttemptKey, (Now + RetryAfter).ToString("O", CultureInfo.InvariantCulture), ct);
        await db.SaveChangesAsync(ct);
        return (false, error);
    }

    /// <summary>For the background job: sends when a change is waiting (and the retry time has come) or a day has passed.</summary>
    public async Task<bool> PushIfDueAsync(CancellationToken ct)
    {
        if (!kavanii.IsConfigured) return false;
        var state = await StateAsync(ct);
        var next = Date(await GetAsync(NextAttemptKey, ct));
        // After a failure, wait for the retry time whatever else is due.
        if (next is not null && next > Now) return false;
        var due = state.Pending || state.LastSentUtc is null || state.LastSentUtc + Daily <= Now;
        return due && (await PushAsync(ct)).Sent;
    }

    public async Task<PolicyPushState> StateAsync(CancellationToken ct) => new(
        await GetAsync(PendingKey, ct) == "true",
        Date(await GetAsync(LastSentKey, ct)),
        await GetAsync(LastErrorKey, ct));

    private async Task<string?> GetAsync(string key, CancellationToken ct) =>
        (await db.BillingSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key, ct))?.Value;

    private async Task SetAsync(string key, string? value, CancellationToken ct)
    {
        var row = db.BillingSettings.Local.FirstOrDefault(s => s.Key == key)
                  ?? await db.BillingSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.BillingSettings.Add(new BillingSetting { Key = key, Value = value, UpdatedUtc = Now });
        else if (row.Value != value)
        {
            row.Value = value;
            row.UpdatedUtc = Now;
        }
    }

    private static DateTime? Date(string? value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? DateTime.SpecifyKind(d, DateTimeKind.Utc)
            : null;

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}

public sealed record TrialCreditOutcome(TrialCreditGrant Grant, string Message, bool Ok);

/// <summary>
/// "Add trial credits" (contract 7.4, D2): asks Kavanii to add AI credits to a trial practice's wallet. Each request
/// has a unique reference; sending the same request id again reuses it, so a retry after a lost answer adds them once.
/// </summary>
public sealed class TrialCreditService(BackOfficeDbContext db, KavaniiServiceClient kavanii, AuditLog audit, TimeProvider clock)
{
    public const int MinCredits = 1;
    public const int MaxCredits = 10_000;
    public const int MaxReason = 500;
    public const string ReferencePrefix = "bo-grant-";

    public const string NotOnTrialMessage = "Kavanii says this practice isn't on a trial now, so trial credits can't be added.";

    public static string ReferenceFor(Guid requestId) => ReferencePrefix + requestId.ToString("N");

    public async Task<TrialCreditOutcome> GrantAsync(BillingAccount account, int credits, string reason, Guid? requestId,
        ClaimsPrincipal user, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var reference = ReferenceFor(requestId ?? Guid.NewGuid());
        var grant = await db.TrialCreditGrants.FirstOrDefaultAsync(g => g.Reference == reference, ct);
        if (grant is not null && grant.AccountId != account.Id)
            throw new ArgumentException("That request belongs to another practice.");
        if (grant is { Outcome: TrialCreditOutcomes.Granted or TrialCreditOutcomes.Duplicate })
            return new TrialCreditOutcome(grant, $"Already added: {grant.Credits:N0} credits.", true);

        if (grant is null)
        {
            grant = new TrialCreditGrant
            {
                AccountId = account.Id,
                PracticeId = account.PracticeId,
                Reference = reference,
                CreatedUtc = now,
                StaffId = user.FindFirst(Security.StaffClaims.Subject)?.Value,
                StaffName = Cut(user.FindFirst(Security.StaffClaims.Name)?.Value, 200),
            };
            db.TrialCreditGrants.Add(grant);
        }
        grant.Credits = credits;
        grant.Reason = Cut(reason, MaxReason)!;
        grant.Outcome = TrialCreditOutcomes.Sending;
        grant.Error = null;
        grant.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);

        string message;
        bool ok;
        try
        {
            var result = await kavanii.GrantCreditsAsync(account.PracticeId, new KavaniiCreditGrantRequest(credits, grant.Reason, reference), ct);
            grant.Outcome = result.Duplicate ? TrialCreditOutcomes.Duplicate : TrialCreditOutcomes.Granted;
            grant.Balance = result.Balance;
            message = result.Duplicate
                ? $"Kavanii had already added these credits. Balance: {result.Balance:N0}."
                : $"Added {credits:N0} AI credits. Balance: {result.Balance:N0}.";
            ok = true;
        }
        catch (KavaniiServiceException e) when (e.Status == HttpStatusCode.Conflict)
        {
            grant.Outcome = TrialCreditOutcomes.NotOnTrial;
            grant.Error = e.ErrorCode ?? "not_on_trial";
            message = NotOnTrialMessage;
            ok = false;
        }
        catch (KavaniiServiceException e)
        {
            grant.Outcome = TrialCreditOutcomes.Failed;
            grant.Error = Cut(e.Message, 500);
            message = $"The credits weren't added: {e.Message} Try again; they'll only be added once.";
            ok = false;
        }
        grant.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);

        await audit.WriteStaffAsync(user, BillingAuditActions.TrialCredits, $"{account.PracticeName} ({account.PracticeId})",
            ok ? AuditStatus.Success : AuditStatus.Failure,
            $"{credits:N0} trial AI credits ({grant.Outcome}, {reference}). Reason: {Cut(reason, 200)}");
        return new TrialCreditOutcome(grant, message, ok);
    }

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
