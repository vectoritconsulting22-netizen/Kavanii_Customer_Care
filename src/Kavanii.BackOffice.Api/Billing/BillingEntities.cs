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

    /// <summary>
    /// How the plan is priced (<see cref="Pricing.PricingModels"/>): per_practitioner today; per_resident is kept for aged
    /// care later and can't be chosen yet.
    /// </summary>
    public string PricingModel { get; set; } = Pricing.PricingModels.PerPractitioner;

    /// <summary>What one unit is called on screens, for example "practitioner" (later "resident").</summary>
    public string UnitLabel { get; set; } = Pricing.PricingModels.DefaultUnit(Pricing.PricingModels.PerPractitioner);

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
/// master record that Customer 360, trials and billing all hang off. Never deleted: a practice deleted in Kavanii is
/// marked <see cref="RemovedFromKavaniiUtc"/> and hidden instead.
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

    /// <summary>Number of practice locations, when known (active locations, from Kavanii's summary).</summary>
    public int? Locations { get; set; }

    /// <summary>The Stripe price on the subscription's plan item, as last seen (scheduled price moves use it).</summary>
    public string? StripePriceId { get; set; }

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

    /// <summary>
    /// When Kavanii first reported every onboarding step done (the strategy's "activated trial"). Recorded from 14 Dec 2026;
    /// trials before that have no value and count as unknown.
    /// </summary>
    public DateTime? ActivatedUtc { get; set; }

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
    /// A smaller plan (or monthly instead of annual) chosen to start at the next billing date (RD 6.5): Stripe's subscription
    /// schedule moves the price then. Cleared when it has happened or the practice cancels it.
    /// </summary>
    public string? ScheduledPlanCode { get; set; }

    public string? ScheduledInterval { get; set; }

    public DateTime? ScheduledChangeUtc { get; set; }

    /// <summary>Stripe's subscription schedule (sub_sched_...) holding the scheduled change.</summary>
    public string? StripeScheduleId { get; set; }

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

    /// <summary>The first moment the card on file no longer works (the start of the month after its expiry). Cards only.</summary>
    public DateTime? CardExpiresUtc { get; set; }

    /// <summary>
    /// Billing notices are never sent for this practice (test and QA practices). Set by staff; the notice log shows them
    /// as held back.
    /// </summary>
    public bool NoticesHeld { get; set; }

    public string? NoticesHeldReason { get; set; }

    /// <summary>Stripe coupon holding an existing Zoho customer's price for 12 months after the cut-over.</summary>
    public string? LegacyCouponId { get; set; }

    public long? LegacyAmountOffCents { get; set; }

    public decimal? LegacyPercentOff { get; set; }

    public DateTime? LegacyPriceUntilUtc { get; set; }

    // ---------- Move from Zoho Billing ----------

    /// <summary>The practice's old Zoho subscription id, as Kavanii holds it. Matches rows in the Zoho CSV imports. Reference only.</summary>
    public string? ZohoSubscriptionId { get; set; }

    /// <summary>
    /// Set when the account was moved from Zoho (it had a Zoho subscription, or a Zoho row was imported). Until it has a Stripe
    /// subscription, Kavanii asks the owner to add a card or direct debit, and Stripe's first charge is at the Zoho period end.
    /// </summary>
    public DateTime? MovedFromZohoUtc { get; set; }

    /// <summary>What Zoho charged each period, in cents including GST, from the subscriptions import. For staff only.</summary>
    public long? ZohoAmountCents { get; set; }

    /// <summary>Zoho's customer id for the practice, from the subscriptions import. Matches the customers, payments and credit notes files.</summary>
    public string? ZohoCustomerId { get; set; }

    /// <summary>Australian Business Number (11 digits, no spaces), from Zoho or typed in by staff.</summary>
    public string? Abn { get; set; }

    /// <summary>Where invoices are addressed: street, suburb, state, postcode and country, one per line.</summary>
    public string? BillingAddress { get; set; }

    /// <summary>Where invoices and payment notices are emailed, when it isn't the owner.</summary>
    public string? BillingEmail { get; set; }

    /// <summary>
    /// The practice's own ABN, address and email from its details in Kavanii (2026-12-09). Used on invoices and the billing
    /// profile whenever staff haven't typed one above: a value typed by staff always wins.
    /// </summary>
    public string? PracticeAbn { get; set; }

    /// <summary>The practice's address from Kavanii, one part per line. See <see cref="PracticeAbn"/>.</summary>
    public string? PracticeAddress { get; set; }

    /// <summary>The practice's email from Kavanii. See <see cref="PracticeAbn"/>.</summary>
    public string? PracticeEmail { get; set; }

    /// <summary>Last time the Kavanii sync job saw this practice in Kavanii's list.</summary>
    public DateTime? LastKavaniiSyncUtc { get; set; }

    /// <summary>
    /// When the sync found the practice deleted in Kavanii (gone from the list and its summary answers 404). A removed
    /// account is hidden everywhere by a query filter, but its history is kept; null again if the practice comes back.
    /// </summary>
    public DateTime? RemovedFromKavaniiUtc { get; set; }

    /// <summary>When the practice registered in Kavanii (its createdUtc). Null until the sync has read it.</summary>
    public DateTime? RegisteredUtc { get; set; }

    /// <summary>Active practitioners Kavanii last reported; a plan without a Stripe subscription is matched to it.</summary>
    public int? KavaniiPractitioners { get; set; }

    /// <summary>The plan chosen on the website when the trial started (contract 11). Not binding: Kavanii's plan page
    /// shows it pre-selected.</summary>
    public string? InterestedPlanCode { get; set; }

    // ---------- Lifecycle (contract 7) ----------

    /// <summary>When the current status began. The lifecycle job counts payment retries and the reactivated window from it.</summary>
    public DateTime? StatusChangedUtc { get; set; }

    /// <summary>The last day to pay while in grace_period (sent to Kavanii as graceEndsAt). Null otherwise.</summary>
    public DateTime? GraceEndsUtc { get; set; }

    /// <summary>The created time of the newest Stripe event applied, so an older event that arrives late is ignored.</summary>
    public DateTime? LastStripeEventUtc { get; set; }

    /// <summary>Why the status or plan is changing in this save, for the history. Not stored on the account.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string? ChangeReason { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// One change to an account's status or plan: what it was, what it became, who or what changed it and why. Written by the
/// database context whenever an account's status or plan changes, whatever made the change. Never edited.
/// </summary>
public sealed class SubscriptionChange
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>status or plan (<see cref="SubscriptionChangeFields"/>).</summary>
    public string Field { get; set; } = SubscriptionChangeFields.Status;

    public string? OldValue { get; set; }

    public string? NewValue { get; set; }

    /// <summary>A staff member's id, or stripe, job, kavanii or system (<see cref="SubscriptionChangeActors"/>).</summary>
    public string ChangedBy { get; set; } = SubscriptionChangeActors.System;

    /// <summary>The staff member's name, when a person made the change.</summary>
    public string? ChangedByName { get; set; }

    public string? Reason { get; set; }

    public DateTime ChangedUtc { get; set; }
}

public static class SubscriptionChangeFields
{
    public const string Status = "status";
    public const string Plan = "plan";


    /// <summary>The plan price, moved by a scheduled price move (Phase 3).</summary>
    public const string Price = "price";

    /// <summary>A plan change scheduled for the next billing date: "PLAN|interval|effective (ISO)", empty when cleared.</summary>
    public const string Scheduled = "scheduled";

    /// <summary>The practice chose a plan in Kavanii (a Stripe subscription was made): "PLAN|interval|starts (ISO)".</summary>
    public const string Subscribed = "subscribed";
}

public static class SubscriptionChangeActors
{
    public const string Stripe = "stripe";
    public const string Job = "job";
    public const string Kavanii = "kavanii";
    public const string System = "system";
}

/// <summary>Who is changing accounts in the current unit of work, for <see cref="SubscriptionChange"/> rows.</summary>
public sealed record SubscriptionChangeActor(string By, string? Name = null, string? Reason = null)
{
    public static readonly SubscriptionChangeActor System = new(SubscriptionChangeActors.System);

    public static SubscriptionChangeActor Staff(System.Security.Claims.ClaimsPrincipal user, string? reason = null) =>
        new(user.FindFirst(Security.StaffClaims.Subject)?.Value ?? "staff", user.FindFirst(Security.StaffClaims.Name)?.Value, reason);
}

/// <summary>
/// A difference between what the Back Office holds and what Stripe holds for an account, found by the daily check. Staff
/// review it; nothing is changed automatically. Closed by staff, or by the check once the two agree again.
/// </summary>
public sealed class StripeMismatch
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>status, plan, period-end or subscription (<see cref="StripeMismatchFields"/>).</summary>
    public string Field { get; set; } = "";

    public string? BackOfficeValue { get; set; }

    public string? StripeValue { get; set; }

    public DateTime FoundUtc { get; set; }

    public DateTime LastSeenUtc { get; set; }

    public DateTime? ResolvedUtc { get; set; }

    /// <summary>A staff member's name, or "check" when the two came back into line.</summary>
    public string? ResolvedBy { get; set; }

    public string? ResolutionNote { get; set; }
}

public static class StripeMismatchFields
{
    public const string Status = "status";
    public const string Plan = "plan";
    public const string PeriodEnd = "period-end";
    public const string Subscription = "subscription";
}

/// <summary>Trial AI credits staff asked Kavanii to add (contract 7.4). The reference makes a retry safe.</summary>
public sealed class TrialCreditGrant
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    public Guid PracticeId { get; set; }

    public int Credits { get; set; }

    public string Reason { get; set; } = "";

    /// <summary>bo-grant-&lt;32 hex&gt;. Unique. Kavanii adds the credits once per reference.</summary>
    public string Reference { get; set; } = "";

    /// <summary>sending, granted, duplicate, not-on-trial or failed (<see cref="TrialCreditOutcomes"/>).</summary>
    public string Outcome { get; set; } = TrialCreditOutcomes.Sending;

    /// <summary>The practice's AI credit balance after the grant, as Kavanii reported it.</summary>
    public int? Balance { get; set; }

    public string? Error { get; set; }

    public string? StaffId { get; set; }

    public string? StaffName { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public static class TrialCreditOutcomes
{
    public const string Sending = "sending";
    public const string Granted = "granted";
    public const string Duplicate = "duplicate";
    public const string NotOnTrial = "not-on-trial";
    public const string Failed = "failed";
}

/// <summary>
/// An invoice Zoho Billing issued before the move, loaded from Zoho's invoices CSV export. Read-only history: never charged,
/// changed or sent again. Shown with the practice's Stripe invoices as "From Zoho".
/// </summary>
public sealed class ImportedInvoice
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>"zoho".</summary>
    public string Source { get; set; } = "zoho";

    public string Number { get; set; } = "";

    public DateTime Date { get; set; }

    public long TotalIncGstCents { get; set; }

    /// <summary>paid, open, void or overdue, from Zoho's status.</summary>
    public string Status { get; set; } = "";

    /// <summary>invoice or credit-note (<see cref="ImportedDocumentKinds"/>).</summary>
    public string Kind { get; set; } = ImportedDocumentKinds.Invoice;

    /// <summary>
    /// For an invoice, what was still owed when it was exported; for a credit note, the credit not yet used. Cents, including GST.
    /// </summary>
    public long BalanceCents { get; set; }

    public DateTime ImportedUtc { get; set; }
}

public static class ImportedDocumentKinds
{
    public const string Invoice = "invoice";
    public const string CreditNote = "credit-note";
}

/// <summary>A payment taken by the old billing system (Zoho), kept as read-only history for reconciliation.</summary>
public sealed class ImportedPayment
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>"zoho".</summary>
    public string Source { get; set; } = "zoho";

    /// <summary>The payment number (or id) in the old system.</summary>
    public string Number { get; set; } = "";

    public DateTime Date { get; set; }

    public long AmountCents { get; set; }

    /// <summary>For example "Credit Card" or "Bank Transfer", as the old system called it.</summary>
    public string? Mode { get; set; }

    /// <summary>The invoice numbers the payment was applied to, comma-separated, when the export says.</summary>
    public string? InvoiceNumbers { get; set; }

    public DateTime ImportedUtc { get; set; }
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

/// <summary>
/// The 11 subscription statuses (contract 7.1, decision D1). The Back Office decides the status; Kavanii decides what the
/// practice can do with it.
/// </summary>
public static class BillingStatuses
{
    public const string PendingActivation = "pending_activation";
    public const string Trial = "trial";
    public const string TrialExtended = "trial_extended";
    public const string TrialExpired = "trial_expired";
    public const string Active = "active";
    public const string PastDue = "past_due";
    public const string GracePeriod = "grace_period";
    public const string Suspended = "suspended";
    public const string CancellationScheduled = "cancellation_scheduled";
    public const string Cancelled = "cancelled";
    public const string Reactivated = "reactivated";

    public static readonly string[] All =
    [
        PendingActivation, Trial, TrialExtended, TrialExpired, Active, PastDue, GracePeriod, Suspended,
        CancellationScheduled, Cancelled, Reactivated,
    ];

    /// <summary>On a trial (Kavanii gives trial access). Usable in database queries with Contains.</summary>
    public static readonly string[] TrialStatuses = [PendingActivation, Trial, TrialExtended];

    /// <summary>Paying, or expected to pay (counted in MRR). Usable in database queries with Contains.</summary>
    public static readonly string[] PayingStatuses = [Active, PastDue, GracePeriod, CancellationScheduled, Reactivated];

    /// <summary>Owing money: Stripe is retrying or the last days to pay.</summary>
    public static readonly string[] OverdueStatuses = [PastDue, GracePeriod];

    /// <summary>Ended: no access beyond what Kavanii gives a suspended practice.</summary>
    public static readonly string[] EndedStatuses = [TrialExpired, Suspended, Cancelled];

    public static bool IsTrial(string? status) => TrialStatuses.Contains(status);

    public static bool IsPaying(string? status) => PayingStatuses.Contains(status);

    public static bool IsOverdue(string? status) => OverdueStatuses.Contains(status);

    /// <summary>Plain-English names for staff.</summary>
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [PendingActivation] = "Waiting for email confirmation",
        [Trial] = "On trial",
        [TrialExtended] = "Trial extended",
        [TrialExpired] = "Trial ended",
        [Active] = "Paying",
        [PastDue] = "Payment overdue",
        [GracePeriod] = "Last days to pay",
        [Suspended] = "Suspended for non-payment",
        [CancellationScheduled] = "Cancelling at period end",
        [Cancelled] = "Cancelled",
        [Reactivated] = "Paying again",
    };

    public static string Label(string? status) =>
        status is not null && Labels.TryGetValue(status, out var label) ? label : status ?? "None";

    /// <summary>
    /// Any stored or received spelling to one of ours: older words (live, canceled, in_trial ...) are mapped, and anything
    /// unknown is treated as a trial.
    /// </summary>
    public static string FromKavanii(string? value) => Normalise(value) ?? Trial;

    /// <summary>One of ours for a known spelling (old or new), otherwise null.</summary>
    public static string? Normalise(string? value) => (value ?? "").Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_') switch
    {
        "pending_activation" or "pending" or "unconfirmed" => PendingActivation,
        "trial" or "in_trial" or "trialing" => Trial,
        "trial_extended" => TrialExtended,
        "trial_expired" or "trialexpired" => TrialExpired,
        "active" or "live" or "paid" => Active,
        "past_due" or "pastdue" or "dunning" or "payment_due" => PastDue,
        "grace_period" or "grace" or "unpaid" => GracePeriod,
        "suspended" or "paused" => Suspended,
        "cancellation_scheduled" or "non_renewing" => CancellationScheduled,
        "cancelled" or "canceled" or "expired" => Cancelled,
        "reactivated" => Reactivated,
        _ => null,
    };

    /// <summary>
    /// Stripe subscription status to ours, given the account's current status (so a late or repeated event can't move it
    /// backwards). Null = leave the account as it is (incomplete, paused).
    /// </summary>
    public static string? FromStripe(string? status, string? current = null, bool cancelAtPeriodEnd = false) => status switch
    {
        "trialing" => current == TrialExtended ? TrialExtended : Trial,
        "active" when cancelAtPeriodEnd => CancellationScheduled,
        "active" => current is Suspended or Cancelled or Reactivated ? Reactivated : Active,
        // Stripe is still retrying. Once retries are done (or grace has run out) the status doesn't go back.
        "past_due" => current is GracePeriod or Suspended ? current : PastDue,
        // Stripe has finished retrying.
        "unpaid" => current is Suspended ? Suspended : GracePeriod,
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
