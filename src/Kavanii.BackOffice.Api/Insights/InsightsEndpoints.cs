using System.Globalization;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Dashboard;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Insights;

public sealed record InsightsOverviewDto(bool AiConnected, bool AskAvailable, bool SeesMoney, bool CanFollowUp,
    bool CanEditForecast, bool IsAdmin, IReadOnlyList<string> SuggestedQuestions);

public sealed record AskRequest(string? Question);

public sealed record AskToolDto(string Name, string Input, bool Ok);

/// <param name="Connected">false = AI isn't available for this feature here (nothing was sent).</param>
public sealed record AskResponse(bool Connected, bool Ok, string? Answer, string? Error, IReadOnlyList<AskToolDto> ToolsUsed,
    IReadOnlyList<InsightFigure> Figures);

public sealed record HealthListDto(DateTime GeneratedUtc, int Healthy, int Watch, int AtRisk,
    IReadOnlyList<CustomerHealthDto> Customers);

public sealed record HealthExplainDto(bool Connected, bool Ok, string? Explanation, string? Error);

/// <summary>
/// Phase 5 Insights. Every role that sees customers can use it except Technical (the policy refuses them). Money is
/// shown only to Admin, Platform Owner, Billing and Sales, exactly as on the dashboard. AI use is logged by the AI module
/// (tokens only); questions and answers aren't stored.
/// </summary>
public static class InsightsEndpoints
{
    public const int MaxQuestion = 500;

    public static readonly string[] MoneyQuestions =
    [
        "What's our MRR and how has churn looked this month?",
        "Which failed payments put the most revenue at risk?",
    ];

    public static readonly string[] GeneralQuestions =
    [
        "Which trials end this week and how likely are they to convert?",
        "Which customers are at risk of leaving, and why?",
        "How many S1 and S2 tickets are open right now?",
        "How did support go over the last 30 days?",
    ];

    public static void MapInsightsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/insights").WithTags("Insights").RequireAuthorization(Policies.CustomersView);
        group.MapGet("/overview", Overview);
        group.MapPost("/ask", Ask);
        group.MapGet("/health", Health);
        group.MapPost("/health/{accountId:guid}/explain", Explain);
        group.MapGet("/forecast", Forecast);
        group.MapPut("/forecast/assumptions", SaveAssumptions).RequireAuthorization(Policies.Billing);
        group.MapGet("/follow-ups", FollowUps).RequireAuthorization(Policies.Trials);
        group.MapPost("/follow-ups/drafts", CreateDraft).RequireAuthorization(Policies.Trials);
        group.MapPut("/follow-ups/drafts/{id:guid}", UpdateDraft).RequireAuthorization(Policies.Trials);
    }

    private static string Role(ClaimsPrincipal user) => user.FindFirst(StaffClaims.Role)?.Value ?? "";

    private static bool Is(ClaimsPrincipal user, params StaffRole[] roles) => roles.Any(r => Role(user) == r.ToString());

    private static (Guid Id, string Name) Me(ClaimsPrincipal user) =>
        (Guid.TryParse(user.FindFirst(StaffClaims.Subject)?.Value, out var id) ? id : Guid.Empty,
            user.FindFirst(StaffClaims.Name)?.Value ?? "Staff");

    private static DateTime Now(TimeProvider clock) => clock.GetUtcNow().UtcDateTime;

    private static IResult Overview(ClaimsPrincipal user, IAiFeatures features, IAiClient ai)
    {
        var money = DashboardEndpoints.SeesMoney(user);
        return Results.Ok(new InsightsOverviewDto(ai.IsConfigured,
            features.IsAvailable(AiPurposes.InsightsAsk, customerSensitive: true), money,
            Is(user, StaffRole.Admin, StaffRole.PlatformOwner, StaffRole.Sales),
            Is(user, StaffRole.Admin, StaffRole.PlatformOwner, StaffRole.Billing),
            Is(user, StaffRole.Admin, StaffRole.PlatformOwner),
            money ? [.. MoneyQuestions, .. GeneralQuestions] : GeneralQuestions));
    }

    // ---------- Ask Kavanii Back Office ----------

    private static async Task<IResult> Ask(AskRequest body, ClaimsPrincipal user, BackOfficeDbContext db,
        IAiToolClient ai, IAiFeatures features, TimeProvider clock, CancellationToken ct)
    {
        var question = body.Question?.Trim() ?? "";
        if (question.Length is 0 or > MaxQuestion)
            return Results.ValidationProblem(new Dictionary<string, string[]>
                { ["question"] = [$"Ask a question of up to {MaxQuestion} characters."] });

        // Reads customer records, so it's customer-sensitive: Australian-hosted AI only.
        if (!features.IsAvailable(AiPurposes.InsightsAsk, customerSensitive: true))
            return Results.Ok(new AskResponse(false, false, null,
                ai.IsConfigured ? AiResult.NotConnectedInAustralia.Error : AiResult.NotConnected.Error, [], []));

        var now = Now(clock);
        var money = DashboardEndpoints.SeesMoney(user);
        var tools = new InsightsToolbox(db, now, money);
        var system =
            "You answer questions from Kavanii staff about Kavanii's own business (customers are allied health practices " +
            "using Kavanii). Use only the tools; never guess or estimate a figure the tools didn't give. After each " +
            "figure, cite the tool it came from in square brackets, for example [get_revenue_summary]. Money is AUD " +
            "excluding GST. Keep answers short, in plain Australian English, with a list when it helps. If the tools " +
            "can't answer, say so. Never include patient information or contact details.\n" +
            $"Today is {now:yyyy-MM-dd} (UTC). The person asking is in the {Role(user)} role" +
            (money ? "." : " and can't see money figures: don't give or estimate any revenue, MRR or prices.");
        var result = await ai.RunToolsAsync(new AiToolRequest(AiPurposes.InsightsAsk, system, question, tools.Definitions,
            MaxTokens: 4000, MaxTurns: 6, CustomerSensitive: true), tools.ExecuteAsync, ct);
        return Results.Ok(new AskResponse(true, result.Ok, result.Ok ? result.Text : null, result.Error,
            result.Calls.Select(c => new AskToolDto(c.Name, c.InputJson, c.Ok)).ToList(), tools.Figures));
    }

    // ---------- Customer health ----------

    private static async Task<IResult> Health(string? band, BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var all = await new CustomerHealthService(db).ScoreAllAsync(Now(clock), ct);
        var shown = string.IsNullOrWhiteSpace(band) || band == "all" ? all : all.Where(h => h.Band == band).ToList();
        return Results.Ok(new HealthListDto(Now(clock), all.Count(h => h.Band == HealthBands.Healthy),
            all.Count(h => h.Band == HealthBands.Watch), all.Count(h => h.Band == HealthBands.AtRisk), shown.Take(500).ToList()));
    }

    /// <summary>An optional AI explanation of one score (customer-sensitive: Australian-hosted only).</summary>
    private static async Task<IResult> Explain(Guid accountId, BackOfficeDbContext db, IAiClient ai, IAiFeatures features,
        TimeProvider clock, CancellationToken ct)
    {
        var h = (await new CustomerHealthService(db).ScoreAllAsync(Now(clock), ct, accountId)).FirstOrDefault();
        if (h is null) return Results.NotFound();
        if (!features.IsAvailable(AiPurposes.CustomerHealth, customerSensitive: true))
            return Results.Ok(new HealthExplainDto(false, false, null,
                ai.IsConfigured ? AiResult.NotConnectedInAustralia.Error : AiResult.NotConnected.Error));

        var facts = $"Health score {h.Score}/100 ({h.Band}). Status: {h.Status}.\nReasons:\n" +
                    string.Join("\n", h.Reasons.Select(r => $"- {r.Label} ({r.Points.ToString(CultureInfo.InvariantCulture)} points)")) +
                    "\nSuggested actions:\n" + string.Join("\n", h.Actions.Select(a => "- " + a));
        var result = await ai.CompleteAsync(new AiRequest(AiPurposes.CustomerHealth,
            "You explain a customer health score to Kavanii's sales and support staff in two or three short sentences " +
            "of plain Australian English, then the single most useful next step. Use only the facts given; don't add " +
            "figures.", [new AiMessage("user", facts)], MaxTokens: 1500, CustomerSensitive: true), ct);
        return Results.Ok(new HealthExplainDto(true, result.Ok, result.Ok ? result.Text : null, result.Error));
    }

    // ---------- Forecast ----------

    private static async Task<IResult> Forecast(ClaimsPrincipal user, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        if (!DashboardEndpoints.SeesMoney(user)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        return Results.Ok(await new ForecastService(db).BuildAsync(Now(clock), ct));
    }

    private static async Task<IResult> SaveAssumptions(ForecastAssumptionsRequest body, ClaimsPrincipal user,
        BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var service = new ForecastService(db);
        var errors = await service.SaveAsync(body, Me(user).Name, Now(clock), ct);
        if (errors.Count > 0) return Results.ValidationProblem(errors);
        return Results.Ok(await service.BuildAsync(Now(clock), ct));
    }

    // ---------- Sales follow-ups ----------

    private static async Task<IResult> FollowUps(FollowUpService service, TimeProvider clock, CancellationToken ct) =>
        Results.Ok(await service.ListAsync(Now(clock), ct));

    private static async Task<IResult> CreateDraft(FollowUpDraftRequest body, ClaimsPrincipal user, FollowUpService service,
        TimeProvider clock, CancellationToken ct)
    {
        var me = Me(user);
        var (draft, problem) = await service.DraftAsync(body, me.Id, me.Name, Now(clock), ct);
        if (draft is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["draft"] = [problem!] });
        return Results.Ok(FollowUpService.Dto(draft));
    }

    /// <summary>Edits a draft or marks it done (sent by the person themselves) or dismissed. There's no send action.</summary>
    private static async Task<IResult> UpdateDraft(Guid id, FollowUpDraftUpdate body, BackOfficeDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var draft = await db.Set<SalesFollowUpDraft>().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (draft is null) return Results.NotFound();
        var errors = new Dictionary<string, string[]>();
        if (body.Subject is { } s && (s.Trim().Length is 0 or > 200)) errors["subject"] = ["1 to 200 characters."];
        if (body.Body is { } b && (b.Trim().Length is 0 or > 4000)) errors["body"] = ["1 to 4,000 characters."];
        if (body.Status is { } st && !FollowUpStatuses.IsValid(st)) errors["status"] = ["draft, done or dismissed."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);
        if (body.Subject is not null) draft.Subject = body.Subject.Trim();
        if (body.Body is not null) draft.Body = body.Body.Trim();
        if (body.Status is not null) draft.Status = body.Status;
        draft.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        return Results.Ok(FollowUpService.Dto(draft));
    }
}
