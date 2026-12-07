using System.Security.Claims;
using System.Text;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Security;

namespace Kavanii.BackOffice.Api.Analytics;

public sealed record RevenueRunRequest(bool? Rebuild);

public sealed record RevenueSettingsRequest(decimal? GrossMarginPercent);

public static class RevenueAuditActions
{
    public const string Export = "revenue.export";
    public const string Snapshots = "revenue.snapshots";
    public const string Settings = "revenue.settings";
}

/// <summary>
/// Revenue analytics (Phase 6): MRR movements, retention rates, LTV, trial cohorts, drill-down, exports and the methods.
/// Reading needs customers.revenue:view; running snapshots and setting the gross margin need billing.forecast:edit (the
/// people who own the forecast assumptions).
/// </summary>
public static class RevenueEndpoints
{
    public const int MaxRangeMonths = 36;

    public static void MapRevenueEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/revenue").WithTags("Revenue").RequireAuthorization(Perms.Policy(Perms.RevenueView));
        view.MapGet("/summary", Summary);
        view.MapGet("/accounts", Accounts);
        view.MapGet("/export.csv", (string? from, string? to, string? compare, ClaimsPrincipal user,
            RevenueReportService report, AuditLog audit, CancellationToken ct) => Export("csv", from, to, compare, user, report, audit, ct));
        view.MapGet("/export.xlsx", (string? from, string? to, string? compare, ClaimsPrincipal user,
            RevenueReportService report, AuditLog audit, CancellationToken ct) => Export("xlsx", from, to, compare, user, report, audit, ct));
        view.MapGet("/report", (string? from, string? to, string? compare, ClaimsPrincipal user,
            RevenueReportService report, AuditLog audit, CancellationToken ct) => Export("html", from, to, compare, user, report, audit, ct));

        var manage = app.MapGroup("/api/revenue").WithTags("Revenue")
            .RequireAuthorization(Perms.Policy(Perms.RevenueView))
            .RequireAuthorization(Perms.Policy(Perms.ForecastEdit));
        manage.MapPost("/snapshots/run", Run);
        manage.MapPut("/settings", SaveSettings);
    }

    /// <summary>Reads from/to (yyyy-MM). Defaults to the last 12 months. Null + a problem when they don't make sense.</summary>
    internal static (DateTime From, DateTime To, IResult? Problem) Range(string? from, string? to, RevenueReportService report)
    {
        var (defaultFrom, defaultTo) = report.DefaultRange();
        var f = defaultFrom;
        var t = defaultTo;
        if (!string.IsNullOrWhiteSpace(from) && !RevenueMonths.TryParse(from, out f))
            return (default, default, Bad("Use the form 2026-01 for the first month."));
        if (!string.IsNullOrWhiteSpace(to) && !RevenueMonths.TryParse(to, out t))
            return (default, default, Bad("Use the form 2026-12 for the last month."));
        if (string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(to)) f = t.AddMonths(-11);
        if (t > defaultTo) t = defaultTo;
        if (f > t) return (default, default, Bad("The first month must be on or before the last month."));
        if (RevenueMonths.Count(f, t) > MaxRangeMonths)
            return (default, default, Bad($"Choose up to {MaxRangeMonths} months at a time."));
        return (f, t, null);
    }

    private static string Compare(string? compare) => (compare ?? "previous").Trim().ToLowerInvariant() switch
    {
        "none" => "none",
        "year" => "year",
        _ => "previous",
    };

    private static async Task<IResult> Summary(string? from, string? to, string? compare, RevenueReportService report,
        CancellationToken ct)
    {
        var (f, t, problem) = Range(from, to, report);
        if (problem is not null) return problem;
        return Results.Ok(await report.SummaryAsync(f, t, Compare(compare), ct));
    }

    private static async Task<IResult> Accounts(string? from, string? to, string? movement, RevenueReportService report,
        CancellationToken ct)
    {
        var (f, t, problem) = Range(from, to, report);
        if (problem is not null) return problem;
        var m = (movement ?? "all").Trim().ToLowerInvariant();
        if (m is not ("all" or "paying") && !MrrMovements.All.Contains(m))
            return Bad("Choose new, expansion, contraction, churned, reactivation, paying or all.");
        return Results.Ok(await report.AccountsAsync(f, t, m, ct));
    }

    private static async Task<IResult> Export(string format, string? from, string? to, string? compare,
        ClaimsPrincipal user, RevenueReportService report, AuditLog audit, CancellationToken ct)
    {
        var (f, t, problem) = Range(from, to, report);
        if (problem is not null) return problem;
        var summary = await report.SummaryAsync(f, t, Compare(compare), ct);
        var name = $"kavanii-revenue-{summary.From}-to-{summary.To}";
        await audit.WriteStaffAsync(user, RevenueAuditActions.Export, name, AuditStatus.Success,
            $"Revenue analytics exported as {format.ToUpperInvariant()} ({summary.From} to {summary.To}).");
        return format switch
        {
            "csv" => Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(RevenueExports.Csv(summary))).ToArray(),
                "text/csv", name + ".csv"),
            "xlsx" => Results.File(RevenueExports.Xlsx(summary), XlsxWriter.ContentType, name + ".xlsx"),
            _ => Results.Content(RevenueExports.Html(summary), "text/html; charset=utf-8"),
        };
    }

    private static async Task<IResult> Run(RevenueRunRequest? request, ClaimsPrincipal user,
        RevenueSnapshotService snapshots, AuditLog audit, CancellationToken ct)
    {
        var result = await snapshots.RunAsync(request?.Rebuild == true, ct);
        await audit.WriteStaffAsync(user, RevenueAuditActions.Snapshots, "revenue snapshots", AuditStatus.Success,
            $"{result.MonthsWritten} months worked out ({result.FirstMonth} to {result.LastMonth}), {result.Rows} account rows" +
            (request?.Rebuild == true ? ", rebuilt from history." : "."));
        return Results.Ok(result);
    }

    private static async Task<IResult> SaveSettings(RevenueSettingsRequest? request, ClaimsPrincipal user,
        RevenueReportService report, AuditLog audit, CancellationToken ct)
    {
        if (request?.GrossMarginPercent is not { } margin || margin <= 0 || margin > 100)
            return Bad("Gross margin must be more than 0% and at most 100%.");
        if (decimal.Round(margin, 1) != margin) return Bad("Use at most one decimal place for the gross margin.");
        var before = await report.SettingsAsync(ct);
        await report.SaveMarginAsync(margin, ct);
        await audit.WriteStaffAsync(user, RevenueAuditActions.Settings, RevenueReportService.MarginSettingKey,
            AuditStatus.Success, $"Gross margin for LTV changed from {before.GrossMarginPercent:0.#}% to {margin:0.#}%.");
        return Results.Ok(await report.SettingsAsync(ct));
    }

    private static IResult Bad(string title) => Results.Problem(title: title, statusCode: StatusCodes.Status400BadRequest);
}
