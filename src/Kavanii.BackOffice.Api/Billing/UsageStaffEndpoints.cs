using System.Globalization;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

public sealed record UsagePullRequest(DateOnly? From, DateOnly? To);

public sealed record UnitCostRequest(string? Key, decimal? Value, DateOnly? EffectiveFrom, string? Note);

public sealed record UnitCostDto(long Id, string Key, string Label, string Unit, decimal Value, DateOnly EffectiveFrom,
    string? Note, string? CreatedBy, DateTime CreatedUtc, bool InForce);

public sealed record CreditNoticeDto(long Id, string CreditType, int Threshold, string Status, long Balance,
    long CycleStartBalance, int Attempts, string? DeliverySummary, string? LastError, DateTime CreatedUtc, DateTime? SentUtc);

public sealed record AccountUsageDto(UsageTotals ThisMonth, UsageTotals LastMonth, long? SmsBalance, long? AiBalance,
    DateOnly? BalanceDate, IReadOnlyList<CreditNoticeDto> Notices, UsagePullOutcome? LastPull);

/// <summary>
/// Phase 5, usage and credits: each practice's usage from Kavanii, what it costs Kavanii, the margin, and the credit notices
/// sent. Usage on an account is a billing view; costs and margin are money, so they also need customers.revenue:view.
/// </summary>
public static class UsageStaffEndpoints
{
    public const string AuditPull = "billing.usage-pull";
    public const string AuditCost = "billing.unit-cost";
    public const string AuditExport = "billing.margin-export";
    public const string AuditNotices = "billing.credit-notices";

    public static void MapUsageStaffEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/billing").WithTags("Billing").RequireAuthorization(Policies.BillingView);
        view.MapGet("/accounts/{id:guid}/usage", AccountUsage);
        view.MapGet("/usage/status", async (BackOfficeDbContext db, CancellationToken ct) =>
            Results.Ok(new { lastPull = await UsagePullService.LastAsync(db, ct) }));

        var act = app.MapGroup("/api/billing").WithTags("Billing").RequireAuthorization(Policies.Billing);
        act.MapPost("/accounts/{id:guid}/usage/refresh", RefreshAccount);
        act.MapPost("/usage/pull", Pull);
        act.MapPost("/credit-notices/run", RunNotices);

        var money = app.MapGroup("/api/billing").WithTags("Billing")
            .RequireAuthorization(Policies.BillingView, Perms.Policy(Perms.RevenueView));
        money.MapGet("/costs", Costs);
        money.MapGet("/margin", Margin);
        money.MapGet("/margin.csv", MarginCsv);
        money.MapPost("/costs", AddCost).RequireAuthorization(Policies.Billing);
    }

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    private static IResult NotFound() => Problem(StatusCodes.Status404NotFound, "That billing account wasn't found.");

    // ---------- Account usage ----------

    private static async Task<IResult> AccountUsage(Guid id, BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        return Results.Ok(await UsageFor(a, db, clock, ct));
    }

    public static async Task<AccountUsageDto> UsageFor(BillingAccount a, BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var today = SydneyDates.Today(clock);
        var (thisFrom, thisTo) = SydneyDates.Month(today.Year, today.Month);
        var last = thisFrom.AddMonths(-1);
        var (lastFrom, lastTo) = SydneyDates.Month(last.Year, last.Month);
        var rows = await db.PracticeUsageDays.AsNoTracking()
            .Where(r => r.PracticeId == a.PracticeId && r.Date >= lastFrom && r.Date <= thisTo).ToListAsync(ct);
        var latest = await db.PracticeUsageDays.AsNoTracking().Where(r => r.PracticeId == a.PracticeId)
            .OrderByDescending(r => r.Date).FirstOrDefaultAsync(ct);
        var notices = (await db.CreditNotices.AsNoTracking().Where(n => n.PracticeId == a.PracticeId).ToListAsync(ct))
            .OrderByDescending(n => n.CreatedUtc).ThenByDescending(n => n.Id).Take(20).Select(ToDto).ToList();
        return new AccountUsageDto(
            UsageTotals.Of(thisFrom, thisTo, rows.Where(r => r.Date >= thisFrom).ToList()),
            UsageTotals.Of(lastFrom, lastTo, rows.Where(r => r.Date <= lastTo).ToList()),
            latest?.SmsClosingBalance, latest?.AiClosingBalance, latest?.Date, notices, await UsagePullService.LastAsync(db, ct));
    }

    public static CreditNoticeDto ToDto(CreditNotice n) => new(n.Id, n.CreditType, n.Threshold, n.Status, n.Balance,
        n.CycleStartBalance, n.Attempts, n.DeliverySummary, n.LastError, n.CreatedUtc, n.SentUtc);

    private static async Task<IResult> RefreshAccount(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, UsagePullService pull,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        var today = SydneyDates.Today(clock);
        var from = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        try
        {
            var rows = await pull.PullPracticeAsync(a.PracticeId, from, today, ct);
            if (rows is null) return Problem(StatusCodes.Status404NotFound, "Kavanii doesn't know this practice.");
            await audit.WriteStaffAsync(user, AuditPull, $"{a.PracticeName} ({a.PracticeId})", AuditStatus.Success,
                $"Refreshed usage from {from:d MMM yyyy} to {today:d MMM yyyy} ({rows} days).");
        }
        catch (KavaniiServiceException e)
        {
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
        return Results.Ok(await UsageFor(a, db, clock, ct));
    }

    private static async Task<IResult> Pull(UsagePullRequest? request, ClaimsPrincipal user, UsagePullService pull,
        KavaniiServiceClient kavanii, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!kavanii.IsConfigured) return Problem(StatusCodes.Status409Conflict, "The Kavanii connection isn't set up yet.");
        var today = SydneyDates.Today(clock);
        var to = request?.To ?? today;
        var from = request?.From ?? today.AddDays(-UsagePullService.RecentDays);
        if (to < from) return Problem(StatusCodes.Status400BadRequest, "The end date is before the start date.");
        if (to > today) return Problem(StatusCodes.Status400BadRequest, "The end date can't be in the future.");
        if (to.DayNumber - from.DayNumber + 1 > UsagePullService.MaxDays)
            return Problem(StatusCodes.Status400BadRequest, $"Pull at most {UsagePullService.MaxDays} days at a time.");
        try
        {
            var result = await pull.PullAsync(from, to, ct);
            await audit.WriteStaffAsync(user, AuditPull, "Kavanii usage", AuditStatus.Success,
                $"Pulled usage from {from:d MMM yyyy} to {to:d MMM yyyy}: {result.Practices} practices, {result.Rows} days.");
            return Results.Ok(result);
        }
        catch (KavaniiServiceException e)
        {
            await audit.WriteStaffAsync(user, AuditPull, "Kavanii usage", AuditStatus.Failure, e.Message);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static async Task<IResult> RunNotices(ClaimsPrincipal user, CreditNoticeJob job, KavaniiServiceClient kavanii,
        AuditLog audit, CancellationToken ct)
    {
        if (!kavanii.IsConfigured) return Problem(StatusCodes.Status409Conflict, "The Kavanii connection isn't set up yet.");
        try
        {
            var result = await job.RunAsync(ct);
            await audit.WriteStaffAsync(user, AuditNotices, "Credit notices", AuditStatus.Success,
                $"Checked {result.Checked} balances: {result.Sent} sent, {result.Failed} not sent, {result.Covered} covered by a higher one.");
            return Results.Ok(result);
        }
        catch (KavaniiServiceException e)
        {
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    // ---------- Costs ----------

    private static async Task<IResult> Costs(BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var rows = await db.UnitCosts.AsNoTracking().ToListAsync(ct);
        var today = SydneyDates.Today(clock);
        var inForce = rows.Where(r => r.EffectiveFrom <= today).GroupBy(r => r.Key)
            .Select(g => g.MaxBy(r => r.EffectiveFrom)!.Id).ToHashSet();
        return Results.Ok(new
        {
            keys = UnitCostKeys.All.Select(k => new { key = k.Key, label = k.Label, unit = k.Unit }),
            items = rows.OrderBy(r => r.Key).ThenByDescending(r => r.EffectiveFrom).Select(r => ToDto(r, inForce.Contains(r.Id))),
        });
    }

    private static UnitCostDto ToDto(UnitCost r, bool inForce)
    {
        var meta = UnitCostKeys.All.FirstOrDefault(k => k.Key == r.Key);
        return new UnitCostDto(r.Id, r.Key, meta.Label ?? r.Key, meta.Unit ?? "", r.Value, r.EffectiveFrom, r.Note, r.CreatedBy,
            r.CreatedUtc, inForce);
    }

    public const decimal MaxCostValue = 100000m;

    private static async Task<IResult> AddCost(UnitCostRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var key = (request?.Key ?? "").Trim();
        if (!UnitCostKeys.IsKnown(key)) return Problem(StatusCodes.Status400BadRequest, "Choose what the cost is for.");
        if (request!.Value is not { } value || value < 0 || value > MaxCostValue)
            return Problem(StatusCodes.Status400BadRequest, "Enter a cost of 0 or more.");
        if (key == UnitCostKeys.StripePercent && value > 100)
            return Problem(StatusCodes.Status400BadRequest, "A percent can't be more than 100.");
        if (request.EffectiveFrom is not { } from) return Problem(StatusCodes.Status400BadRequest, "Choose the date the cost starts.");
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note is { Length: > 300 }) return Problem(StatusCodes.Status400BadRequest, "Keep the note to 300 characters.");

        // Costs are never changed in place: a new cost starts after the newest one, so past margins stay as they were.
        var newest = await db.UnitCosts.Where(c => c.Key == key).OrderByDescending(c => c.EffectiveFrom)
            .Select(c => (DateOnly?)c.EffectiveFrom).FirstOrDefaultAsync(ct);
        if (newest is { } n && from <= n)
            return Problem(StatusCodes.Status400BadRequest, $"The start date must be after {n:d MMM yyyy}, when the current cost started.");

        var row = new UnitCost
        {
            Key = key, Value = value, EffectiveFrom = from, Note = note,
            CreatedBy = user.FindFirst(StaffClaims.Name)?.Value ?? user.FindFirst(StaffClaims.Subject)?.Value,
            CreatedUtc = clock.GetUtcNow().UtcDateTime,
        };
        db.UnitCosts.Add(row);
        await db.SaveChangesAsync(ct);
        var meta = UnitCostKeys.All.First(k => k.Key == key);
        await audit.WriteStaffAsync(user, AuditCost, meta.Label, AuditStatus.Success,
            $"{meta.Label}: {value.ToString("0.######", CultureInfo.InvariantCulture)} {meta.Unit} from {from:d MMM yyyy}.");
        return Results.Ok(ToDto(row, from <= SydneyDates.Today(clock)));
    }

    // ---------- Margin ----------

    private static bool TryMonth(string? month, TimeProvider clock, out int year, out int m)
    {
        var today = SydneyDates.Today(clock);
        (year, m) = (today.Year, today.Month);
        if (string.IsNullOrWhiteSpace(month)) return true;
        if (!DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
        if (parsed.Year < 2020 || new DateOnly(parsed.Year, parsed.Month, 1) > today) return false;
        (year, m) = (parsed.Year, parsed.Month);
        return true;
    }

    private static async Task<IResult> Margin(string? month, BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!TryMonth(month, clock, out var year, out var m))
            return Problem(StatusCodes.Status400BadRequest, "Choose a month from 2020 up to this month.");
        return Results.Ok(await MarginCalculator.BuildAsync(db, year, m, clock, ct));
    }

    private static async Task<IResult> MarginCsv(string? month, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (!TryMonth(month, clock, out var year, out var m))
            return Problem(StatusCodes.Status400BadRequest, "Choose a month from 2020 up to this month.");
        var report = await MarginCalculator.BuildAsync(db, year, m, clock, ct);
        await audit.WriteStaffAsync(user, AuditExport, "Costs and margin", AuditStatus.Success,
            $"Downloaded the margin for {report.Month} ({report.Practices.Count} practices).");
        var bytes = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(MarginCalculator.Csv(report))).ToArray();
        return Results.File(bytes, "text/csv", $"kavanii-margin-{report.Month}.csv");
    }
}
