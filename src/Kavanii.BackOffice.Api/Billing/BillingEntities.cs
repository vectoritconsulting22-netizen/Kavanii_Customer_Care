namespace Kavanii.BackOffice.Api.Billing;

/// <summary>One of the practitioner tiers. Prices are in cents, AUD, excluding GST.</summary>
public sealed class Plan
{
    /// <summary>KAV101 etc. The primary key, and the code Kavanii knows the plan by.</summary>
    public string Code { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>Practitioner places the plan gives (Kavanii's practitioner limit).</summary>
    public int Practitioners { get; set; }

    public long MonthlyExGstCents { get; set; }

    public long AnnualExGstCents { get; set; }

    public string? StripeProductId { get; set; }

    public string? StripeMonthlyPriceId { get; set; }

    public string? StripeAnnualPriceId { get; set; }

    /// <summary>The amounts the Stripe prices above were created with. A different amount means a new Price.</summary>
    public long? StripeMonthlyCents { get; set; }

    public long? StripeAnnualCents { get; set; }

    /// <summary>Set when a staff member edits the plan; cleared by "Sync plans to Stripe".</summary>
    public bool NeedsSync { get; set; } = true;

    public DateTime? SyncedUtc { get; set; }

    public bool Active { get; set; } = true;

    public int SortOrder { get; set; }

    public long PriceFor(string interval) =>
        interval == BillingIntervals.Year ? AnnualExGstCents : MonthlyExGstCents;

    public string? StripePriceIdFor(string interval) =>
        interval == BillingIntervals.Year ? StripeAnnualPriceId : StripeMonthlyPriceId;

    /// <summary>The five tiers agreed for the Zoho cut-over. Annual = 10 x monthly.</summary>
    public static readonly Plan[] Seed =
    [
        New("KAV101", "1 practitioner", 1, 4000, 1),
        New("KAV102", "Up to 5 practitioners", 5, 8500, 2),
        New("KAV105", "Up to 8 practitioners", 8, 13000, 3),
        New("KAV106", "Up to 12 practitioners", 12, 17500, 4),
        New("KAV107", "Up to 15 practitioners", 15, 26500, 5),
    ];

    private static Plan New(string code, string name, int practitioners, long monthly, int order) => new()
    {
        Code = code,
        Name = name,
        Practitioners = practitioners,
        MonthlyExGstCents = monthly,
        AnnualExGstCents = monthly * 10,
        Active = true,
        NeedsSync = true,
        SortOrder = order,
    };
}

/// <summary>
/// A customer organisation (a Kavanii practice) and its subscription, as the Back Office sees it. It is the customer
/// master record that Customer 360, trials and billing all hang off. Never deleted.
/// </summary>
public sealed class BillingAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Kavanii's practice id (Business id): the organisation identifier shared with the Kavanii tenant. Unique.</summary>
    public Guid PracticeId { get; set; }

    public string PracticeName { get; set; } = "";

    /// <summary>Permanent customer number shown as ORG-000184 (<see cref="OrgNumbers"/>). Unique; set when first needed.</summary>
    public long? OrgNumber { get; set; }

    /// <summary>For example Physiotherapy, Podiatry, Psychology.</summary>
    public string? Specialty { get; set; }

    /// <summary>Number of practice locations, when known.</summary>
    public int? Locations { get; set; }

    /// <summary>The staff member who looks after this customer.</summary>
    public Guid? AccountManagerId { get; set; }

    // ---------- Trial (native trial management) ----------

    /// <summary>When the trial began (the account's creation, unless Kavanii said otherwise).</summary>
    public DateTime? TrialStartedUtc { get; set; }

    /// <summary>The sales representative working the trial.</summary>
    public Guid? SalesRepId { get; set; }

    /// <summary>Onboarding progress, 0 to 100, as Kavanii reports it (or staff record it).</summary>
    public int? OnboardingPercent { get; set; }

    /// <summary>Last time anyone at the practice used Kavanii, when Kavanii reports it.</summary>
    public DateTime? LastActiveUtc { get; set; }

    /// <summary>Onboarding steps done, as Kavanii reports them (comma-separated keys from TrialOnboarding).</summary>
    public string? OnboardingSteps { get; set; }

    /// <summary>When onboarding and last-active were last read from Kavanii (null: typed in by staff, or never).</summary>
    public DateTime? ActivitySyncedUtc { get; set; }

    /// <summary>One of <see cref="BillingStatuses"/>.</summary>
    public string Status { get; set; } = BillingStatuses.Trial;

    public string? PlanCode { get; set; }

    /// <summary>month or year.</summary>
    public string Interval { get; set; } = BillingIntervals.Month;

    public int Places { get; set; } = 1;

    public DateTime? TrialEndsUtc { get; set; }

    public DateTime? CurrentPeriodEndUtc { get; set; }

    public bool CancelAtPeriodEnd { get; set; }

    /// <summary>
    /// When the account first went from a trial to paying (for "new customers this month"). Null for accounts that were
    /// already paying when they arrived (imports) or before this was recorded. Set by the database context.
    /// </summary>
    public DateTime? FirstPaidUtc { get; set; }
        /// <summary>When the account last became cancelled (for "cancelled this month").</summary>
    public DateTime? CancelledUtc { get; set; }

    public string? StripeCustomerId { get; set; }

    public string? StripeSubscriptionId { get; set; }

    /// <summary>card or au_becs_debit.</summary>
    public string? PaymentMethodType { get; set; }

    /// <summary>For example "Visa ending 4242". Never a full number.</summary>
    public string? PaymentMethodLabel { get; set; }

    /// <summary>Stripe coupon holding an existing Zoho customer's price for 12 months after the cut-over.</summary>
    public string? LegacyCouponId { get; set; }

    public long? LegacyAmountOffCents { get; set; }

    public decimal? LegacyPercentOff { get; set; }

    public DateTime? LegacyPriceUntilUtc { get; set; }

    /// <summary>Last time the Kavanii sync job saw this practice in Kavanii's list.</summary>
    public DateTime? LastKavaniiSyncUtc { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>A Stripe webhook event already received, so each event id is handled once.</summary>
public sealed class StripeEvent
{
    public long Id { get; set; }

    public string EventId { get; set; } = "";

    public string Type { get; set; } = "";

    public DateTime ReceivedUtc { get; set; }

    public DateTime? ProcessedUtc { get; set; }

    /// <summary>What happened, in plain words. Never the event body.</summary>
    public string? Outcome { get; set; }
}

/// <summary>A pending <c>PUT /service/v1/practices/{id}/subscription</c> to Kavanii, retried until it's delivered.</summary>
public sealed class KavaniiOutbox
{
    public long Id { get; set; }

    public Guid PracticeId { get; set; }

    public string PayloadJson { get; set; } = "";

    public int Attempts { get; set; }

    public DateTime NextAttemptUtc { get; set; }

    public string? LastError { get; set; }

    public DateTime? LastAttemptUtc { get; set; }

    public DateTime? SentUtc { get; set; }

    public DateTime CreatedUtc { get; set; }
}

/// <summary>Small key/value store for values the app creates itself (for example the Stripe GST tax rate id).</summary>
public sealed class BillingSetting
{
    public string Key { get; set; } = "";

    public string? Value { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public const string GstTaxRateId = "Stripe:GstTaxRateId";
}

public static class BillingStatuses
{
    public const string Trial = "trial";
    public const string Active = "active";
    public const string PastDue = "past_due";
    public const string Cancelled = "cancelled";
    public const string TrialExpired = "trial_expired";

    public static readonly string[] All = [Trial, Active, PastDue, Cancelled, TrialExpired];

    /// <summary>Kavanii's list may use other spellings; anything unknown is treated as a trial.</summary>
    public static string FromKavanii(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "active" or "live" => Active,
        "past_due" or "pastdue" or "past due" or "unpaid" or "dunning" => PastDue,
        "cancelled" or "canceled" or "expired" => Cancelled,
        "trial_expired" or "trialexpired" => TrialExpired,
        _ => Trial,
    };

    /// <summary>Stripe subscription status to ours. Null = leave the account as it is (incomplete, paused).</summary>
    public static string? FromStripe(string? status) => status switch
    {
        "trialing" => Trial,
        "active" => Active,
        "past_due" or "unpaid" => PastDue,
        "canceled" => Cancelled,
        _ => null,
    };
}

public static class BillingIntervals
{
    public const string Month = "month";
    public const string Year = "year";

    public static bool IsValid(string? value) => value is Month or Year;
}

/// <summary>Customer numbers: ORG-000184.</summary>
public static class OrgNumbers
{
    public const string Prefix = "ORG-";

    public static string Format(long? number) => number is { } n ? $"{Prefix}{n:D6}" : "";

    /// <summary>"ORG-000184", "org-184" or "184" to 184.</summary>
    public static long? Parse(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) t = t[Prefix.Length..];
        return long.TryParse(t, out var n) && n > 0 ? n : null;
    }
}
