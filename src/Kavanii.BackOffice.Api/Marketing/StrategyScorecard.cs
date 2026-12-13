using System.Globalization;
using Kavanii.BackOffice.Api.Analytics;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Visitors;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// The strategy scorecard (Growth → Results & analytics → Scorecard): the marketing strategy's KPIs with target, actual,
// trend and status; the marketing cost ledger that makes CAC more than ads; the planned channel mix against what was
// spent and won; the roadmap checklist; and the go/no-go gates that hold spend while a check fails.
// Strategy approved 13 Dec 2026 (D1–D6): 300 paying practices and about $33,000 MRR by December 2027.

// ---------- Entities ----------

/// <summary>The scorecard's targets (one row, Id 1). Defaults are the strategy's starting assumptions.</summary>
public sealed class ScorecardTargets
{
    public int Id { get; set; } = 1;
    public decimal TargetMrrDollars { get; set; } = ScorecardDefaults.TargetMrrDollars;
    public decimal VisitorToTrialPercent { get; set; } = ScorecardDefaults.VisitorToTrialPercent;
    public decimal ActivationPercent { get; set; } = ScorecardDefaults.ActivationPercent;
    public decimal TrialToPaidPercent { get; set; } = ScorecardDefaults.TrialToPaidPercent;
    public decimal CostPerTrialMaxDollars { get; set; } = ScorecardDefaults.CostPerTrialMaxDollars;
    public decimal CacMaxDollars { get; set; } = ScorecardDefaults.CacMaxDollars;
    public decimal PaybackMaxMonths { get; set; } = ScorecardDefaults.PaybackMaxMonths;
    public decimal MonthlyChurnMaxPercent { get; set; } = ScorecardDefaults.MonthlyChurnMaxPercent;
    public decimal NrrMinPercent { get; set; } = ScorecardDefaults.NrrMinPercent;
    public decimal CreditRevenuePerPracticeDollars { get; set; } = ScorecardDefaults.CreditRevenuePerPracticeDollars;
    public decimal SalesLedLeadToDemoPercent { get; set; } = ScorecardDefaults.SalesLedLeadToDemoPercent;
    public int SalesLedMinPractitioners { get; set; } = ScorecardDefaults.SalesLedMinPractitioners;
    public string? UpdatedBy { get; set; }
    public DateTime? UpdatedUtc { get; set; }
}

/// <summary>A marketing or sales cost that isn't ad spend (agency, content, tools, events, a share of salaries), by month.</summary>
public sealed class MarketingCostEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The first day of the month the cost belongs to.</summary>
    public DateOnly Month { get; set; }

    /// <summary>A <see cref="StrategyChannelPlan"/> key, or "general" when it isn't one channel's.</summary>
    public string Channel { get; set; } = MarketingCostChannels.General;

    /// <summary>One of <see cref="MarketingCostKinds"/>.</summary>
    public string Kind { get; set; } = MarketingCostKinds.Other;

    /// <summary>AUD, ex GST.</summary>
    public decimal AmountDollars { get; set; }

    public string? Note { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
}

/// <summary>One channel in the planned mix: its share of effort and monthly budget, and how its results are found.</summary>
public sealed class StrategyChannelPlan
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public decimal SharePercent { get; set; }
    public decimal? MonthlyBudgetDollars { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>A roadmap or 90-day plan item: what, which phase, who, by when, and where it's at.</summary>
public sealed class RoadmapItem
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>1 Foundations, 2 EOFY switch push, 3 Claim everything, 4 Evenings back.</summary>
    public int Phase { get; set; } = 1;

    public string Title { get; set; } = "";
    public string? Owner { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? DueDate { get; set; }

    /// <summary>One of <see cref="RoadmapStatuses"/>.</summary>
    public string Status { get; set; } = RoadmapStatuses.NotStarted;

    public string? Note { get; set; }
    public int SortOrder { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>A go/no-go check: a KPI must reach a threshold by a date before the next phase's budget goes in.</summary>
public sealed class StrategyGate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>A scorecard KPI key (<see cref="ScorecardKpis"/>).</summary>
    public string Kpi { get; set; } = ScorecardKpis.Activation;

    /// <summary>The value the KPI must reach (at least for "up" KPIs, at most for "down" ones).</summary>
    public decimal Threshold { get; set; }

    public DateOnly CheckDate { get; set; }

    /// <summary>The phase this gate opens (2, 3 or 4).</summary>
    public int OpensPhase { get; set; }

    /// <summary>Null (decided by the numbers), "go" (passed by a person despite the numbers) or "hold".</summary>
    public string? Decision { get; set; }

    public string? DecisionNote { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
}

public static class MarketingCostKinds
{
    public const string Agency = "agency";
    public const string Content = "content";
    public const string Tools = "tools";
    public const string Events = "events";
    public const string Sponsorship = "sponsorship";
    public const string Salary = "salary";
    public const string AdsOther = "ads-other";
    public const string Other = "other";
    public static readonly string[] All = [Agency, Content, Tools, Events, Sponsorship, Salary, AdsOther, Other];

    /// <summary>Counted with ad spend in cost per trial (the strategy: "ad spend and agency cost ÷ trials").</summary>
    public static readonly string[] TrialCost = [Agency, AdsOther];

    public static string Label(string kind) => kind switch
    {
        Agency => "Agency or contractor",
        Content => "Content and design",
        Tools => "Tools and data",
        Events => "Events and webinars",
        Sponsorship => "Association sponsorship",
        Salary => "Salary share (marketing and sales)",
        AdsOther => "Ads not imported",
        _ => "Other",
    };
}

public static class MarketingCostChannels
{
    public const string General = "general";
}

public static class RoadmapStatuses
{
    public const string NotStarted = "not-started";
    public const string InProgress = "in-progress";
    public const string Done = "done";
    public const string Blocked = "blocked";
    public static readonly string[] All = [NotStarted, InProgress, Done, Blocked];
}

public static class ScorecardKpis
{
    public const string Customers = "customers";
    public const string Mrr = "mrr";
    public const string VisitorToTrial = "visitorToTrial";
    public const string Activation = "activation";
    public const string TrialToPaid = "trialToPaid";
    public const string CostPerTrial = "costPerTrial";
    public const string Cac = "cac";
    public const string Payback = "payback";
    public const string Churn = "churn";
    public const string Nrr = "nrr";
    public const string CreditRevenue = "creditRevenue";
    public const string SalesLedLeadToDemo = "salesLedLeadToDemo";
    public const string Nps = "nps";

    public static readonly string[] All =
        [Customers, Mrr, VisitorToTrial, Activation, TrialToPaid, CostPerTrial, Cac, Payback, Churn, Nrr, CreditRevenue, SalesLedLeadToDemo];

    /// <summary>"up": higher is better; "down": lower is better.</summary>
    public static string Direction(string kpi) => kpi is CostPerTrial or Cac or Payback or Churn ? "down" : "up";

    public static string Label(string kpi) => kpi switch
    {
        Customers => "Paying practices",
        Mrr => "MRR",
        VisitorToTrial => "Visitor to trial",
        Activation => "Trial activation (5 steps in 7 days)",
        TrialToPaid => "Trial to paying",
        CostPerTrial => "Cost per trial",
        Cac => "Customer acquisition cost (CAC)",
        Payback => "CAC payback",
        Churn => "Monthly logo churn",
        Nrr => "Net revenue retention (12 months)",
        CreditRevenue => "Credit revenue per practice",
        SalesLedLeadToDemo => "Lead to demo (sales-led)",
        Nps => "Net promoter score",
        _ => kpi,
    };

    /// <summary>count, money, percent or months.</summary>
    public static string Unit(string kpi) => kpi switch
    {
        Customers => "count",
        Mrr or CostPerTrial or Cac or CreditRevenue => "money",
        Payback => "months",
        Nps => "score",
        _ => "percent",
    };
}

public static class ScorecardDefaults
{
    public const decimal TargetMrrDollars = 33_000m;
    public const decimal VisitorToTrialPercent = 2m;
    public const decimal ActivationPercent = 60m;
    public const decimal TrialToPaidPercent = 20m;
    public const decimal CostPerTrialMaxDollars = 150m;
    public const decimal CacMaxDollars = 750m;
    public const decimal PaybackMaxMonths = 7m;
    public const decimal MonthlyChurnMaxPercent = 1.5m;
    public const decimal NrrMinPercent = 105m;
    public const decimal CreditRevenuePerPracticeDollars = 15m;
    public const decimal SalesLedLeadToDemoPercent = 30m;
    public const int SalesLedMinPractitioners = 5;

    /// <summary>Activation is counted for trials that started on or after this day (D5: older trials are unknown).</summary>
    public static readonly DateTime ActivationTrackedFromUtc = new(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Days a trial has to finish the onboarding steps to count as activated.</summary>
    public const int ActivationDays = 7;

    /// <summary>The strategy's channel mix (share of effort).</summary>
    public static readonly (string Key, string Label, decimal Share)[] Channels =
    [
        ("website-seo", "Website and SEO", 25), ("content", "Content and education", 15), ("paid-search", "Paid search", 20),
        ("paid-social", "Paid social", 10), ("partnerships", "Partnerships", 10), ("referral", "Referral program", 5),
        ("migration", "Migration-led selling", 10), ("events", "Events and webinars", 5),
    ];

    /// <summary>Which attribution channels and ad platforms a plan channel's results and spend come from.</summary>
    public static (string[] Attribution, string[] Platforms) Sources(string planKey) => planKey switch
    {
        "website-seo" => ([AttributionChannels.Organic, AttributionChannels.Direct], []),
        "paid-search" => ([AttributionChannels.Paid], [AdPlatforms.GoogleAds, AdPlatforms.Microsoft]),
        "paid-social" => ([AttributionChannels.Social], [AdPlatforms.Meta, AdPlatforms.LinkedIn]),
        "referral" => ([AttributionChannels.Referral], []),
        _ => ([], []),
    };

    /// <summary>The strategy's 12-month roadmap and first-90-day plan, from January 2027.</summary>
    public static readonly (int Phase, string Title, string Start, string Due)[] Roadmap =
    [
        (1, "Connect Back Office integrations, load the Brand kit, set the Growth target and lead scoring", "2027-01-04", "2027-01-15"),
        (1, "Decide the pricing questions (KAV107 price, 15+ practitioner plan, card at sign-up)", "2027-01-04", "2027-01-15"),
        (1, "Website chat on every page; knowledge articles for pricing, migration and claiming", "2027-01-11", "2027-01-29"),
        (1, "Publish the first 20 pages (disciplines, funders, competitor alternatives, pricing, migration, security, AI notes)", "2027-01-11", "2027-02-12"),
        (1, "Trial onboarding sequence in Engage (day 0, 1, 3, 7, 12) tied to the 5 setup steps", "2027-01-18", "2027-02-12"),
        (1, "Paid search test at $3,000 a month on competitor-alternative and discipline terms", "2027-01-25", "2027-02-26"),
        (1, "Approach APA, OTA, Speech Pathology Australia, ESSA and APS for member offers", "2027-02-08", "2027-03-12"),
        (1, "Referral program and NPS link live in the Back Office", "2027-02-22", "2027-03-26"),
        (1, "Review actual funnel rates and reset the Growth target", "2027-03-22", "2027-03-31"),
        (2, "Free migration offer live with a named migration contact", "2027-04-01", "2027-04-16"),
        (2, "Competitor-alternative campaigns (search and switching pages)", "2027-04-01", "2027-06-30"),
        (2, "Two association partners signed with member codes", "2027-04-01", "2027-05-31"),
        (2, "EOFY switch campaign: annual prepay offer and first month free if live by 1 July", "2027-04-15", "2027-06-30"),
        (3, "Funder-focused content (Medicare, DVA, WorkCover, CTP)", "2027-07-01", "2027-09-30"),
        (3, "Free claiming check offer for multi-funder practices", "2027-07-01", "2027-08-31"),
        (3, "Conference stands (2–3 a year)", "2027-07-01", "2027-09-30"),
        (3, "Scale the channels with the lowest cost per paying practice", "2027-07-01", "2027-09-30"),
        (4, "AI notes campaign (\"Evenings back\") and Kavanii IQ demos", "2027-10-01", "2027-12-15"),
        (4, "Customer stories from promoters (NPS 9–10)", "2027-10-01", "2027-12-15"),
        (4, "Upsell plan changes and annual prepay to existing practices", "2027-10-01", "2027-12-15"),
        (4, "Plan year 2 and reset the Growth target", "2027-11-15", "2027-12-17"),
    ];

    /// <summary>The roadmap's go/no-go checks.</summary>
    public static readonly (string Name, string Kpi, decimal Threshold, string CheckDate, int OpensPhase)[] Gates =
    [
        ("Activation check", ScorecardKpis.Activation, 60m, "2027-03-31", 2),
        ("CAC check", ScorecardKpis.Cac, 750m, "2027-06-30", 3),
        ("Churn check", ScorecardKpis.Churn, 1.5m, "2027-09-30", 4),
    ];

    public static string PhaseLabel(int phase) => phase switch
    {
        1 => "1. Foundations (Jan–Mar 2027)",
        2 => "2. EOFY switch push (Apr–Jun 2027)",
        3 => "3. Claim everything (Jul–Sep 2027)",
        4 => "4. Evenings back (Oct–Dec 2027)",
        _ => $"Phase {phase}",
    };
}

// ---------- EF configuration ----------

public sealed class ScorecardTargetsConfiguration : IEntityTypeConfiguration<ScorecardTargets>
{
    public void Configure(EntityTypeBuilder<ScorecardTargets> e)
    {
        e.ToTable("MarketingScorecardTargets");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        foreach (var p in typeof(ScorecardTargets).GetProperties().Where(p => p.PropertyType == typeof(decimal)))
            e.Property(p.Name).HasPrecision(12, 2);
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

public sealed class MarketingCostEntryConfiguration : IEntityTypeConfiguration<MarketingCostEntry>
{
    public void Configure(EntityTypeBuilder<MarketingCostEntry> e)
    {
        e.ToTable("MarketingCostEntries");
        e.HasKey(x => x.Id);
        e.Property(x => x.Channel).HasMaxLength(40);
        e.Property(x => x.Kind).HasMaxLength(40);
        e.Property(x => x.AmountDollars).HasPrecision(12, 2);
        e.Property(x => x.Note).HasMaxLength(500);
        e.Property(x => x.CreatedBy).HasMaxLength(200);
        e.HasIndex(x => x.Month);
    }
}

public sealed class StrategyChannelPlanConfiguration : IEntityTypeConfiguration<StrategyChannelPlan>
{
    public void Configure(EntityTypeBuilder<StrategyChannelPlan> e)
    {
        e.ToTable("MarketingChannelPlan");
        e.HasKey(x => x.Key);
        e.Property(x => x.Key).HasMaxLength(40);
        e.Property(x => x.Label).HasMaxLength(100);
        e.Property(x => x.SharePercent).HasPrecision(6, 2);
        e.Property(x => x.MonthlyBudgetDollars).HasPrecision(12, 2);
    }
}

public sealed class RoadmapItemConfiguration : IEntityTypeConfiguration<RoadmapItem>
{
    public void Configure(EntityTypeBuilder<RoadmapItem> e)
    {
        e.ToTable("MarketingRoadmapItems");
        e.HasKey(x => x.Id);
        e.Property(x => x.Title).HasMaxLength(300);
        e.Property(x => x.Owner).HasMaxLength(200);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.Note).HasMaxLength(1000);
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

public sealed class StrategyGateConfiguration : IEntityTypeConfiguration<StrategyGate>
{
    public void Configure(EntityTypeBuilder<StrategyGate> e)
    {
        e.ToTable("MarketingStrategyGates");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.Kpi).HasMaxLength(40);
        e.Property(x => x.Threshold).HasPrecision(12, 2);
        e.Property(x => x.Decision).HasMaxLength(10);
        e.Property(x => x.DecisionNote).HasMaxLength(500);
        e.Property(x => x.DecidedBy).HasMaxLength(200);
    }
}

// ---------- DTOs ----------

public sealed record ScorecardPoint(string Month, string Label, bool Partial, decimal? Value);

/// <param name="Status">met, close (within 20% of target), off, or no-data.</param>
public sealed record ScorecardKpi(string Key, string Label, string Unit, string Direction, decimal? Target, decimal? Actual,
    string Status, string Window, string HowMeasured, string? Detail, string Link, IReadOnlyList<ScorecardPoint> Trend);

/// <summary>This month's funnel against what the target needs a month.</summary>
public sealed record ScorecardFunnelStage(string Key, string Label, int ThisMonth, decimal? NeededPerMonth, decimal? DueByNow);

/// <param name="Status">passed (a person said go), met, watch (before the date, not met yet), missed, or held (a person said hold).</param>
public sealed record ScorecardGate(Guid Id, string Name, string Kpi, string KpiLabel, string Unit, string Direction, decimal Threshold,
    DateOnly CheckDate, int OpensPhase, string OpensPhaseLabel, decimal? Actual, string Status, string? Decision, string? DecisionNote,
    string? DecidedBy, DateTime? DecidedUtc);

public sealed record ScorecardRoadmapItem(Guid Id, int Phase, string PhaseLabel, string Title, string? Owner, DateOnly? StartDate,
    DateOnly? DueDate, string Status, bool Overdue, string? Note, string? UpdatedBy, DateTime UpdatedUtc);

public sealed record ScorecardChannel(string Key, string Label, decimal PlannedShare, decimal? MonthlyBudget, decimal Spend,
    decimal SpendShare, int? Leads, int? Customers, decimal? CostPerCustomer, string? Mapping);

public sealed record ScorecardCost(Guid Id, DateOnly Month, string Channel, string ChannelLabel, string Kind, string KindLabel,
    decimal Amount, string? Note, string CreatedBy, DateTime CreatedUtc);

public sealed record ScorecardTargetsDto(decimal TargetMrrDollars, decimal VisitorToTrialPercent, decimal ActivationPercent,
    decimal TrialToPaidPercent, decimal CostPerTrialMaxDollars, decimal CacMaxDollars, decimal PaybackMaxMonths,
    decimal MonthlyChurnMaxPercent, decimal NrrMinPercent, decimal CreditRevenuePerPracticeDollars,
    decimal SalesLedLeadToDemoPercent, int SalesLedMinPractitioners, bool Saved, string? UpdatedBy, DateTime? UpdatedUtc);

public sealed record ScorecardHold(bool Holding, string? Reason, IReadOnlyList<string> Gates);

public sealed record ScorecardDto(DateTime GeneratedUtc, string Window, int TargetCustomers, DateOnly TargetDate,
    string TargetStatus, ScorecardTargetsDto Targets, IReadOnlyList<ScorecardKpi> Kpis, IReadOnlyList<ScorecardFunnelStage> Funnel,
    IReadOnlyList<ScorecardGate> Gates, ScorecardHold Hold, IReadOnlyList<ScorecardRoadmapItem> Roadmap,
    IReadOnlyList<ScorecardChannel> Channels, bool ChannelPlanSaved, IReadOnlyList<string> Notes);

public sealed record ScorecardSummaryDto(int ActiveCustomers, int TargetCustomers, decimal? Mrr, decimal TargetMrr, int Met, int Off,
    int NoData, ScorecardHold Hold, IReadOnlyList<ScorecardKpi> Attention);

public sealed record ScorecardTargetsRequest(decimal? TargetMrrDollars, decimal? VisitorToTrialPercent, decimal? ActivationPercent,
    decimal? TrialToPaidPercent, decimal? CostPerTrialMaxDollars, decimal? CacMaxDollars, decimal? PaybackMaxMonths,
    decimal? MonthlyChurnMaxPercent, decimal? NrrMinPercent, decimal? CreditRevenuePerPracticeDollars,
    decimal? SalesLedLeadToDemoPercent, int? SalesLedMinPractitioners);

public sealed record MarketingCostRequest(string? Month, string? Channel, string? Kind, decimal? Amount, string? Note);

public sealed record ChannelPlanRequest(List<ChannelPlanRow>? Channels);

public sealed record ChannelPlanRow(string? Key, string? Label, decimal? SharePercent, decimal? MonthlyBudgetDollars);

public sealed record RoadmapItemRequest(int? Phase, string? Title, string? Owner, DateOnly? StartDate, DateOnly? DueDate, string? Status,
    string? Note);

public sealed record GateRequest(decimal? Threshold, DateOnly? CheckDate, string? Decision, string? Note, bool? ClearDecision);

// ---------- Rules (plain arithmetic, tested directly) ----------

public static class ScorecardRules
{
    /// <summary>Within this share of the target counts as "close".</summary>
    public const decimal CloseShare = 0.2m;

    public static decimal? Percent(decimal part, decimal whole) => whole <= 0 ? null : Math.Round(part * 100m / whole, 1);

    public static decimal? Per(decimal amount, decimal count) => count <= 0 ? null : Math.Round(amount / count, 2);

    /// <summary>met, close or off against the target in the KPI's direction; no-data when either is missing.</summary>
    public static string Status(string direction, decimal? actual, decimal? target)
    {
        if (actual is not { } a || target is not { } t) return "no-data";
        if (direction == "down")
        {
            if (a <= t) return "met";
            return t > 0 && a <= t * (1 + CloseShare) ? "close" : "off";
        }
        if (a >= t) return "met";
        return a >= t * (1 - CloseShare) ? "close" : "off";
    }

    /// <summary>Whether a value meets a gate threshold in the KPI's direction.</summary>
    public static bool Meets(string kpi, decimal value, decimal threshold) =>
        ScorecardKpis.Direction(kpi) == "down" ? value <= threshold : value >= threshold;

    /// <summary>A gate's status on a day from its KPI value and any decision a person recorded.</summary>
    public static string GateStatus(StrategyGate gate, decimal? actual, DateOnly today)
    {
        if (gate.Decision == "go") return "passed";
        if (gate.Decision == "hold") return "held";
        if (actual is { } a && Meets(gate.Kpi, a, gate.Threshold)) return "met";
        return today > gate.CheckDate ? "missed" : "watch";
    }

    /// <summary>
    /// Spend is held when any gate's check date has passed without it being met (or a person chose hold). The strategy:
    /// "If a check fails, hold spend at the current level and fix that stage first."
    /// </summary>
    public static ScorecardHold Hold(IReadOnlyList<ScorecardGate> gates)
    {
        var failing = gates.Where(g => g.Status is "missed" or "held").OrderBy(g => g.CheckDate).ToList();
        if (failing.Count == 0) return new ScorecardHold(false, null, []);
        var first = failing[0];
        var reason = $"{first.Name} {(first.Status == "held" ? "is on hold" : "was missed")}: {first.KpiLabel.ToLowerInvariant()} " +
                     $"{(first.Actual is { } a ? Format(first.Unit, a) : "has no data")} against " +
                     $"{(first.Direction == "down" ? "at most" : "at least")} {Format(first.Unit, first.Threshold)}. " +
                     "Hold spend at the current level and fix that stage before adding budget.";
        return new ScorecardHold(true, reason, failing.Select(g => g.Name).ToList());
    }

    public static string Format(string unit, decimal value) => unit switch
    {
        "money" => "$" + value.ToString("N0", CultureInfo.InvariantCulture),
        "percent" => value.ToString("0.#", CultureInfo.InvariantCulture) + "%",
        "months" => value.ToString("0.#", CultureInfo.InvariantCulture) + " months",
        _ => value.ToString("N0", CultureInfo.InvariantCulture),
    };

    /// <summary>Months a customer takes to pay back what it cost to win: CAC ÷ monthly revenue per practice.</summary>
    public static decimal? Payback(decimal? cac, decimal? arpa) =>
        cac is { } c && arpa is > 0 ? Math.Round(c / arpa.Value, 1) : null;

    /// <summary>NRR: what the practices paying at the start pay at the end, over what they paid at the start.</summary>
    public static decimal? Nrr(IReadOnlyDictionary<Guid, long> startMrr, IReadOnlyDictionary<Guid, long> endMrr)
    {
        var start = startMrr.Values.Sum();
        if (start <= 0) return null;
        var retained = startMrr.Keys.Sum(id => endMrr.GetValueOrDefault(id));
        return Math.Round(retained * 100m / start, 1);
    }

    /// <summary>Activated within the window: every onboarding step done no later than the given days after the trial started.</summary>
    public static bool ActivatedInTime(DateTime trialStarted, DateTime? activated, int days) =>
        activated is { } a && a <= trialStarted.AddDays(days);
}

// ---------- Service ----------

public sealed class ScorecardService(BackOfficeDbContext db)
{
    /// <summary>Rates and costs use the last full months; the trend shows this many full months plus the one in progress.</summary>
    public const int WindowMonths = 3, TrendMonths = 6;

    public static readonly string[] Notes =
    [
        "Rates and costs use the last 3 full months; customers and MRR are today's. Each trend shows 6 full months and this one so far.",
        "Activation counts trials that started from 14 Dec 2026, when the Back Office began recording when all 5 setup steps were done; " +
        "older trials are unknown.",
        "Cost per trial is ad spend plus agency and unimported ad costs from the cost ledger, over trials. CAC is all ad spend and every " +
        "ledger cost over new paying practices: add salaries, content, tools and events to the ledger or CAC will look too low.",
        "MRR, churn and NRR come from the Revenue snapshots (Sydney months). Credit revenue is wallet purchases ex GST, less refunds.",
        "Targets are starting assumptions from the strategy. Reset them from the actual rates after the first 90 days.",
    ];

    public async Task<ScorecardTargets> TargetsAsync(CancellationToken ct) =>
        await db.Set<ScorecardTargets>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct) ?? new ScorecardTargets();

    private sealed record Account(Guid Id, Guid PracticeId, string Status, DateTime? TrialStartedUtc, DateTime? TrialEndsUtc,
        DateTime? FirstPaidUtc, DateTime? ActivatedUtc);

    private sealed record Month(DateTime Key, DateTime StartUtc, DateTime EndUtc, DateOnly FirstDay, DateOnly LastDay, bool Partial);

    public async Task<ScorecardDto> BuildAsync(DateTime now, CancellationToken ct)
    {
        var saved = await db.Set<ScorecardTargets>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct);
        var t = saved ?? new ScorecardTargets();
        GrowthTargetDto? growth = null;
        try { growth = await new GrowthTargetService(db).BuildAsync(now, ct); }
        catch (InvalidOperationException) { /* no forecast assumptions yet */ }
        var growthRow = await db.Set<GrowthTarget>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct) ?? new GrowthTarget();

        // Months: 6 full months and this one (Sydney calendar, as Revenue uses).
        var current = RevenueMonths.Of(now);
        var months = new List<Month>();
        for (var m = current.AddMonths(-TrendMonths); m <= current; m = m.AddMonths(1))
        {
            var start = RevenueMonths.StartUtc(m);
            var end = RevenueMonths.StartUtc(m.AddMonths(1));
            var first = DateOnly.FromDateTime(m);
            months.Add(new Month(m, start, end, first, first.AddMonths(1).AddDays(-1), m == current));
        }
        var window = months.Where(m => !m.Partial).TakeLast(WindowMonths).ToList();
        var windowLabel = $"{window[0].Key.ToString("MMM yyyy", CultureInfo.InvariantCulture)} – " +
                          $"{window[^1].Key.ToString("MMM yyyy", CultureInfo.InvariantCulture)}";
        var from = months[0];

        // Data, read once.
        var accounts = await db.BillingAccounts.AsNoTracking()
            .Select(a => new Account(a.Id, a.PracticeId, a.Status, a.TrialStartedUtc, a.TrialEndsUtc, a.FirstPaidUtc, a.ActivatedUtc))
            .ToListAsync(ct);
        var paying = accounts.Count(a => BillingStatuses.PayingStatuses.Contains(a.Status));
        var visitors = await db.Set<WebDailyStat>().AsNoTracking()
            .Where(s => s.Dimension == WebStatDimensions.All && s.Date >= from.FirstDay)
            .Select(s => new { s.Date, s.Visitors }).ToListAsync(ct);
        var adSpend = await db.Set<AdSpendDay>().AsNoTracking().Where(s => s.Date >= from.FirstDay)
            .Select(s => new { s.Date, s.Platform, s.Spend }).ToListAsync(ct);
        var costs = await db.Set<MarketingCostEntry>().AsNoTracking().Where(c => c.Month >= from.FirstDay)
            .Select(c => new { c.Month, c.Channel, c.Kind, c.AmountDollars }).ToListAsync(ct);
        var mrrMonths = await db.Set<MrrMonth>().AsNoTracking().Where(m => m.Month >= from.Key).ToListAsync(ct);
        var usage = await db.Set<PracticeUsageDay>().AsNoTracking().Where(d => d.Date >= from.FirstDay)
            .Select(d => new { d.Date, d.PurchaseSubtotalCents, d.PurchaseRefundedCents }).ToListAsync(ct);
        var sqlLeads = await db.Set<Lead>().AsNoTracking()
            .Where(l => l.SqlUtc != null && l.SqlUtc >= from.StartUtc && l.PractitionerCount >= t.SalesLedMinPractitioners)
            .Select(l => new { l.Id, SqlUtc = l.SqlUtc!.Value, l.Status, l.DemoAtUtc, l.DemoCompletedUtc }).ToListAsync(ct);
        var demoIds = (await db.Set<LeadEvent>().AsNoTracking()
                .Where(e => e.Kind == LeadEventKinds.Status && (e.Code == LeadStatuses.DemoBooked || e.Code == LeadStatuses.DemoCompleted))
                .Select(e => e.LeadId).Distinct().ToListAsync(ct)).ToHashSet();

        // Per-month figures.
        decimal Visitors(Month m) => visitors.Where(v => v.Date >= m.FirstDay && v.Date <= m.LastDay).Sum(v => v.Visitors);
        int Trials(Month m) => accounts.Count(a => a.TrialStartedUtc >= m.StartUtc && a.TrialStartedUtc < m.EndUtc);
        int NewPaying(Month m) => accounts.Count(a => a.FirstPaidUtc >= m.StartUtc && a.FirstPaidUtc < m.EndUtc);
        decimal Ads(Month m) => adSpend.Where(s => s.Date >= m.FirstDay && s.Date <= m.LastDay).Sum(s => s.Spend);
        decimal Ledger(Month m, bool trialOnly) => costs
            .Where(c => c.Month >= m.FirstDay && c.Month <= m.LastDay && (!trialOnly || MarketingCostKinds.TrialCost.Contains(c.Kind)))
            .Sum(c => c.AmountDollars);
        (int Cohort, int Activated) Activation(IEnumerable<Month> ms)
        {
            var cutoff = now.AddDays(-ScorecardDefaults.ActivationDays);
            var cohort = accounts.Where(a => a.TrialStartedUtc is { } s && s >= ScorecardDefaults.ActivationTrackedFromUtc && s <= cutoff &&
                                             ms.Any(m => s >= m.StartUtc && s < m.EndUtc)).ToList();
            return (cohort.Count, cohort.Count(a => ScorecardRules.ActivatedInTime(a.TrialStartedUtc!.Value, a.ActivatedUtc,
                ScorecardDefaults.ActivationDays)));
        }
        (int Decided, int Converted) TrialOutcome(IEnumerable<Month> ms)
        {
            // Trials that started in the months and are decided: paid, or ended without paying.
            var started = accounts.Where(a => a.TrialStartedUtc is { } s && ms.Any(m => s >= m.StartUtc && s < m.EndUtc)).ToList();
            var decided = started.Where(a => a.FirstPaidUtc is not null || (a.TrialEndsUtc is { } e && e <= now)).ToList();
            return (decided.Count, decided.Count(a => a.FirstPaidUtc is not null));
        }
        MrrMonth? Mrr(Month m) => mrrMonths.FirstOrDefault(x => x.Month == m.Key);
        decimal? Arpa(Month m) => Mrr(m) is { CustomersEnd: > 0 } r ? r.ClosingMrrCents / 100m / r.CustomersEnd : null;
        decimal CreditRevenue(Month m) => usage.Where(d => d.Date >= m.FirstDay && d.Date <= m.LastDay)
            .Sum(d => d.PurchaseSubtotalCents - MarginCalculator.ExGst(d.PurchaseRefundedCents)) / 100m;
        bool ReachedDemo(Guid id, string status, DateTime? at, DateTime? done) =>
            at is not null || done is not null || demoIds.Contains(id) || PipelineRules.DemoOrLater.Contains(status);
        (int Sql, int Demo) SalesLed(IEnumerable<Month> ms)
        {
            var rows = sqlLeads.Where(l => ms.Any(m => l.SqlUtc >= m.StartUtc && l.SqlUtc < m.EndUtc)).ToList();
            return (rows.Count, rows.Count(l => ReachedDemo(l.Id, l.Status, l.DemoAtUtc, l.DemoCompletedUtc)));
        }

        decimal? VisitorToTrial(IReadOnlyCollection<Month> ms) => ScorecardRules.Percent(ms.Sum(Trials), ms.Sum(Visitors));
        decimal? ActivationRate(IReadOnlyCollection<Month> ms) { var (c, a) = Activation(ms); return ScorecardRules.Percent(a, c); }
        decimal? TrialToPaid(IReadOnlyCollection<Month> ms) { var (d, c) = TrialOutcome(ms); return ScorecardRules.Percent(c, d); }
        decimal? CostPerTrial(IReadOnlyCollection<Month> ms) =>
            ScorecardRules.Per(ms.Sum(Ads) + ms.Sum(m => Ledger(m, true)), ms.Sum(Trials));
        decimal? Cac(IReadOnlyCollection<Month> ms) => ScorecardRules.Per(ms.Sum(Ads) + ms.Sum(m => Ledger(m, false)), ms.Sum(NewPaying));
        decimal? Churn(IReadOnlyCollection<Month> ms)
        {
            var rows = ms.Select(Mrr).Where(r => r is not null).ToList();
            return ScorecardRules.Percent(rows.Sum(r => r!.ChurnedCustomers), rows.Sum(r => r!.CustomersStart));
        }
        decimal? Credit(IReadOnlyCollection<Month> ms)
        {
            var practiceMonths = ms.Select(Mrr).Where(r => r is not null).Sum(r => (decimal)r!.CustomersEnd);
            return ScorecardRules.Per(ms.Sum(CreditRevenue), practiceMonths);
        }
        decimal? SalesLedRate(IReadOnlyCollection<Month> ms) { var (s, d) = SalesLed(ms); return ScorecardRules.Percent(d, s); }

        List<ScorecardPoint> Trend(Func<IReadOnlyCollection<Month>, decimal?> f) =>
            months.Select(m => new ScorecardPoint(m.Key.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                m.Key.ToString("MMM", CultureInfo.InvariantCulture), m.Partial, f([m]))).ToList();

        // NRR over 12 months, from the per-account snapshots.
        var nrrStartMonth = current.AddMonths(-11);
        var snapshots = await db.Set<MrrSnapshot>().AsNoTracking().Where(s => s.Month == nrrStartMonth || s.Month == current)
            .Select(s => new { s.Month, s.AccountId, s.MrrCents, s.PreviousMrrCents }).ToListAsync(ct);
        var nrrStart = snapshots.Where(s => s.Month == nrrStartMonth && s.PreviousMrrCents > 0)
            .GroupBy(s => s.AccountId).ToDictionary(g => g.Key, g => g.First().PreviousMrrCents);
        var nrrEnd = snapshots.Where(s => s.Month == current).GroupBy(s => s.AccountId).ToDictionary(g => g.Key, g => g.First().MrrCents);
        var nrr = ScorecardRules.Nrr(nrrStart, nrrEnd);

        var mrrNow = Mrr(months[^1]) is { } cm ? cm.ClosingMrrCents / 100m : (decimal?)null;
        var arpaNow = Arpa(months[^1]) ?? window.Select(Arpa).LastOrDefault(a => a is not null);
        var cacWindow = Cac(window);
        var activation = Activation(window);
        var trialOutcome = TrialOutcome(window);
        var salesLed = SalesLed(window);

        var kpis = new List<ScorecardKpi>();
        void Add(string key, decimal? target, decimal? actual, string window, string how, string? detail, string link,
            IReadOnlyList<ScorecardPoint> trend, string? status = null) =>
            kpis.Add(new ScorecardKpi(key, ScorecardKpis.Label(key), ScorecardKpis.Unit(key), ScorecardKpis.Direction(key), target,
                actual, status ?? ScorecardRules.Status(ScorecardKpis.Direction(key), actual, target), window, how, detail, link, trend));

        // Customers and MRR: judged on pace to the target date, not today's distance from it.
        var customersStatus = growth?.Status switch
        {
            "reached" or "on-track" => "met",
            "behind" => growth.ProjectedAtTargetDate >= growth.TargetCustomers * (1 - ScorecardRules.CloseShare) ? "close" : "off",
            _ => "no-data",
        };
        Add(ScorecardKpis.Customers, growthRow.TargetCustomers, paying, "Today",
            "Paying accounts (active or past due) in Billing; status is the pace to the target date.",
            growth is null ? null : $"About {Math.Floor(growth.ProjectedAtTargetDate):0} by {growth.TargetDate:d MMM yyyy} at today's pace; " +
                                    $"{growth.PerMonth.Customers:0.#} new a month needed.",
            "#/marketing/target",
            months.Select(m => new ScorecardPoint(m.Key.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                m.Key.ToString("MMM", CultureInfo.InvariantCulture), m.Partial, Mrr(m)?.CustomersEnd)).ToList(), customersStatus);
        var projectedMrr = growth is not null && arpaNow is { } arpa ? Math.Round(growth.ProjectedAtTargetDate * arpa, 0) : (decimal?)null;
        Add(ScorecardKpis.Mrr, t.TargetMrrDollars, mrrNow, "This month",
            "Closing MRR from Revenue; status compares MRR at the target date (customers at today's pace × revenue per practice) with the target.",
            projectedMrr is { } pm ? $"About ${pm:N0} by the target date at today's pace and revenue per practice." : null,
            "#/revenue", Trend(ms => Mrr(ms.First()) is { } r ? r.ClosingMrrCents / 100m : null),
            ScorecardRules.Status("up", projectedMrr, t.TargetMrrDollars));
        Add(ScorecardKpis.VisitorToTrial, t.VisitorToTrialPercent, VisitorToTrial(window), windowLabel,
            "Trials started ÷ website visitors (consented visitor tracking).",
            $"{window.Sum(Trials)} trials from {window.Sum(Visitors):N0} visitors.", "#/marketing/web-insights", Trend(VisitorToTrial));
        Add(ScorecardKpis.Activation, t.ActivationPercent, ScorecardRules.Percent(activation.Activated, activation.Cohort), windowLabel,
            "Trials that finished all 5 setup steps within 7 days of starting ÷ trials at least 7 days old.",
            activation.Cohort == 0 ? "No trials to measure yet (counted from 14 Dec 2026)."
                : $"{activation.Activated} of {activation.Cohort} trials.", "#/trials", Trend(ActivationRate));
        Add(ScorecardKpis.TrialToPaid, t.TrialToPaidPercent, ScorecardRules.Percent(trialOutcome.Converted, trialOutcome.Decided),
            windowLabel, "Trials that started in the months and have an outcome: paid ÷ (paid + ended without paying).",
            $"{trialOutcome.Converted} of {trialOutcome.Decided} decided trials paid.", "#/trials", Trend(TrialToPaid));
        Add(ScorecardKpis.CostPerTrial, t.CostPerTrialMaxDollars, CostPerTrial(window), windowLabel,
            "(Ad spend + agency and unimported ad costs from the cost ledger) ÷ trials started.",
            $"${window.Sum(Ads) + window.Sum(m => Ledger(m, true)):N0} over {window.Sum(Trials)} trials.", "#/marketing/scorecard",
            Trend(CostPerTrial));
        Add(ScorecardKpis.Cac, t.CacMaxDollars, cacWindow, windowLabel,
            "(All ad spend + every cost in the ledger) ÷ new paying practices.",
            $"${window.Sum(Ads) + window.Sum(m => Ledger(m, false)):N0} over {window.Sum(NewPaying)} new paying practices.",
            "#/marketing/scorecard", Trend(Cac));
        Add(ScorecardKpis.Payback, t.PaybackMaxMonths, ScorecardRules.Payback(cacWindow, arpaNow), windowLabel,
            "CAC ÷ monthly revenue per practice (MRR ÷ paying practices).",
            arpaNow is { } ap ? $"Revenue per practice ${ap:N0} a month." : null, "#/revenue",
            Trend(ms => ScorecardRules.Payback(Cac(ms), Arpa(ms.First()))));
        Add(ScorecardKpis.Churn, t.MonthlyChurnMaxPercent, Churn(window), windowLabel,
            "Practices that stopped paying ÷ practices paying at the start of each month (monthly average).",
            null, "#/retention", Trend(Churn));
        Add(ScorecardKpis.Nrr, t.NrrMinPercent, nrr, "Last 12 months",
            "What the practices paying 12 months ago pay now ÷ what they paid then (expansion in, contraction and churn out).",
            nrrStart.Count == 0 ? "No practices were paying 12 months ago." : $"{nrrStart.Count} practices paying 12 months ago.",
            "#/revenue", Trend(_ => null));
        Add(ScorecardKpis.CreditRevenue, t.CreditRevenuePerPracticeDollars, Credit(window), windowLabel,
            "SMS and AI credit purchases (ex GST, less refunds) ÷ paying practices, a month.",
            $"${window.Sum(CreditRevenue):N0} of credits in the months.", "#/billing", Trend(Credit));
        Add(ScorecardKpis.SalesLedLeadToDemo, t.SalesLedLeadToDemoPercent, ScorecardRules.Percent(salesLed.Demo, salesLed.Sql), windowLabel,
            $"Sales-qualified leads with {t.SalesLedMinPractitioners}+ practitioners that booked a demo ÷ those leads.",
            $"{salesLed.Demo} of {salesLed.Sql} sales-qualified leads.", "#/marketing/leads", Trend(SalesLedRate));

        // NPS (from Kavanii's in-app rating), shown when there are ratings.
        var nps = await SatisfactionRules.NpsAsync(db, now.AddDays(-90), ct);
        if (nps.Responses > 0)
            kpis.Add(new ScorecardKpi(ScorecardKpis.Nps, ScorecardKpis.Label(ScorecardKpis.Nps), "score", "up", null, nps.Score, "no-data",
                "Last 90 days", "Promoters (9–10) minus detractors (0–6), as a share of ratings, from Kavanii's in-app satisfaction rating.",
                $"{nps.Responses} ratings: {nps.Promoters} promoters, {nps.Passives} passives, {nps.Detractors} detractors.",
                "#/marketing/scorecard", []));

        // This month's funnel against what the target needs a month.
        var thisMonth = months[^1];
        var monthShare = Math.Min(1m, (decimal)(now - thisMonth.StartUtc).TotalDays / DateTime.DaysInMonth(thisMonth.Key.Year, thisMonth.Key.Month));
        var neededPaying = growth?.PerMonth.Customers;
        var neededTrials = growth?.PerMonth.Trials;
        var neededActivated = neededTrials is { } nt ? Math.Round(nt * t.ActivationPercent / 100m, 1) : (decimal?)null;
        var neededVisitors = neededTrials is { } nt2 && t.VisitorToTrialPercent > 0 ? Math.Round(nt2 / (t.VisitorToTrialPercent / 100m), 0) : (decimal?)null;
        decimal? Due(decimal? need) => need is { } n ? Math.Round(n * monthShare, 1) : null;
        var activatedThisMonth = accounts.Count(a => a.ActivatedUtc >= thisMonth.StartUtc && a.ActivatedUtc < thisMonth.EndUtc);
        var funnel = new List<ScorecardFunnelStage>
        {
            new("visitors", "Website visitors", (int)Visitors(thisMonth), neededVisitors, Due(neededVisitors)),
            new("trials", "Trials started", Trials(thisMonth), neededTrials, Due(neededTrials)),
            new("activated", "Trials activated (5 setup steps)", activatedThisMonth, neededActivated, Due(neededActivated)),
            new("paying", "New paying practices", NewPaying(thisMonth), neededPaying, Due(neededPaying)),
        };

        // Gates, the hold, the roadmap and the channel mix.
        var today = SydneyToday(now);
        var gates = await GatesAsync(kpis, today, ct);
        var hold = ScorecardRules.Hold(gates);
        var roadmap = (await db.Set<RoadmapItem>().AsNoTracking().ToListAsync(ct))
            .OrderBy(r => r.Phase).ThenBy(r => r.SortOrder).ThenBy(r => r.DueDate)
            .Select(r => ToDto(r, today)).ToList();
        var (channels, planSaved) = await ChannelsAsync(window, now, ct);

        return new ScorecardDto(now, windowLabel, growthRow.TargetCustomers, growthRow.TargetDate, growth?.Status ?? "unknown",
            ToDto(t, saved is not null), kpis, funnel, gates, hold, roadmap, channels, planSaved, Notes);
    }

    public static DateOnly SydneyToday(DateTime now) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(now, DateTimeKind.Utc), RevenueMonths.Zone));

    public static ScorecardRoadmapItem ToDto(RoadmapItem r, DateOnly today) => new(r.Id, r.Phase, ScorecardDefaults.PhaseLabel(r.Phase),
        r.Title, r.Owner, r.StartDate, r.DueDate, r.Status, r.Status != RoadmapStatuses.Done && r.DueDate is { } d && d < today, r.Note,
        r.UpdatedBy, r.UpdatedUtc);

    public static ScorecardTargetsDto ToDto(ScorecardTargets t, bool saved) => new(t.TargetMrrDollars, t.VisitorToTrialPercent,
        t.ActivationPercent, t.TrialToPaidPercent, t.CostPerTrialMaxDollars, t.CacMaxDollars, t.PaybackMaxMonths, t.MonthlyChurnMaxPercent,
        t.NrrMinPercent, t.CreditRevenuePerPracticeDollars, t.SalesLedLeadToDemoPercent, t.SalesLedMinPractitioners, saved, t.UpdatedBy,
        t.UpdatedUtc);

    private async Task<List<ScorecardGate>> GatesAsync(IReadOnlyList<ScorecardKpi> kpis, DateOnly today, CancellationToken ct)
    {
        var rows = await db.Set<StrategyGate>().AsNoTracking().OrderBy(g => g.CheckDate).ToListAsync(ct);
        return rows.Select(g =>
        {
            var kpi = kpis.FirstOrDefault(k => k.Key == g.Kpi);
            var actual = kpi?.Actual;
            return new ScorecardGate(g.Id, g.Name, g.Kpi, ScorecardKpis.Label(g.Kpi), ScorecardKpis.Unit(g.Kpi), ScorecardKpis.Direction(g.Kpi),
                g.Threshold, g.CheckDate, g.OpensPhase, ScorecardDefaults.PhaseLabel(g.OpensPhase), actual,
                ScorecardRules.GateStatus(g, actual, today), g.Decision, g.DecisionNote, g.DecidedBy, g.DecidedUtc);
        }).ToList();
    }

    private async Task<(List<ScorecardChannel> Rows, bool Saved)> ChannelsAsync(IReadOnlyList<Month> window, DateTime now,
        CancellationToken ct)
    {
        var plan = await db.Set<StrategyChannelPlan>().AsNoTracking().OrderBy(p => p.SortOrder).ToListAsync(ct);
        var saved = plan.Count > 0;
        if (!saved)
            plan = ScorecardDefaults.Channels.Select((c, i) => new StrategyChannelPlan
                { Key = c.Key, Label = c.Label, SharePercent = c.Share, SortOrder = i }).ToList();
        var first = window[0].FirstDay;
        var last = window[^1].LastDay;
        var adSpend = await db.Set<AdSpendDay>().AsNoTracking().Where(s => s.Date >= first && s.Date <= last)
            .GroupBy(s => s.Platform).Select(g => new { g.Key, Spend = g.Sum(x => x.Spend) }).ToListAsync(ct);
        var ledger = await db.Set<MarketingCostEntry>().AsNoTracking().Where(c => c.Month >= first && c.Month <= last)
            .GroupBy(c => c.Channel).Select(g => new { g.Key, Spend = g.Sum(x => x.AmountDollars) }).ToListAsync(ct);
        AttributionReport? report = null;
        try { report = await MarketingEndpoints.BuildAttributionAsync(first, last, AttributionRules.FirstTouch, db, now, ct); }
        catch (InvalidOperationException) { /* attribution unavailable: spend only */ }
        var partnerCustomers = await PartnerRules.CustomersInAsync(db, window[0].StartUtc, window[^1].EndUtc, ct);
        var migrationCustomers = await MigrationRules.LiveInAsync(db, window[0].StartUtc, window[^1].EndUtc, ct);

        var rows = plan.Select(p =>
        {
            var (attribution, platforms) = ScorecardDefaults.Sources(p.Key);
            var spend = adSpend.Where(s => platforms.Contains(s.Key)).Sum(s => s.Spend) + (ledger.FirstOrDefault(l => l.Key == p.Key)?.Spend ?? 0);
            int? leads = null, customers = null;
            string? mapping = null;
            if (attribution.Length > 0 && report is not null)
            {
                var hits = report.Channels.Where(c => attribution.Contains(c.Key)).ToList();
                leads = hits.Sum(c => c.Leads);
                customers = hits.Sum(c => c.Customers);
                mapping = "Attribution: " + string.Join(", ", attribution);
            }
            else if (p.Key == "partnerships")
            {
                customers = partnerCustomers;
                mapping = "Partner promotion codes";
            }
            else if (p.Key == "migration")
            {
                customers = migrationCustomers;
                mapping = "Migrations that went live";
            }
            return (p, spend, leads, customers, mapping);
        }).ToList();
        var total = rows.Sum(r => r.spend);
        return (rows.Select(r => new ScorecardChannel(r.p.Key, r.p.Label, r.p.SharePercent, r.p.MonthlyBudgetDollars, r.spend,
            total <= 0 ? 0 : Math.Round(r.spend * 100m / total, 1), r.leads, r.customers,
            r.customers is > 0 && r.spend > 0 ? Math.Round(r.spend / r.customers.Value, 0) : null, r.mapping)).ToList(), saved);
    }

    /// <summary>The Home card: progress, counts by status, the hold, and the KPIs that most need attention.</summary>
    public async Task<ScorecardSummaryDto> SummaryAsync(DateTime now, CancellationToken ct)
    {
        var s = await BuildAsync(now, ct);
        var customers = s.Kpis.First(k => k.Key == ScorecardKpis.Customers);
        var mrr = s.Kpis.First(k => k.Key == ScorecardKpis.Mrr);
        var main = s.Kpis.Where(k => k.Key != ScorecardKpis.Nps).ToList();
        return new ScorecardSummaryDto((int)(customers.Actual ?? 0), s.TargetCustomers, mrr.Actual, s.Targets.TargetMrrDollars,
            main.Count(k => k.Status == "met"), main.Count(k => k.Status == "off"), main.Count(k => k.Status == "no-data"), s.Hold,
            main.Where(k => k.Status is "off" or "close").OrderBy(k => k.Status == "off" ? 0 : 1).Take(3).ToList());
    }

    /// <summary>The spend hold, for the strategy planner and the command centre.</summary>
    public async Task<ScorecardHold> HoldAsync(DateTime now, CancellationToken ct)
    {
        if (!await db.Set<StrategyGate>().AnyAsync(ct)) return new ScorecardHold(false, null, []);
        return (await BuildAsync(now, ct)).Hold;
    }

    /// <summary>Adds the strategy's roadmap items and gates, when there are none yet. Returns how many of each were added.</summary>
    public async Task<(int Items, int Gates)> SeedAsync(string staffName, DateTime now, CancellationToken ct)
    {
        int items = 0, gates = 0;
        if (!await db.Set<RoadmapItem>().AnyAsync(ct))
        {
            var order = 0;
            foreach (var (phase, title, start, due) in ScorecardDefaults.Roadmap)
            {
                db.Set<RoadmapItem>().Add(new RoadmapItem
                {
                    Phase = phase, Title = title, StartDate = DateOnly.Parse(start, CultureInfo.InvariantCulture),
                    DueDate = DateOnly.Parse(due, CultureInfo.InvariantCulture), SortOrder = order++, UpdatedBy = staffName, UpdatedUtc = now,
                });
                items++;
            }
        }
        if (!await db.Set<StrategyGate>().AnyAsync(ct))
        {
            foreach (var (name, kpi, threshold, check, opens) in ScorecardDefaults.Gates)
            {
                db.Set<StrategyGate>().Add(new StrategyGate
                {
                    Name = name, Kpi = kpi, Threshold = threshold, CheckDate = DateOnly.Parse(check, CultureInfo.InvariantCulture),
                    OpensPhase = opens,
                });
                gates++;
            }
        }
        await db.SaveChangesAsync(ct);
        return (items, gates);
    }

    /// <summary>Command centre: a held spend, missed and at-risk gates, overdue roadmap items, and KPIs that are off.</summary>
    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var list = new List<RecommendationCandidate>();
        if (!await db.Set<StrategyGate>().AnyAsync(ct) && !await db.Set<RoadmapItem>().AnyAsync(ct) &&
            !await db.Set<ScorecardTargets>().AnyAsync(ct))
            return list;
        var s = await new ScorecardService(db).BuildAsync(now, ct);
        var month = now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (s.Hold.Holding)
            list.Add(new(RecommendationSources.StrategyGate, $"strategy-hold:{string.Join("+", s.Hold.Gates)}", "growth",
                "Hold marketing spend until the failed check is fixed", s.Hold.Reason!, $"Failing: {string.Join(", ", s.Hold.Gates)}.",
                RecommendationImpacts.High, "none", false, false, "#/marketing/scorecard", Urgency: 20));
        var today = SydneyToday(now);
        foreach (var g in s.Gates.Where(g => g.Status == "watch" && g.CheckDate.DayNumber - today.DayNumber <= 30))
            list.Add(new(RecommendationSources.StrategyGate, $"strategy-gate:{g.Id}:{month}", "growth",
                $"Get {g.KpiLabel.ToLowerInvariant()} to {ScorecardRules.Format(g.Unit, g.Threshold)} before {g.CheckDate:d MMM}",
                $"The {g.Name.ToLowerInvariant()} on {g.CheckDate:d MMM yyyy} decides whether {g.OpensPhaseLabel} gets its budget.",
                g.Actual is { } a ? $"Now {ScorecardRules.Format(g.Unit, a)}." : "No data yet.",
                RecommendationImpacts.High, "low", false, false, "#/marketing/scorecard",
                Urgency: Math.Max(0, 20 - (g.CheckDate.DayNumber - today.DayNumber) / 2)));
        foreach (var r in s.Roadmap.Where(r => r.Overdue).Take(CommandCentre.MaxPerSource))
            list.Add(new(RecommendationSources.StrategyRoadmap, $"strategy-roadmap:{r.Id}", "growth", $"Finish: {(r.Title.Length <= 280 ? r.Title : r.Title[..280] + "…")}",
                $"This roadmap item was due {r.DueDate:d MMM yyyy}" + (r.Owner is null ? "." : $" ({r.Owner})."),
                r.PhaseLabel, RecommendationImpacts.Medium, "low", false, false, "#/marketing/scorecard",
                Urgency: Math.Min(15, (today.DayNumber - r.DueDate!.Value.DayNumber) / 2)));
        foreach (var k in s.Kpis.Where(k => k.Status == "off" && k.Key is not (ScorecardKpis.Customers or ScorecardKpis.Mrr)))
            list.Add(new(RecommendationSources.StrategyKpi, $"strategy-kpi:{k.Key}:{month}", "growth",
                $"Lift {k.Label.ToLowerInvariant()}: {ScorecardRules.Format(k.Unit, k.Actual!.Value)} against " +
                $"{(k.Direction == "down" ? "at most" : "at least")} {ScorecardRules.Format(k.Unit, k.Target!.Value)}",
                $"This strategy KPI is more than 20% off target ({k.Window}). {k.HowMeasured}", k.Detail,
                k.Key is ScorecardKpis.Activation or ScorecardKpis.Cac or ScorecardKpis.Churn ? RecommendationImpacts.High : RecommendationImpacts.Medium,
                "medium", false, false, "#/marketing/scorecard"));
        return list;
    }
}
