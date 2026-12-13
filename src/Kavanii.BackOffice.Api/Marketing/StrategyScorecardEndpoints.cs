using System.Globalization;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Analytics;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public static partial class MarketingEndpoints
{
    public const string ScorecardAuditAction = "marketing.scorecard";

    // Reading is for anyone who can see marketing; changes need marketing edit (the default for /scorecard in ManagePermsFor).
    private static void MapScorecardEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/scorecard", GetScorecard);
        view.MapGet("/scorecard/summary", GetScorecardSummary);
        view.MapGet("/scorecard/costs", ListCosts);
        manage.MapPut("/scorecard/targets", SaveScorecardTargets);
        manage.MapPost("/scorecard/costs", AddCost);
        manage.MapDelete("/scorecard/costs/{id:guid}", DeleteCost);
        manage.MapPut("/scorecard/channels", SaveChannelPlan);
        manage.MapPost("/scorecard/seed", SeedRoadmap);
        manage.MapPost("/scorecard/roadmap", AddRoadmapItem);
        manage.MapPut("/scorecard/roadmap/{id:guid}", UpdateRoadmapItem);
        manage.MapDelete("/scorecard/roadmap/{id:guid}", DeleteRoadmapItem);
        manage.MapPut("/scorecard/gates/{id:guid}", UpdateGate);
    }

    private static async Task<IResult> GetScorecard(BackOfficeDbContext db, RevenueSnapshotService snapshots, TimeProvider clock,
        CancellationToken ct)
    {
        await snapshots.EnsureFreshAsync(ct);
        return Results.Ok(await new ScorecardService(db).BuildAsync(Now(clock), ct));
    }

    private static async Task<IResult> GetScorecardSummary(BackOfficeDbContext db, RevenueSnapshotService snapshots, TimeProvider clock,
        CancellationToken ct)
    {
        await snapshots.EnsureFreshAsync(ct);
        return Results.Ok(await new ScorecardService(db).SummaryAsync(Now(clock), ct));
    }

    private static async Task<IResult> SaveScorecardTargets(ScorecardTargetsRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Enter the targets.");
        var errors = new Dictionary<string, string[]>();
        void Range(string key, decimal? v, decimal min, decimal max)
        {
            if (v is not null && (v < min || v > max))
                errors[key] = [$"Between {min.ToString("0.##", CultureInfo.InvariantCulture)} and {max.ToString("N0", CultureInfo.InvariantCulture)}."];
        }
        Range("targetMrrDollars", r.TargetMrrDollars, 1, 100_000_000);
        Range("visitorToTrialPercent", r.VisitorToTrialPercent, 0.01m, 100);
        Range("activationPercent", r.ActivationPercent, 1, 100);
        Range("trialToPaidPercent", r.TrialToPaidPercent, 1, 100);
        Range("costPerTrialMaxDollars", r.CostPerTrialMaxDollars, 1, 100_000);
        Range("cacMaxDollars", r.CacMaxDollars, 1, 1_000_000);
        Range("paybackMaxMonths", r.PaybackMaxMonths, 0.5m, 120);
        Range("monthlyChurnMaxPercent", r.MonthlyChurnMaxPercent, 0, 100);
        Range("nrrMinPercent", r.NrrMinPercent, 1, 1000);
        Range("creditRevenuePerPracticeDollars", r.CreditRevenuePerPracticeDollars, 0, 100_000);
        Range("salesLedLeadToDemoPercent", r.SalesLedLeadToDemoPercent, 1, 100);
        if (r.SalesLedMinPractitioners is < 1 or > 1000) errors["salesLedMinPractitioners"] = ["Between 1 and 1,000."];
        if (errors.Count > 0) return Results.ValidationProblem(errors, title: "Check the targets.");

        var row = await db.Set<ScorecardTargets>().FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (row is null) db.Set<ScorecardTargets>().Add(row = new ScorecardTargets());
        row.TargetMrrDollars = r.TargetMrrDollars ?? row.TargetMrrDollars;
        row.VisitorToTrialPercent = r.VisitorToTrialPercent ?? row.VisitorToTrialPercent;
        row.ActivationPercent = r.ActivationPercent ?? row.ActivationPercent;
        row.TrialToPaidPercent = r.TrialToPaidPercent ?? row.TrialToPaidPercent;
        row.CostPerTrialMaxDollars = r.CostPerTrialMaxDollars ?? row.CostPerTrialMaxDollars;
        row.CacMaxDollars = r.CacMaxDollars ?? row.CacMaxDollars;
        row.PaybackMaxMonths = r.PaybackMaxMonths ?? row.PaybackMaxMonths;
        row.MonthlyChurnMaxPercent = r.MonthlyChurnMaxPercent ?? row.MonthlyChurnMaxPercent;
        row.NrrMinPercent = r.NrrMinPercent ?? row.NrrMinPercent;
        row.CreditRevenuePerPracticeDollars = r.CreditRevenuePerPracticeDollars ?? row.CreditRevenuePerPracticeDollars;
        row.SalesLedLeadToDemoPercent = r.SalesLedLeadToDemoPercent ?? row.SalesLedLeadToDemoPercent;
        row.SalesLedMinPractitioners = r.SalesLedMinPractitioners ?? row.SalesLedMinPractitioners;
        row.UpdatedBy = Clip(StaffName(user), 200);
        row.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ScorecardAuditAction, null, AuditStatus.Success,
            $"scorecard targets: MRR ${row.TargetMrrDollars:N0}, activation {row.ActivationPercent}%, CAC ${row.CacMaxDollars:N0}");
        return Results.Ok(ScorecardService.ToDto(row, true));
    }

    // ---------- Cost ledger ----------

    private static async Task<IResult> ListCosts(string? from, string? to, BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var today = ScorecardService.SydneyToday(Now(clock));
        var end = ParseMonth(to) ?? new DateOnly(today.Year, today.Month, 1);
        var start = ParseMonth(from) ?? end.AddMonths(-5);
        if (start > end) (start, end) = (end, start);
        var plan = await db.Set<StrategyChannelPlan>().AsNoTracking().ToDictionaryAsync(p => p.Key, p => p.Label, ct);
        string ChannelLabel(string key) => key == MarketingCostChannels.General ? "General"
            : plan.GetValueOrDefault(key) ?? ScorecardDefaults.Channels.FirstOrDefault(c => c.Key == key).Label ?? key;
        var rows = await db.Set<MarketingCostEntry>().AsNoTracking().Where(c => c.Month >= start && c.Month <= end).ToListAsync(ct);
        var items = rows.OrderByDescending(c => c.Month).ThenByDescending(c => c.CreatedUtc)
            .Select(c => new ScorecardCost(c.Id, c.Month, c.Channel, ChannelLabel(c.Channel), c.Kind, MarketingCostKinds.Label(c.Kind),
                c.AmountDollars, c.Note, c.CreatedBy, c.CreatedUtc)).ToList();
        var adSpend = await db.Set<AdSpendDay>().AsNoTracking().Where(s => s.Date >= start && s.Date < end.AddMonths(1))
            .Select(s => new { s.Date, s.Spend }).ToListAsync(ct);
        var months = new List<object>();
        for (var m = start; m <= end; m = m.AddMonths(1))
        {
            var next = m.AddMonths(1);
            var ledger = rows.Where(c => c.Month >= m && c.Month < next).Sum(c => c.AmountDollars);
            var ads = adSpend.Where(s => s.Date >= m && s.Date < next).Sum(s => s.Spend);
            months.Add(new { month = m.ToString("yyyy-MM", CultureInfo.InvariantCulture), ledger, ads, total = ledger + ads });
        }
        return Results.Ok(new
        {
            from = start.ToString("yyyy-MM", CultureInfo.InvariantCulture), to = end.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            items, months,
            kinds = MarketingCostKinds.All.Select(k => new { key = k, label = MarketingCostKinds.Label(k) }),
            channels = new[] { new { key = MarketingCostChannels.General, label = "General" } }
                .Concat((plan.Count > 0 ? plan.Select(p => (p.Key, p.Value)) : ScorecardDefaults.Channels.Select(c => (c.Key, c.Label)))
                    .Select(c => new { key = c.Item1, label = c.Item2 })),
        });
    }

    private static DateOnly? ParseMonth(string? text) =>
        DateOnly.TryParseExact((text ?? "") + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static async Task<IResult> AddCost(MarketingCostRequest? r, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Enter the cost.");
        var errors = new Dictionary<string, string[]>();
        var month = ParseMonth(r.Month);
        if (month is null) errors["month"] = ["Choose a month as YYYY-MM."];
        var kind = (r.Kind ?? "").Trim().ToLowerInvariant();
        if (!MarketingCostKinds.All.Contains(kind)) errors["kind"] = ["Choose what the cost was for."];
        var channel = string.IsNullOrWhiteSpace(r.Channel) ? MarketingCostChannels.General : r.Channel.Trim().ToLowerInvariant();
        var known = await db.Set<StrategyChannelPlan>().AnyAsync(p => p.Key == channel, ct) ||
                    ScorecardDefaults.Channels.Any(c => c.Key == channel) || channel == MarketingCostChannels.General;
        if (!known) errors["channel"] = ["Choose a channel from the plan, or General."];
        if (r.Amount is not > 0 || r.Amount > 10_000_000) errors["amount"] = ["Enter an amount in dollars, more than 0."];
        if (errors.Count > 0) return Results.ValidationProblem(errors, title: "Check the cost.");
        var row = new MarketingCostEntry
        {
            Month = month!.Value, Channel = channel, Kind = kind, AmountDollars = Math.Round(r.Amount!.Value, 2),
            Note = string.IsNullOrWhiteSpace(r.Note) ? null : Clip(r.Note.Trim(), 500), CreatedBy = Clip(StaffName(user), 200),
            CreatedUtc = Now(clock),
        };
        db.Set<MarketingCostEntry>().Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ScorecardAuditAction, row.Id.ToString(), AuditStatus.Success,
            $"cost added: {row.Month:yyyy-MM} {row.Kind} {row.Channel} ${row.AmountDollars:N2}");
        return Results.Ok(new { id = row.Id });
    }

    private static async Task<IResult> DeleteCost(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit, CancellationToken ct)
    {
        var row = await db.Set<MarketingCostEntry>().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (row is null) return Problem(StatusCodes.Status404NotFound, "That cost isn't there any more.");
        db.Set<MarketingCostEntry>().Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ScorecardAuditAction, id.ToString(), AuditStatus.Success,
            $"cost deleted: {row.Month:yyyy-MM} {row.Kind} {row.Channel} ${row.AmountDollars:N2}");
        return Results.Ok(new { deleted = true });
    }

    // ---------- Channel plan ----------

    private static async Task<IResult> SaveChannelPlan(ChannelPlanRequest? r, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        CancellationToken ct)
    {
        var rows = r?.Channels ?? [];
        if (rows.Count is 0 or > 20) return Bad("Enter between 1 and 20 channels.");
        var keys = new HashSet<string>();
        var plan = new List<StrategyChannelPlan>();
        foreach (var (row, i) in rows.Select((x, i) => (x, i)))
        {
            var label = (row.Label ?? "").Trim();
            var key = string.IsNullOrWhiteSpace(row.Key) ? Slug(label) : row.Key.Trim().ToLowerInvariant();
            if (label.Length is 0 or > 100) return Bad($"Channel {i + 1} needs a name of up to 100 characters.");
            if (key.Length is 0 or > 40 || key == MarketingCostChannels.General || !keys.Add(key))
                return Bad($"“{label}” needs a different name: two channels can't share one.");
            if (row.SharePercent is not >= 0 or > 100) return Bad($"“{label}”: share between 0 and 100.");
            if (row.MonthlyBudgetDollars is < 0 or > 10_000_000) return Bad($"“{label}”: budget of 0 or more.");
            plan.Add(new StrategyChannelPlan
            {
                Key = key, Label = label, SharePercent = row.SharePercent!.Value, MonthlyBudgetDollars = row.MonthlyBudgetDollars, SortOrder = i,
            });
        }
        var total = plan.Sum(p => p.SharePercent);
        if (Math.Abs(total - 100) > 0.5m) return Bad($"Shares add up to {total:0.#}%; make them add up to 100%.");
        db.Set<StrategyChannelPlan>().RemoveRange(await db.Set<StrategyChannelPlan>().ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        db.Set<StrategyChannelPlan>().AddRange(plan);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ScorecardAuditAction, null, AuditStatus.Success,
            "channel plan: " + string.Join(", ", plan.Select(p => $"{p.Label} {p.SharePercent:0.#}%")));
        return Results.Ok(new { saved = plan.Count });
    }

    private static string Slug(string label)
    {
        var chars = label.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray();
        var slug = string.Join("-", new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length <= 40 ? slug : slug[..40].TrimEnd('-');
    }

    // ---------- Roadmap and gates ----------

    private static async Task<IResult> SeedRoadmap(ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        var (items, gates) = await new ScorecardService(db).SeedAsync(Clip(StaffName(user), 200), Now(clock), ct);
        await audit.WriteStaffAsync(user, ScorecardAuditAction, null, AuditStatus.Success,
            $"strategy roadmap loaded: {items} items, {gates} gates");
        return Results.Ok(new { items, gates });
    }

    private static string? CheckRoadmap(RoadmapItemRequest r, bool creating)
    {
        if (creating && string.IsNullOrWhiteSpace(r.Title)) return "Enter what needs doing.";
        if (r.Title is { Length: > 300 }) return "Keep the item to 300 characters.";
        if (r.Phase is < 1 or > 4) return "Choose phase 1 to 4.";
        if (r.Status is not null && !RoadmapStatuses.All.Contains(r.Status)) return "Choose a status.";
        if (r.StartDate is { } s && r.DueDate is { } d && d < s) return "The due date can't be before the start.";
        if (r.Owner is { Length: > 200 }) return "Keep the owner to 200 characters.";
        if (r.Note is { Length: > 1000 }) return "Keep the note to 1,000 characters.";
        return null;
    }

    private static async Task<IResult> AddRoadmapItem(RoadmapItemRequest? r, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Enter the item.");
        if (CheckRoadmap(r, true) is { } problem) return Bad(problem);
        var phase = r.Phase ?? 1;
        var order = await db.Set<RoadmapItem>().Where(x => x.Phase == phase).MaxAsync(x => (int?)x.SortOrder, ct) ?? -1;
        var now = Now(clock);
        var row = new RoadmapItem
        {
            Phase = phase, Title = r.Title!.Trim(), Owner = Blank(r.Owner), StartDate = r.StartDate, DueDate = r.DueDate,
            Status = r.Status ?? RoadmapStatuses.NotStarted, Note = Blank(r.Note), SortOrder = order + 1,
            UpdatedBy = Clip(StaffName(user), 200), UpdatedUtc = now,
        };
        db.Set<RoadmapItem>().Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ScorecardAuditAction, row.Id.ToString(), AuditStatus.Success, $"roadmap item added: {row.Title}");
        return Results.Ok(ScorecardService.ToDto(row, ScorecardService.SydneyToday(now)));
    }

    private static async Task<IResult> UpdateRoadmapItem(Guid id, RoadmapItemRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Enter the change.");
        var row = await db.Set<RoadmapItem>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return Problem(StatusCodes.Status404NotFound, "That item isn't there any more.");
        if (CheckRoadmap(r with { StartDate = r.StartDate ?? row.StartDate, DueDate = r.DueDate ?? row.DueDate }, false) is { } problem)
            return Bad(problem);
        var oldStatus = row.Status;
        if (r.Phase is { } p) row.Phase = p;
        if (!string.IsNullOrWhiteSpace(r.Title)) row.Title = r.Title.Trim();
        if (r.Owner is not null) row.Owner = Blank(r.Owner);
        if (r.StartDate is not null) row.StartDate = r.StartDate;
        if (r.DueDate is not null) row.DueDate = r.DueDate;
        if (r.Status is not null) row.Status = r.Status;
        if (r.Note is not null) row.Note = Blank(r.Note);
        var now = Now(clock);
        row.UpdatedBy = Clip(StaffName(user), 200);
        row.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ScorecardAuditAction, id.ToString(), AuditStatus.Success,
            oldStatus == row.Status ? $"roadmap item changed: {row.Title}" : $"roadmap item {row.Status}: {row.Title}");
        return Results.Ok(ScorecardService.ToDto(row, ScorecardService.SydneyToday(now)));
    }

    private static async Task<IResult> DeleteRoadmapItem(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        CancellationToken ct)
    {
        var row = await db.Set<RoadmapItem>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return Problem(StatusCodes.Status404NotFound, "That item isn't there any more.");
        db.Set<RoadmapItem>().Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ScorecardAuditAction, id.ToString(), AuditStatus.Success, $"roadmap item deleted: {row.Title}");
        return Results.Ok(new { deleted = true });
    }

    private static async Task<IResult> UpdateGate(Guid id, GateRequest? r, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Enter the change.");
        var gate = await db.Set<StrategyGate>().FirstOrDefaultAsync(g => g.Id == id, ct);
        if (gate is null) return Problem(StatusCodes.Status404NotFound, "That check isn't there any more.");
        if (r.Threshold is { } t)
        {
            if (t < 0 || t > 1_000_000) return Bad("Enter a threshold of 0 or more.");
            gate.Threshold = t;
        }
        if (r.CheckDate is { } d) gate.CheckDate = d;
        string detail;
        if (r.ClearDecision == true)
        {
            gate.Decision = null;
            gate.DecisionNote = null;
            gate.DecidedBy = null;
            gate.DecidedUtc = null;
            detail = "decision cleared";
        }
        else if (r.Decision is not null)
        {
            if (r.Decision is not ("go" or "hold")) return Bad("Choose go or hold.");
            if (string.IsNullOrWhiteSpace(r.Note)) return Bad("Say why, so the decision makes sense later.");
            gate.Decision = r.Decision;
            gate.DecisionNote = Clip(r.Note.Trim(), 500);
            gate.DecidedBy = Clip(StaffName(user), 200);
            gate.DecidedUtc = Now(clock);
            detail = $"decision {r.Decision}: {gate.DecisionNote}";
        }
        else detail = $"threshold {gate.Threshold}, check {gate.CheckDate:yyyy-MM-dd}";
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ScorecardAuditAction, id.ToString(), AuditStatus.Success, $"{gate.Name}: {detail}");
        return Results.Ok(new { saved = true });
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
