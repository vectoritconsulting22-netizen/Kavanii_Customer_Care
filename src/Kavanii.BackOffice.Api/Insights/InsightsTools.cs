using System.Globalization;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Kavanii.BackOffice.Api.Technical;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Insights;

/// <summary>A figure a tool gave the model, shown under the answer so people can check it.</summary>
public sealed record InsightFigure(string Tool, string Label, string Value);

/// <summary>
/// The fixed, read-only tools "Ask Kavanii Back Office" offers the model. No SQL or free-form queries: each tool is a
/// fixed query with checked inputs. Results follow the asker's role exactly as the screens do: roles that don't see
/// money (Support, Marketing) aren't offered the money tools, get an error if one is called anyway, and get no money
/// fields from the others. Results hold business data only: no contact details and never patient data (ticket
/// subjects are cleaned the same way the technical workspace cleans them).
/// </summary>
public sealed class InsightsToolbox(BackOfficeDbContext db, DateTime now, bool seesMoney, bool seesMarketing = false)
{
    public const string NotForRole = "Money figures aren't available for your role.";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly List<InsightFigure> _figures = [];

    public IReadOnlyList<InsightFigure> Figures => _figures;

    public static readonly string[] MoneyTools = ["get_revenue_summary", "list_failed_payments"];

    /// <summary>The tools for this asker (money tools only for roles that see money).</summary>
    public IReadOnlyList<AiToolDefinition> Definitions =>
        All.Where(t => seesMoney || !MoneyTools.Contains(t.Name))
            .Concat(seesMarketing ? MarketingTools : []).ToList();

    public const string NotForMarketing = "Marketing figures aren't available for your role.";

    /// <summary>Marketing tools, for people who can see Marketing (read-only, like the rest).</summary>
    public static readonly IReadOnlyList<AiToolDefinition> MarketingTools =
    [
        Tool("get_marketing_dashboard",
            "The marketing dashboard for a period: progress to the customer target (pace, forecast), the funnel (new " +
            "leads, marketing-qualified, demos, trials, new customers) against the previous period, ad spend, cost per " +
            "lead, cost per customer, marketing-sourced customers and MRR, and leads by channel. Call this for questions " +
            "about marketing performance, the funnel, the growth target or lead sources.",
            new
            {
                period = new { type = new[] { "string", "null" }, @enum = new object?[] { "this-month", "last-month", "last-30-days", "last-90-days", null }, description = "Default this-month." },
            }),
        Tool("list_recommendations",
            "The command centre's open recommendations, highest priority first: action, reason, evidence, area, impact, " +
            "cost and status. Call this for questions about what marketing or sales should do next.",
            new
            {
                area = new { type = new[] { "string", "null" }, @enum = new object?[] { "seo", "content", "sales", "trials", "growth", "operations", null }, description = "Only this area." },
                limit = new { type = new[] { "integer", "null" }, description = "Most to return, 1 to 50. Default 15." },
            }),
        Tool("list_followups_due",
            "Sales follow-ups that are due today or overdue, with the lead, owner, next action and when it was due. " +
            "Call this for questions about who needs following up.",
            new { limit = new { type = new[] { "integer", "null" }, description = "Most to return, 1 to 50. Default 20." } }),
    ];

    public static readonly IReadOnlyList<AiToolDefinition> All =
    [
        Tool("get_revenue_summary",
            "Monthly recurring revenue (MRR, AUD ex GST), ARR, paying accounts, failed payments, churn and trial " +
            "conversion, and MRR by plan. Call this for any question about revenue, MRR, growth or churn.",
            new { }),
        Tool("list_trials",
            "Practices on a trial, with their lane (starting, engaged, at-risk, ending in 7 days), days left, onboarding " +
            "progress and likelihood to convert (0-100). Call this for questions about trials or the sales pipeline.",
            new
            {
                lane = new { type = new[] { "string", "null" }, @enum = new object?[] { "starting", "engaged", "at-risk", "ending", "all", null }, description = "Lane to list; null or all for every trial." },
                limit = new { type = new[] { "integer", "null" }, description = "Most to return, 1 to 50. Default 20." },
            }),
        Tool("get_customer",
            "One customer's record by customer number (ORG-000184) or practice name: status, plan, trial, billing " +
            "status, open tickets and health. Call this when a question names a customer.",
            new
            {
                orgNumber = new { type = new[] { "string", "null" }, description = "Customer number, e.g. ORG-000184." },
                name = new { type = new[] { "string", "null" }, description = "Practice name or part of it." },
            }),
        Tool("list_open_tickets",
            "Open support tickets (newest first) with severity, status, age and whether the resolution SLA is breached. " +
            "Call this for questions about the support queue or a customer's open issues.",
            new
            {
                severity = new { type = new[] { "string", "null" }, @enum = new object?[] { "s1", "s2", "s3", "s4", null }, description = "Only this severity." },
                orgNumber = new { type = new[] { "string", "null" }, description = "Only this customer's tickets." },
                limit = new { type = new[] { "integer", "null" }, description = "Most to return, 1 to 50. Default 20." },
            }),
        Tool("ticket_stats",
            "Support numbers for a period: tickets created and resolved, open now, by severity, SLA breaches and " +
            "average satisfaction (CSAT). Call this for questions about support volume or performance.",
            new
            {
                period = new { type = "string", @enum = new[] { "7d", "30d", "90d" }, description = "The last 7, 30 or 90 days." },
            }),
        Tool("list_failed_payments",
            "Accounts whose payment failed (past due) with their MRR at stake. Call this for questions about failed " +
            "payments, dunning or revenue at risk.",
            new { }),
        Tool("get_customer_health",
            "A customer's health score (0-100) with the reasons and suggested next actions. Call this for questions " +
            "about how a customer is going or their risk of leaving.",
            new { orgNumber = new { type = "string", description = "Customer number, e.g. ORG-000184." } }),
        Tool("list_at_risk_customers",
            "Active customers with the lowest health scores, with reasons. Call this for questions about churn risk or " +
            "who needs attention.",
            new { limit = new { type = new[] { "integer", "null" }, description = "Most to return, 1 to 50. Default 10." } }),
    ];

    private static AiToolDefinition Tool(string name, string description, object properties)
    {
        var props = JsonSerializer.SerializeToElement(properties);
        var schema = JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = props,
            required = props.EnumerateObject().Select(p => p.Name).ToArray(),
            additionalProperties = false,
        });
        return new AiToolDefinition(name, description, schema);
    }

    public async Task<AiToolOutput> ExecuteAsync(AiToolCall call, CancellationToken ct)
    {
        if (MoneyTools.Contains(call.Name) && !seesMoney) return new AiToolOutput(NotForRole, true);
        if (MarketingTools.Any(t => t.Name == call.Name) && !seesMarketing) return new AiToolOutput(NotForMarketing, true);
        object result = call.Name switch
        {
            "get_revenue_summary" => await RevenueAsync(call.Name, ct),
            "list_trials" => await TrialsAsync(call, ct),
            "get_customer" => await CustomerAsync(call, ct),
            "list_open_tickets" => await TicketsAsync(call, ct),
            "ticket_stats" => await TicketStatsAsync(call, ct),
            "list_failed_payments" => await FailedPaymentsAsync(call.Name, ct),
            "get_customer_health" => await HealthAsync(call, ct),
            "list_at_risk_customers" => await AtRiskAsync(call, ct),
            "get_marketing_dashboard" => await MarketingDashboardAsync(call, ct),
            "list_recommendations" => await RecommendationsAsync(call, ct),
            "list_followups_due" => await FollowUpsAsync(call, ct),
            _ => throw new ArgumentException($"Unknown tool {call.Name}."),
        };
        return result is string error ? new AiToolOutput(error, true) : new AiToolOutput(JsonSerializer.Serialize(result, Json));
    }

    // ---------- Marketing ----------

    private async Task<object> MarketingDashboardAsync(AiToolCall call, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(now);
        var (from, to) = OneOf(call, "period", "this-month", "last-month", "last-30-days", "last-90-days") switch
        {
            "last-month" => (new DateOnly(today.Year, today.Month, 1).AddMonths(-1), new DateOnly(today.Year, today.Month, 1).AddDays(-1)),
            "last-30-days" => (today.AddDays(-29), today),
            "last-90-days" => (today.AddDays(-89), today),
            _ => (new DateOnly(today.Year, today.Month, 1), today),
        };
        var d = await new Marketing.MarketingDashboardService(db).BuildAsync(from, to, now, ct);
        return new
        {
            d.From, d.To, d.PreviousFrom, d.PreviousTo, d.Progress,
            funnel = d.Funnel,
            money = seesMoney ? (object)d.Money : new { d.Money.MarketingSourcedCustomers, note = "Money figures aren't available for your role." },
            channels = d.Channels.Select(c => new { c.Label, c.Leads, c.Qualified, c.Trials, c.Customers, mrrCents = seesMoney ? c.MrrCents : (long?)null }),
            d.Notes,
        };
    }

    private async Task<object> RecommendationsAsync(AiToolCall call, CancellationToken ct)
    {
        var area = OneOf(call, "area", "seo", "content", "sales", "trials", "growth", "operations");
        var q = db.Set<Marketing.MarketingRecommendation>().AsNoTracking()
            .Where(r => Marketing.RecommendationStatuses.Active.Contains(r.Status));
        if (area is not null) q = q.Where(r => r.Area == area);
        var rows = await q.OrderByDescending(r => r.Priority).Take(Limit(call, 15))
            .Select(r => new { r.Action, r.Reason, r.Evidence, r.Area, r.Impact, r.Cost, r.Priority, r.Status, r.AutomationEligible })
            .ToListAsync(ct);
        return new { count = rows.Count, recommendations = rows };
    }

    private async Task<object> FollowUpsAsync(AiToolCall call, CancellationToken ct)
    {
        var end = now.Date.AddDays(1);
        var rows = await db.Set<Marketing.Lead>().AsNoTracking()
            .Where(l => l.NextActionDueUtc != null && l.NextActionDueUtc < end && !Marketing.PipelineRules.Closed.Contains(l.Status))
            .OrderBy(l => l.NextActionDueUtc).Take(Limit(call, 20))
            .Select(l => new { l.PracticeName, l.Status, l.NextAction, l.NextActionDueUtc, l.OwnerId }).ToListAsync(ct);
        var ownerIds = rows.Where(r => r.OwnerId != null).Select(r => r.OwnerId!.Value).Distinct().ToList();
        var owners = await db.StaffUsers.AsNoTracking().Where(s => ownerIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return new
        {
            count = rows.Count,
            followUps = rows.Select(r => new
            {
                r.PracticeName, r.Status, r.NextAction, dueUtc = r.NextActionDueUtc, overdue = r.NextActionDueUtc < now.Date,
                owner = r.OwnerId is { } o ? owners.GetValueOrDefault(o) : null,
            }),
        };
    }

    // ---------- Input checks ----------

    private static string? Text(AiToolCall call, string name, int max = 100)
    {
        if (call.Input.ValueKind != JsonValueKind.Object || !call.Input.TryGetProperty(name, out var v) ||
            v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.String) throw new ArgumentException($"{name} must be text.");
        var s = v.GetString()!.Trim();
        if (s.Length > max) throw new ArgumentException($"{name} is too long.");
        return s.Length == 0 ? null : s;
    }

    private static int Limit(AiToolCall call, int fallback)
    {
        if (call.Input.ValueKind != JsonValueKind.Object || !call.Input.TryGetProperty("limit", out var v) ||
            v.ValueKind == JsonValueKind.Null) return fallback;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var n)) throw new ArgumentException("limit must be a whole number.");
        return Math.Clamp(n, 1, 50);
    }

    private static string? OneOf(AiToolCall call, string name, params string[] allowed)
    {
        var v = Text(call, name, 20)?.ToLowerInvariant();
        if (v is not null && !allowed.Contains(v)) throw new ArgumentException($"{name} must be one of {string.Join(", ", allowed)}.");
        return v;
    }

    private async Task<BillingAccount?> FindAsync(string? orgNumber, string? name, CancellationToken ct)
    {
        if (orgNumber is not null)
        {
            var n = OrgNumbers.Parse(orgNumber) ?? throw new ArgumentException("orgNumber should look like ORG-000184.");
            return await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.OrgNumber == n, ct);
        }
        if (name is null) throw new ArgumentException("Give an orgNumber or a name.");
        var lower = name.ToLowerInvariant();
        var matches = await db.BillingAccounts.AsNoTracking()
            .Where(a => a.PracticeName.ToLower().Contains(lower)).OrderBy(a => a.PracticeName).Take(5).ToListAsync(ct);
        return matches.FirstOrDefault(a => a.PracticeName.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
               matches.FirstOrDefault();
    }

    private void Figure(string tool, string label, string value) => _figures.Add(new InsightFigure(tool, label, value));

    public static string Money(decimal cents) =>
        (cents / 100m).ToString("$#,##0.00", CultureInfo.InvariantCulture);

    // ---------- Tools ----------

    private async Task<object> RevenueAsync(string tool, CancellationToken ct)
    {
        var accounts = await db.BillingAccounts.AsNoTracking().ToListAsync(ct);
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);
        decimal Mrr(BillingAccount a) =>
            BillingMath.MrrCents(a, a.PlanCode is not null && plans.TryGetValue(a.PlanCode, out var p) ? p : null, now);
        var paying = accounts.Where(a => BillingStatuses.PayingStatuses.Contains(a.Status)).ToList();
        var mrr = paying.Sum(Mrr);
        var pastDue = paying.Where(a => BillingStatuses.OverdueStatuses.Contains(a.Status)).ToList();
        var monthAgo = now.AddDays(-30);
        var cancelled = accounts.Count(a => a.Status == BillingStatuses.Cancelled && a.CancelledUtc >= monthAgo);
        var trials = accounts.Count(a => BillingStatuses.TrialStatuses.Contains(a.Status));
        var scheduled = paying.Where(a => a.CancelAtPeriodEnd).ToList();

        Figure(tool, "MRR (ex GST)", Money(mrr));
        Figure(tool, "ARR (ex GST)", Money(mrr * 12));
        Figure(tool, "Paying accounts", paying.Count.ToString(CultureInfo.InvariantCulture));
        Figure(tool, "Past due", $"{pastDue.Count} ({Money(pastDue.Sum(Mrr))} MRR)");
        return new
        {
            mrr = Money(mrr), arr = Money(mrr * 12), payingAccounts = paying.Count, activeTrials = trials,
            pastDueAccounts = pastDue.Count, pastDueMrr = Money(pastDue.Sum(Mrr)),
            cancelledLast30Days = cancelled,
            scheduledCancellations = scheduled.Count, scheduledCancellationsMrr = Money(scheduled.Sum(Mrr)),
            byPlan = plans.Values.OrderBy(p => p.SortOrder).Select(p => new
            {
                plan = p.Code, name = p.Name, accounts = paying.Count(a => a.PlanCode == p.Code),
                mrr = Money(paying.Where(a => a.PlanCode == p.Code).Sum(Mrr)),
            }).Where(x => x.accounts > 0),
            note = "AUD, excluding GST. Annual plans count as a twelfth of their price.",
        };
    }

    private async Task<object> TrialsAsync(AiToolCall call, CancellationToken ct)
    {
        var lane = OneOf(call, "lane", "starting", "engaged", "at-risk", "ending", "all");
        var limit = Limit(call, 20);
        var trialDays = await TrialRules.TrialDaysAsync(db, ct);
        var trials = (await db.BillingAccounts.AsNoTracking().Where(a => BillingStatuses.TrialStatuses.Contains(a.Status)).ToListAsync(ct))
            .Select(a => new { a, lane = TrialRules.LaneFor(a, now, trialDays), score = TrialRules.Score(a, now, trialDays) })
            .Where(x => lane is null or "all" || x.lane == lane)
            .OrderBy(x => TrialRules.EndsUtc(x.a, trialDays)).ToList();
        Figure(call.Name, lane is null or "all" ? "Trials" : $"Trials ({lane})", trials.Count.ToString(CultureInfo.InvariantCulture));
        return new
        {
            total = trials.Count,
            trials = trials.Take(limit).Select(x => new
            {
                customer = OrgNumbers.Format(x.a.OrgNumber), practice = x.a.PracticeName, x.lane,
                daysLeft = TrialRules.DaysLeft(TrialRules.EndsUtc(x.a, trialDays), now),
                onboardingPercent = x.a.OnboardingPercent, likelihood = x.score.Score,
                hasSalesRep = x.a.SalesRepId is not null,
            }),
        };
    }

    private async Task<object> CustomerAsync(AiToolCall call, CancellationToken ct)
    {
        var a = await FindAsync(Text(call, "orgNumber", 20), Text(call, "name"), ct);
        if (a is null) return "No customer matches that.";
        var plan = a.PlanCode is null ? null : await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == a.PlanCode, ct);
        var open = await db.SupportTickets.AsNoTracking()
            .CountAsync(t => t.PracticeId == a.PracticeId && TicketStatuses.Active.Contains(t.Status), ct);
        var health = (await new CustomerHealthService(db).ScoreAllAsync(now, ct, a.Id)).FirstOrDefault();
        var org = OrgNumbers.Format(a.OrgNumber);
        Figure(call.Name, $"{a.PracticeName} status", a.Status);
        if (health is not null) Figure(call.Name, $"{a.PracticeName} health", $"{health.Score}/100");
        string? mrr = null;
        if (seesMoney && plan is not null)
        {
            mrr = Money(BillingMath.MrrCents(a, plan, now));
            Figure(call.Name, $"{a.PracticeName} MRR", mrr);
        }
        return new
        {
            customer = org, practice = a.PracticeName, status = a.Status, specialty = a.Specialty,
            plan = plan is null ? a.PlanCode : $"{plan.Code} ({plan.Name})", interval = a.Interval, places = a.Places,
            mrr, // null for roles that don't see money
            trialEnds = BillingStatuses.TrialStatuses.Contains(a.Status) ? a.TrialEndsUtc?.ToString("yyyy-MM-dd") : null,
            onboardingPercent = a.OnboardingPercent, lastActive = a.LastActiveUtc?.ToString("yyyy-MM-dd"),
            cancellationScheduled = a.CancelAtPeriodEnd, periodEnds = a.CurrentPeriodEndUtc?.ToString("yyyy-MM-dd"),
            legacyPriceUntil = a.LegacyPriceUntilUtc?.ToString("yyyy-MM-dd"), openTickets = open,
            health = health is null ? null : new { health.Score, health.Band, reasons = health.Reasons.Select(r => r.Label) },
            customerSince = a.CreatedUtc.ToString("yyyy-MM-dd"),
        };
    }

    private async Task<object> TicketsAsync(AiToolCall call, CancellationToken ct)
    {
        var severity = OneOf(call, "severity", TicketSeverities.All);
        var org = Text(call, "orgNumber", 20);
        var limit = Limit(call, 20);
        var query = db.SupportTickets.AsNoTracking().Where(t => TicketStatuses.Active.Contains(t.Status));
        if (severity is not null) query = query.Where(t => t.Severity == severity);
        if (org is not null)
        {
            var a = await FindAsync(org, null, ct);
            if (a is null) return "No customer matches that number.";
            query = query.Where(t => t.PracticeId == a.PracticeId);
        }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(t => t.CreatedUtc).Take(limit)
            .Select(t => new { t.Number, t.Reference, t.Subject, t.Severity, t.Status, t.PracticeName, t.CreatedUtc, t.SlaResolveDueUtc })
            .ToListAsync(ct);
        Figure(call.Name, severity is null ? "Open tickets" : $"Open {severity.ToUpperInvariant()} tickets",
            total.ToString(CultureInfo.InvariantCulture));
        return new
        {
            total,
            tickets = rows.Select(t => new
            {
                ticket = t.Reference ?? TicketNumbers.Format(t.Number), subject = Sanitiser.Clean(t.Subject),
                severity = t.Severity, status = t.Status, practice = t.PracticeName,
                ageDays = (int)Math.Floor((now - t.CreatedUtc).TotalDays),
                slaBreached = t.SlaResolveDueUtc is { } due && due < now,
            }),
        };
    }

    private async Task<object> TicketStatsAsync(AiToolCall call, CancellationToken ct)
    {
        var period = OneOf(call, "period", "7d", "30d", "90d") ?? throw new ArgumentException("period is required.");
        var days = int.Parse(period[..^1], CultureInfo.InvariantCulture);
        var since = now.AddDays(-days);
        var created = await db.SupportTickets.AsNoTracking().Where(t => t.CreatedUtc >= since)
            .Select(t => new { t.Severity, t.Status }).ToListAsync(ct);
        var resolved = await db.SupportTickets.AsNoTracking()
            .CountAsync(t => (t.ResolvedUtc ?? t.SolvedUtc ?? t.ClosedUtc) >= since, ct);
        var open = await db.SupportTickets.AsNoTracking().CountAsync(t => TicketStatuses.Active.Contains(t.Status), ct);
        var breached = await db.SupportTickets.AsNoTracking().CountAsync(t =>
            TicketStatuses.Active.Contains(t.Status) && t.SlaResolveDueUtc != null && t.SlaResolveDueUtc < now, ct);
        var csat = await db.SupportTickets.AsNoTracking().Where(t => t.CsatScore != null && t.CsatUtc >= since)
            .Select(t => t.CsatScore!.Value).ToListAsync(ct);
        var average = csat.Count == 0 ? (double?)null : Math.Round(csat.Average(), 2);
        Figure(call.Name, $"Tickets created ({period})", created.Count.ToString(CultureInfo.InvariantCulture));
        Figure(call.Name, $"Tickets resolved ({period})", resolved.ToString(CultureInfo.InvariantCulture));
        if (average is not null) Figure(call.Name, $"Average CSAT ({period})", $"{average:0.00}/5 from {csat.Count}");
        return new
        {
            period, created = created.Count, resolved, openNow = open, openPastResolutionSla = breached,
            createdBySeverity = TicketSeverities.All.ToDictionary(s => s, s => created.Count(t => t.Severity == s)),
            averageCsat = average, csatRatings = csat.Count,
        };
    }

    private async Task<object> FailedPaymentsAsync(string tool, CancellationToken ct)
    {
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);
        var rows = (await db.BillingAccounts.AsNoTracking().Where(a => BillingStatuses.OverdueStatuses.Contains(a.Status)).ToListAsync(ct))
            .Select(a => new
            {
                a, mrr = BillingMath.MrrCents(a, a.PlanCode is not null && plans.TryGetValue(a.PlanCode, out var p) ? p : null, now),
            })
            .OrderByDescending(x => x.mrr).ToList();
        Figure(tool, "Failed payments", $"{rows.Count} ({Money(rows.Sum(r => r.mrr))} MRR)");
        return new
        {
            count = rows.Count, mrrAtRisk = Money(rows.Sum(r => r.mrr)),
            accounts = rows.Take(50).Select(x => new
            {
                customer = OrgNumbers.Format(x.a.OrgNumber), practice = x.a.PracticeName, plan = x.a.PlanCode,
                mrr = Money(x.mrr), paymentMethod = x.a.PaymentMethodType,
            }),
        };
    }

    private async Task<object> HealthAsync(AiToolCall call, CancellationToken ct)
    {
        var a = await FindAsync(Text(call, "orgNumber", 20) ?? throw new ArgumentException("orgNumber is required."), null, ct);
        if (a is null) return "No customer matches that number.";
        var health = (await new CustomerHealthService(db).ScoreAllAsync(now, ct, a.Id)).FirstOrDefault();
        if (health is null) return "That customer isn't active (trial, active or past due), so it has no health score.";
        Figure(call.Name, $"{a.PracticeName} health", $"{health.Score}/100 ({health.Band})");
        return new { customer = health.OrgNumber, practice = health.PracticeName, health.Score, health.Band,
            reasons = health.Reasons.Select(r => new { r.Label, r.Points }), suggestedActions = health.Actions };
    }

    private async Task<object> AtRiskAsync(AiToolCall call, CancellationToken ct)
    {
        var limit = Limit(call, 10);
        var all = await new CustomerHealthService(db).ScoreAllAsync(now, ct);
        var risky = all.Where(h => h.Band != HealthBands.Healthy).Take(limit).ToList();
        Figure(call.Name, "Customers at risk", all.Count(h => h.Band == HealthBands.AtRisk).ToString(CultureInfo.InvariantCulture));
        Figure(call.Name, "Customers to watch", all.Count(h => h.Band == HealthBands.Watch).ToString(CultureInfo.InvariantCulture));
        return new
        {
            atRisk = all.Count(h => h.Band == HealthBands.AtRisk), watch = all.Count(h => h.Band == HealthBands.Watch),
            customers = risky.Select(h => new { customer = h.OrgNumber, practice = h.PracticeName, h.Status, h.Score,
                h.Band, reasons = h.Reasons.Select(r => r.Label), nextAction = h.Actions.FirstOrDefault() }),
        };
    }
}
