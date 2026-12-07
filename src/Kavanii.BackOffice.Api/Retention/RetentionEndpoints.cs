using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Retention;

public sealed record RetentionOfferDto(Guid Id, Guid AccountId, string PracticeName, string Kind, string KindLabel,
    string Description, decimal? PercentOff, int? Months, int? GraceDays, int? Credits, long ValueCents, string Reason,
    string Status, string? ApprovalReason, string? ApproverPermission, string Outcome, string? OutcomeNote,
    string RequestedByName, string? DecidedByName, DateTime? DecidedUtc, string? DecisionNote, string? Result,
    DateTime CreatedUtc, bool CanDecide, bool CanWithdraw);

public sealed record RetentionReasonDto(string Code, string Label, int Points);

public sealed record RetentionAccountDto(Guid AccountId, string OrgNumber, string PracticeName, string Status,
    string StatusLabel, string? PlanCode, long MrrCents, int Score, int? Change, string Band, string BandLabel,
    IReadOnlyList<RetentionReasonDto> Reasons, IReadOnlyList<string> Actions, string? SuggestedOffer,
    string? CancellationReason, string? CancellationReasonLabel, int? SmsLast30Days, int? PreviousSmsLast30Days,
    DateTime? UsageUtc, DateTime ComputedUtc, RetentionOfferDto? LatestOffer, int OpenOffers);

public sealed record RetentionListDto(DateTime GeneratedUtc, DateTime? ComputedUtc, int High, int Medium, int Low,
    long MrrAtRiskCents, IReadOnlyList<RetentionAccountDto> Accounts, IReadOnlyList<RetentionOfferDto> PendingApprovals,
    long ApprovalThresholdCents, int CreditValueCents, bool CanEdit, bool CanApproveDiscounts, bool UsageConnected,
    IReadOnlyList<string> Notes);

public sealed record RetentionDetailDto(RetentionAccountDto Account, IReadOnlyList<RetentionOfferDto> Offers);

/// <summary>
/// The Retention page (Phase 6): paying customers at risk of leaving, why, what to do, and the offers made to keep them.
/// customers.retention:view to see it; customers.retention:edit to make offers and record outcomes. Approving needs the
/// permission the offer names (see <see cref="RetentionOfferService"/>).
/// </summary>
public static class RetentionEndpoints
{
    public static void MapRetentionEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/retention").WithTags("Retention").RequireAuthorization(Perms.Policy(Perms.RetentionView));
        view.MapGet("/", List);
        view.MapGet("/accounts/{id:guid}", Detail);
        view.MapGet("/offers", Offers);
        // Approving is checked inside (the permission depends on the offer).
        view.MapPost("/offers/{id:guid}/approve", (Guid id, RetentionDecisionRequest? request, ClaimsPrincipal user,
            RetentionOfferService offers, BackOfficeDbContext db, CancellationToken ct) =>
            Run(async () =>
            {
                var (offer, message) = await offers.ApproveAsync(id, request, user, ct);
                return Results.Ok(new { offer = await DtoAsync(offer, user, db, ct), message });
            }));
        view.MapPost("/offers/{id:guid}/reject", (Guid id, RetentionDecisionRequest? request, ClaimsPrincipal user,
            RetentionOfferService offers, BackOfficeDbContext db, CancellationToken ct) =>
            Run(async () => Results.Ok(await DtoAsync(await offers.RejectAsync(id, request, user, ct), user, db, ct))));

        var edit = app.MapGroup("/api/retention").WithTags("Retention").RequireAuthorization(Perms.Policy(Perms.RetentionEdit));
        edit.MapPost("/run", RunSignals);
        edit.MapPost("/accounts/{id:guid}/offers", (Guid id, RetentionOfferRequest? request, ClaimsPrincipal user,
            RetentionOfferService offers, BackOfficeDbContext db, CancellationToken ct) =>
            Run(async () =>
            {
                var (offer, message) = await offers.CreateAsync(id, request, user, ct);
                return Results.Ok(new { offer = await DtoAsync(offer, user, db, ct), message });
            }));
        edit.MapPost("/offers/{id:guid}/withdraw", (Guid id, ClaimsPrincipal user, RetentionOfferService offers,
            BackOfficeDbContext db, CancellationToken ct) =>
            Run(async () => Results.Ok(await DtoAsync(await offers.WithdrawAsync(id, user, ct), user, db, ct))));
        edit.MapPut("/offers/{id:guid}/outcome", (Guid id, RetentionOutcomeRequest? request, ClaimsPrincipal user,
            RetentionOfferService offers, BackOfficeDbContext db, CancellationToken ct) =>
            Run(async () => Results.Ok(await DtoAsync(await offers.SetOutcomeAsync(id, request, user, ct), user, db, ct))));
    }

    private static async Task<IResult> Run(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (RetentionOfferException e) { return Results.Problem(title: e.Message, statusCode: e.Status); }
    }

    private static async Task<IResult> List(string? band, ClaimsPrincipal user, BackOfficeDbContext db,
        RetentionSignalService signals, RetentionOfferService offerService, Kavanii.KavaniiServiceClient kavanii,
        TimeProvider clock, CancellationToken ct)
    {
        await signals.EnsureFreshAsync(ct);
        var all = await db.Set<RetentionSignal>().AsNoTracking().ToListAsync(ct);
        var wanted = (band ?? "at-risk").Trim().ToLowerInvariant();
        var shown = wanted switch
        {
            "all" => all,
            RetentionBands.High or RetentionBands.Medium or RetentionBands.Low => all.Where(s => s.Band == wanted).ToList(),
            _ => all.Where(s => s.Band != RetentionBands.Low).ToList(),
        };
        var accounts = await AccountDtosAsync(shown, user, db, ct);
        var pending = await db.Set<RetentionOffer>().AsNoTracking()
            .Where(o => o.Status == RetentionOfferStatuses.PendingApproval).ToListAsync(ct);
        var notes = new List<string>();
        var money = await offerService.MoneyAsync(ct);
        if (!kavanii.IsConfigured)
            notes.Add("Usage (texts sent, active staff) isn't checked because the Kavanii connection isn't set up.");
        notes.Add("Logins: \"last used\" comes from Kavanii's activity sync, which today covers trials only.");
        return Results.Ok(new RetentionListDto(clock.GetUtcNow().UtcDateTime, all.Count == 0 ? null : all.Max(s => s.ComputedUtc),
            all.Count(s => s.Band == RetentionBands.High), all.Count(s => s.Band == RetentionBands.Medium),
            all.Count(s => s.Band == RetentionBands.Low),
            all.Where(s => s.Band != RetentionBands.Low).Sum(s => s.MrrCents),
            accounts.OrderByDescending(a => a.Score).ThenByDescending(a => a.MrrCents).ThenBy(a => a.PracticeName).ToList(),
            await DtosAsync(pending.OrderBy(o => o.CreatedUtc), user, db, ct),
            money.ApprovalThresholdCents, money.AiCreditCents, Perms.Can(user, Perms.RetentionEdit),
            Perms.Can(user, Perms.PricesEdit), kavanii.IsConfigured, notes));
    }

    private static async Task<IResult> Detail(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        RetentionSignalService signals, CancellationToken ct)
    {
        await signals.EnsureFreshAsync(ct);
        var signal = await db.Set<RetentionSignal>().AsNoTracking().FirstOrDefaultAsync(s => s.AccountId == id, ct);
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null) return Results.Problem(title: "That customer wasn't found.", statusCode: StatusCodes.Status404NotFound);
        signal ??= new RetentionSignal { AccountId = id, ComputedUtc = DateTime.UtcNow, Actions = "Not a paying customer, so not scored." };
        var dto = (await AccountDtosAsync([signal], user, db, ct)).Single();
        var offers = await db.Set<RetentionOffer>().AsNoTracking().Where(o => o.AccountId == id).ToListAsync(ct);
        return Results.Ok(new RetentionDetailDto(dto, await DtosAsync(offers.OrderByDescending(o => o.CreatedUtc), user, db, ct)));
    }

    private static async Task<IResult> Offers(string? status, ClaimsPrincipal user, BackOfficeDbContext db, CancellationToken ct)
    {
        var query = db.Set<RetentionOffer>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status) && status != "all") query = query.Where(o => o.Status == status);
        var rows = (await query.ToListAsync(ct)).OrderByDescending(o => o.CreatedUtc).Take(500);
        return Results.Ok(await DtosAsync(rows, user, db, ct));
    }

    private static async Task<IResult> RunSignals(ClaimsPrincipal user, RetentionSignalService signals, AuditLog audit,
        CancellationToken ct)
    {
        var result = await signals.RunAsync(readUsage: true, ct);
        await audit.WriteStaffAsync(user, RetentionAuditActions.Run, "retention signals", AuditStatus.Success,
            $"{result.Scored} customers scored ({result.HighRisk} high risk, {result.SomeRisk} some risk); usage read for {result.UsageRead}.");
        return Results.Ok(result);
    }

    private static async Task<List<RetentionAccountDto>> AccountDtosAsync(IReadOnlyCollection<RetentionSignal> signals,
        ClaimsPrincipal user, BackOfficeDbContext db, CancellationToken ct)
    {
        var ids = signals.Select(s => s.AccountId).ToList();
        var accounts = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var offers = (await db.Set<RetentionOffer>().AsNoTracking().Where(o => ids.Contains(o.AccountId)).ToListAsync(ct))
            .ToLookup(o => o.AccountId);
        var result = new List<RetentionAccountDto>();
        foreach (var s in signals)
        {
            if (!accounts.TryGetValue(s.AccountId, out var a)) continue;
            var mine = offers[s.AccountId].OrderByDescending(o => o.CreatedUtc).ToList();
            var latest = mine.FirstOrDefault();
            result.Add(new RetentionAccountDto(a.Id, OrgNumbers.Format(a.OrgNumber), a.PracticeName, a.Status,
                BillingStatuses.Label(a.Status), a.PlanCode, s.MrrCents, s.Score,
                s.PreviousScore is { } p ? s.Score - p : null, s.Band,
                RetentionBands.Labels.GetValueOrDefault(s.Band, s.Band),
                RetentionRules.DecodeReasons(s.Reasons).Select(r => new RetentionReasonDto(r.Code, r.Label, r.Points)).ToList(),
                s.Actions.Split('\n', StringSplitOptions.RemoveEmptyEntries), s.SuggestedOffer, s.CancellationReason,
                s.CancellationReason is null ? null : CancellationReasons.Label(s.CancellationReason), s.SmsLast30Days,
                s.PreviousSmsLast30Days, s.UsageUtc, s.ComputedUtc,
                latest is null ? null : Dto(latest, a.PracticeName, user),
                mine.Count(o => o.Status == RetentionOfferStatuses.PendingApproval ||
                                (o.Status == RetentionOfferStatuses.Applied && o.Outcome == RetentionOutcomes.Open))));
        }
        return result;
    }

    private static async Task<RetentionOfferDto> DtoAsync(RetentionOffer o, ClaimsPrincipal user, BackOfficeDbContext db,
        CancellationToken ct) => (await DtosAsync([o], user, db, ct)).Single();

    private static async Task<List<RetentionOfferDto>> DtosAsync(IEnumerable<RetentionOffer> offers, ClaimsPrincipal user,
        BackOfficeDbContext db, CancellationToken ct)
    {
        var list = offers.ToList();
        var ids = list.Select(o => o.AccountId).Distinct().ToList();
        var names = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.PracticeName, ct);
        return list.Select(o => Dto(o, names.GetValueOrDefault(o.AccountId, ""), user)).ToList();
    }

    private static RetentionOfferDto Dto(RetentionOffer o, string practiceName, ClaimsPrincipal user)
    {
        var me = RetentionOfferService.StaffId(user);
        var pending = o.Status == RetentionOfferStatuses.PendingApproval;
        var mine = string.Equals(o.RequestedById, me, StringComparison.OrdinalIgnoreCase);
        return new RetentionOfferDto(o.Id, o.AccountId, practiceName, o.Kind, RetentionOfferKinds.Label(o.Kind),
            RetentionOfferService.Describe(o), o.PercentOff, o.Months, o.GraceDays, o.Credits, o.ValueCents, o.Reason,
            o.Status, o.ApprovalReason, o.ApproverPermission, o.Outcome, o.OutcomeNote, o.RequestedByName, o.DecidedByName,
            o.DecidedUtc, o.DecisionNote, o.Result, o.CreatedUtc,
            pending && !mine && o.ApproverPermission is { } needed && Perms.Can(user, needed),
            pending && Perms.Can(user, Perms.RetentionEdit));
    }
}
