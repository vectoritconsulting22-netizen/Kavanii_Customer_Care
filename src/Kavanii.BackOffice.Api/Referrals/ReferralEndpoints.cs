using System.Globalization;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Referrals;

public sealed record ReferralFlagDto(string Key, string Label);

public sealed record ReferralRewardDto(Guid Id, string Side, string SideLabel, long AmountCents, string Status, string StatusLabel,
    long? MoneyRequestId, DateTime? AppliedUtc, DateTime? UsedUtc, DateTime? ReversedUtc, string? ReversedReason, DateTime CreatedUtc);

public sealed record ReferralRowDto(Guid Id, Guid ReferrerAccountId, string ReferrerName, Guid ReferredAccountId, string ReferredName,
    string ReferredStatus, string Code, string Source, string SourceLabel, string Status, string StatusLabel, string? StatusReason,
    IReadOnlyList<ReferralFlagDto> Flags, DateTime CreatedUtc, DateTime? FirstPaidUtc, DateTime? QualifiesUtc, DateTime? RewardedUtc,
    int? DaysToReward, bool ReviewApproved, string? ReviewedByName, DateTime? ReviewedUtc, string? ReviewNote, string? CreatedByName,
    IReadOnlyList<ReferralRewardDto> Rewards);

public sealed record ReferralSettingsDto(bool Enabled, long ReferrerRewardCents, long ReferredRewardCents, int DaysToWait,
    int YearlyCap, string LinkBase, bool CanEdit, long ApprovalThresholdCents);

public sealed record ReferralSettingsRequest(bool? Enabled, long? ReferrerRewardCents, long? ReferredRewardCents, int? DaysToWait,
    int? YearlyCap, string? LinkBase);

public sealed record ReferralLinkRequest(Guid? ReferredAccountId, string? Code);

public sealed record ReferralDecisionRequest(string? Reason);

public sealed record PracticeReferralLinkRequest(string? Code);

/// <summary>
/// Growth → Referrals (staff), the Customer 360 card, the Kavanii card (D8) and the website's code check. Viewing needs
/// growth.referrals:view; reviewing, linking, rejecting and reversing need :edit; the settings need the Platform owner's
/// prices and promotions permission (D7).
/// </summary>
public static class ReferralEndpoints
{
    public const int MaxReason = 500;

    public static void MapReferralEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/referrals").WithTags("Referrals").RequireAuthorization(Perms.Policy(Perms.ReferralsView));
        view.MapGet("", List);
        view.MapGet("/overview", Overview);
        view.MapGet("/settings", GetSettings);
        view.MapGet("/accounts/{accountId:guid}", AccountCard);

        var edit = app.MapGroup("/api/referrals").WithTags("Referrals").RequireAuthorization(Perms.Policy(Perms.ReferralsEdit));
        edit.MapPost("/link", Link);
        edit.MapPost("/{id:guid}/approve", Approve);
        edit.MapPost("/{id:guid}/reject", Reject);
        edit.MapPost("/rewards/{id:guid}/reverse", Reverse);
        edit.MapPost("/run", Run);

        app.MapPut("/api/referrals/settings", SaveSettings).WithTags("Referrals").RequireAuthorization(Perms.Policy(Perms.PricesEdit));

        // Kavanii's "Refer a practice" card, and a practice that signed up in Kavanii with a code (contract: referrals).
        var practice = app.MapGroup("/api/v1/practices/{practiceId:guid}/referral").WithTags("Service API: referrals");
        practice.MapGet("", PracticeCard).RequireAuthorization(Policies.SubscriptionsRead);
        practice.MapPost("", PracticeLink).RequireAuthorization(Policies.SubscriptionsWrite);

        // The website's "You were referred by ..." check. Practice name only.
        app.MapGet("/api/v1/referrals/{code}", CheckCode).WithTags("Service API: website").RequireAuthorization(Policies.TrialsCreate);
    }

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    private static DateTime Now(TimeProvider clock) => clock.GetUtcNow().UtcDateTime;

    // ---------- Rows ----------

    private static async Task<List<ReferralRowDto>> RowsAsync(BackOfficeDbContext db, List<Referral> referrals, TimeProvider clock,
        CancellationToken ct)
    {
        if (referrals.Count == 0) return [];
        var ids = referrals.SelectMany(r => new[] { r.ReferrerAccountId, r.ReferredAccountId }).Distinct().ToList();
        var accounts = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.PracticeName, a.Status }).ToDictionaryAsync(a => a.Id, ct);
        var referralIds = referrals.Select(r => r.Id).ToList();
        var rewards = (await db.Set<ReferralReward>().AsNoTracking().Where(x => referralIds.Contains(x.ReferralId)).ToListAsync(ct))
            .ToLookup(x => x.ReferralId);
        var now = Now(clock);
        return referrals.Select(r => new ReferralRowDto(r.Id, r.ReferrerAccountId,
            accounts.GetValueOrDefault(r.ReferrerAccountId)?.PracticeName ?? "Unknown practice", r.ReferredAccountId,
            accounts.GetValueOrDefault(r.ReferredAccountId)?.PracticeName ?? "Unknown practice",
            accounts.GetValueOrDefault(r.ReferredAccountId)?.Status ?? "", r.Code, r.Source, ReferralSources.Label(r.Source), r.Status,
            ReferralStatuses.Label(r.Status), r.StatusReason,
            ReferralFlags.Split(r.Flags).Select(f => new ReferralFlagDto(f, ReferralFlags.Label(f))).ToList(),
            r.CreatedUtc, r.FirstPaidUtc, r.QualifiesUtc, r.RewardedUtc,
            r.Status == ReferralStatuses.Waiting && r.QualifiesUtc is { } q ? Math.Max(0, (int)Math.Ceiling((q - now).TotalDays)) : null,
            r.ReviewApproved, r.ReviewedByName, r.ReviewedUtc, r.ReviewNote, r.CreatedByName,
            rewards[r.Id].OrderBy(x => x.CreatedUtc).Select(ToDto).ToList())).ToList();
    }

    private static ReferralRewardDto ToDto(ReferralReward x) => new(x.Id, x.Side, ReferralRewardSides.Label(x.Side), x.AmountCents,
        x.Status, ReferralRewardStatuses.Label(x.Status), x.MoneyRequestId, x.AppliedUtc, x.UsedUtc, x.ReversedUtc, x.ReversedReason,
        x.CreatedUtc);

    // ---------- Staff ----------

    private static async Task<IResult> List(string? status, string? q, string? month, ClaimsPrincipal user, BackOfficeDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var all = await db.Set<Referral>().AsNoTracking().ToListAsync(ct);
        var counts = ReferralStatuses.All.ToDictionary(s => s, s => all.Count(r => r.Status == s));
        IEnumerable<Referral> rows = all;
        if (!string.IsNullOrWhiteSpace(status) && ReferralStatuses.All.Contains(status)) rows = rows.Where(r => r.Status == status);
        if (DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var from))
            rows = rows.Where(r => r.CreatedUtc >= from && r.CreatedUtc < from.AddMonths(1));
        var list = await RowsAsync(db, rows.OrderByDescending(r => r.CreatedUtc).Take(1000).ToList(), clock, ct);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            list = list.Where(r => r.ReferrerName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                   r.ReferredName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                   r.Code.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        return Results.Ok(new
        {
            items = list,
            counts,
            total = all.Count,
            canEdit = Perms.Can(user, Perms.ReferralsEdit),
        });
    }

    private static async Task<IResult> Overview(BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var referrals = await db.Set<Referral>().AsNoTracking().ToListAsync(ct);
        var ids = referrals.SelectMany(r => new[] { r.ReferrerAccountId, r.ReferredAccountId }).Distinct().ToList();
        var accounts = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);
        var rewards = await db.Set<ReferralReward>().AsNoTracking()
            .Where(x => x.Status != ReferralRewardStatuses.Reversed && x.Status != ReferralRewardStatuses.Rejected).ToListAsync(ct);

        object Funnel(IEnumerable<Referral> set)
        {
            var list = set.ToList();
            bool Trialled(Referral r) => r.Status == ReferralStatuses.Trial || r.FirstPaidUtc is not null ||
                                         accounts.GetValueOrDefault(r.ReferredAccountId)?.TrialStartedUtc is not null;
            return new
            {
                referred = list.Count,
                trial = list.Count(Trialled),
                paying = list.Count(r => r.FirstPaidUtc is not null),
                rewarded = list.Count(r => r.Status == ReferralStatuses.Rewarded),
            };
        }

        long Mrr(Guid accountId) => accounts.TryGetValue(accountId, out var a) && a.PlanCode is { } code && plans.TryGetValue(code, out var plan)
            ? (long)Math.Round(BillingMath.MrrCents(a, plan, now))
            : 0;

        var referredMrr = referrals.Select(r => r.ReferredAccountId).Distinct().Sum(Mrr);
        var payingReferred = referrals.Count(r => accounts.TryGetValue(r.ReferredAccountId, out var a) && BillingStatuses.IsPaying(a.Status));
        var top = referrals.GroupBy(r => r.ReferrerAccountId).Select(g => new
            {
                accountId = g.Key,
                practiceName = accounts.GetValueOrDefault(g.Key)?.PracticeName ?? "Unknown practice",
                referred = g.Count(),
                paying = g.Count(r => r.FirstPaidUtc is not null),
                rewarded = g.Count(r => r.Status == ReferralStatuses.Rewarded),
                earnedCents = rewards.Where(x => x.AccountId == g.Key && x.Side == ReferralRewardSides.Referrer).Sum(x => x.AmountCents),
                mrrCents = g.Select(r => r.ReferredAccountId).Distinct().Sum(Mrr),
            })
            .OrderByDescending(x => x.paying).ThenByDescending(x => x.referred).ThenBy(x => x.practiceName).Take(10).ToList();

        return Results.Ok(new
        {
            thisMonth = Funnel(referrals.Where(r => r.CreatedUtc >= monthStart)),
            allTime = Funnel(referrals),
            referredMrrCents = referredMrr,
            payingReferred,
            rewardCostCents = rewards.Sum(x => x.AmountCents),
            rewardCostThisMonthCents = rewards.Where(x => x.CreatedUtc >= monthStart).Sum(x => x.AmountCents),
            welcomeCostCents = rewards.Where(x => x.Side == ReferralRewardSides.Referred).Sum(x => x.AmountCents),
            referrerCostCents = rewards.Where(x => x.Side == ReferralRewardSides.Referrer).Sum(x => x.AmountCents),
            needsReview = referrals.Count(r => r.Status == ReferralStatuses.NeedsReview),
            activeReferrers = await db.Set<ReferralCode>().CountAsync(c => c.DisabledUtc == null, ct),
            topReferrers = top,
            settings = await ReferralSettings.ReadAsync(db, ct),
        });
    }

    private static async Task<IResult> GetSettings(ClaimsPrincipal user, BackOfficeDbContext db, CancellationToken ct)
    {
        var s = await ReferralSettings.ReadAsync(db, ct);
        var money = await MoneySettings.ReadAsync(db, ct);
        return Results.Ok(new ReferralSettingsDto(s.Enabled, s.ReferrerRewardCents, s.ReferredRewardCents, s.DaysToWait, s.YearlyCap,
            s.LinkBase, Perms.Can(user, Perms.PricesEdit), money.ApprovalThresholdCents));
    }

    private static async Task<IResult> SaveSettings(ReferralSettingsRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Problem(400, "Send the settings.");
        var old = await ReferralSettings.ReadAsync(db, ct);
        var next = new ReferralSettings(r.Enabled ?? old.Enabled, r.ReferrerRewardCents ?? old.ReferrerRewardCents,
            r.ReferredRewardCents ?? old.ReferredRewardCents, r.DaysToWait ?? old.DaysToWait, r.YearlyCap ?? old.YearlyCap,
            (r.LinkBase ?? old.LinkBase).Trim());
        if (next.Check() is { } problem) return Problem(400, problem);
        if (next == old) return Results.Ok(new { message = "Nothing changed." });
        await next.SaveAsync(db, Now(clock), ct);
        var changes = new List<string>();
        if (next.Enabled != old.Enabled) changes.Add(next.Enabled ? "switched the program on" : "switched the program off");
        if (next.ReferrerRewardCents != old.ReferrerRewardCents)
            changes.Add($"referrer reward {MoneyMirror.Money(old.ReferrerRewardCents)} to {MoneyMirror.Money(next.ReferrerRewardCents)}");
        if (next.ReferredRewardCents != old.ReferredRewardCents)
            changes.Add($"welcome discount {MoneyMirror.Money(old.ReferredRewardCents)} to {MoneyMirror.Money(next.ReferredRewardCents)}");
        if (next.DaysToWait != old.DaysToWait) changes.Add($"days to wait {old.DaysToWait} to {next.DaysToWait}");
        if (next.YearlyCap != old.YearlyCap) changes.Add($"yearly cap {old.YearlyCap} to {next.YearlyCap}");
        if (next.LinkBase != old.LinkBase) changes.Add($"link {old.LinkBase} to {next.LinkBase}");
        await audit.WriteStaffAsync(user, ReferralAuditActions.Settings, "Referral program", AuditStatus.Success,
            "Changed: " + string.Join("; ", changes) + ".");
        return Results.Ok(new { message = "Saved. New referrals use these settings; rewards already made keep their amounts." });
    }

    private static async Task<IResult> AccountCard(Guid accountId, ClaimsPrincipal user, BackOfficeDbContext db, ReferralService service,
        TimeProvider clock, CancellationToken ct)
    {
        var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null) return Problem(404, "That practice wasn't found.");
        var settings = await ReferralSettings.ReadAsync(db, ct);
        var canRefer = ReferralService.CanRefer(account);
        var code = canRefer ? await service.CodeForAsync(account, ct)
            : await db.Set<ReferralCode>().AsNoTracking().FirstOrDefaultAsync(c => c.AccountId == account.Id, ct);
        var mine = await db.Set<Referral>().AsNoTracking()
            .Where(r => r.ReferrerAccountId == account.Id || r.ReferredAccountId == account.Id).ToListAsync(ct);
        var rows = await RowsAsync(db, mine.OrderByDescending(r => r.CreatedUtc).ToList(), clock, ct);
        var given = rows.Where(r => r.ReferrerAccountId == account.Id).SelectMany(r => r.Rewards)
            .Where(x => x.Side == ReferralRewardSides.Referrer).ToList();
        return Results.Ok(new
        {
            enabled = settings.Enabled,
            canRefer,
            code = code?.Code,
            link = code is null ? null : settings.LinkFor(code.Code),
            codeDisabledReason = code?.DisabledUtc is null ? null : code.DisabledReason,
            referredBy = rows.FirstOrDefault(r => r.ReferredAccountId == account.Id),
            referrals = rows.Where(r => r.ReferrerAccountId == account.Id).ToList(),
            earnedCents = given.Where(x => x.Status is ReferralRewardStatuses.Applied or ReferralRewardStatuses.Used).Sum(x => x.AmountCents),
            pendingCents = given.Where(x => x.Status is ReferralRewardStatuses.Pending or ReferralRewardStatuses.Ready).Sum(x => x.AmountCents),
            referrerRewardCents = settings.ReferrerRewardCents,
            referredRewardCents = settings.ReferredRewardCents,
            canEdit = Perms.Can(user, Perms.ReferralsEdit),
        });
    }

    private static async Task<IResult> Link(ReferralLinkRequest? r, ClaimsPrincipal user, BackOfficeDbContext db, ReferralService service,
        TimeProvider clock, CancellationToken ct)
    {
        if (r?.ReferredAccountId is not { } id) return Problem(400, "Choose the practice that was referred.");
        var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null) return Problem(404, "That practice wasn't found.");
        var outcome = await service.LinkAsync(account, r.Code, ReferralSources.Staff, user, ct);
        if (outcome.Referral is null) return Problem(outcome.Status, outcome.Problem!);
        var row = (await RowsAsync(db, [outcome.Referral], clock, ct))[0];
        return Results.Ok(new { message = $"Linked: {row.ReferredName} was referred by {row.ReferrerName}.", referral = row });
    }

    private static string? Reason(ReferralDecisionRequest? r, bool required, out IResult? error)
    {
        error = null;
        var reason = (r?.Reason ?? "").Trim();
        if (required && reason.Length == 0) error = Problem(400, "Give a reason. It's kept with the referral and in the audit log.");
        else if (reason.Length > MaxReason) error = Problem(400, $"Keep the reason to {MaxReason} characters.");
        return reason.Length == 0 ? null : reason;
    }

    private static async Task<IResult> Approve(Guid id, ReferralDecisionRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        ReferralService service, TimeProvider clock, CancellationToken ct)
    {
        var note = Reason(r, false, out var error);
        if (error is not null) return error;
        var referral = await db.Set<Referral>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (referral is null) return Problem(404, "That referral wasn't found.");
        if (await service.ApproveAsync(referral, note, user, ct) is { } problem) return Problem(409, problem);
        var row = (await RowsAsync(db, [referral], clock, ct))[0];
        return Results.Ok(new
        {
            message = row.Status == ReferralStatuses.Rewarded ? "Approved. The reward has been given." : "Approved. The reward follows once it qualifies.",
            referral = row,
        });
    }

    private static async Task<IResult> Reject(Guid id, ReferralDecisionRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        ReferralService service, TimeProvider clock, CancellationToken ct)
    {
        var reason = Reason(r, true, out var error);
        if (error is not null) return error;
        var referral = await db.Set<Referral>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (referral is null) return Problem(404, "That referral wasn't found.");
        if (await service.RejectAsync(referral, reason!, user, ct) is { } problem) return Problem(409, problem);
        return Results.Ok(new { message = "Rejected. No referrer reward will be given.", referral = (await RowsAsync(db, [referral], clock, ct))[0] });
    }

    private static async Task<IResult> Reverse(Guid id, ReferralDecisionRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        ReferralService service, TimeProvider clock, CancellationToken ct)
    {
        var reason = Reason(r, true, out var error);
        if (error is not null) return error;
        var reward = await db.Set<ReferralReward>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (reward is null) return Problem(404, "That reward wasn't found.");
        if (await service.ReverseAsync(reward, reason!, user, ct) is { } problem) return Problem(409, problem);
        var referral = await db.Set<Referral>().AsNoTracking().FirstAsync(x => x.Id == reward.ReferralId, ct);
        return Results.Ok(new { message = "Reversed. The discount won't come off an invoice.", referral = (await RowsAsync(db, [referral], clock, ct))[0] });
    }

    private static async Task<IResult> Run(ClaimsPrincipal user, ReferralService service, AuditLog audit, CancellationToken ct)
    {
        var result = await service.RunAsync(ct);
        await audit.WriteStaffAsync(user, ReferralAuditActions.Run, "Referral program", AuditStatus.Success,
            $"Checked {result.Checked} open referrals: {result.Moved} moved, {result.Rewarded} rewarded, {result.NeedsReview} need review, " +
            $"{result.Lapsed} lapsed; {result.Applied} discounts put on invoices.");
        return Results.Ok(result);
    }

    // ---------- Kavanii and the website ----------

    /// <summary>What Kavanii's "Refer a practice" card shows. Practice names only, never contact details.</summary>
    private static async Task<IResult> PracticeCard(Guid practiceId, BackOfficeDbContext db, ReferralService service, CancellationToken ct)
    {
        var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
        if (account is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        var settings = await ReferralSettings.ReadAsync(db, ct);
        var canRefer = settings.Enabled && ReferralService.CanRefer(account);
        var code = canRefer ? await service.CodeForAsync(account, ct) : null;
        var mine = await db.Set<Referral>().AsNoTracking().Where(r => r.ReferrerAccountId == account.Id)
            .OrderByDescending(r => r.CreatedUtc).Take(100).ToListAsync(ct);
        var ids = mine.Select(r => r.ReferredAccountId).ToList();
        var names = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.PracticeName, ct);
        var earned = await db.Set<ReferralReward>().AsNoTracking()
            .Where(x => x.AccountId == account.Id && x.Side == ReferralRewardSides.Referrer &&
                        (x.Status == ReferralRewardStatuses.Applied || x.Status == ReferralRewardStatuses.Used))
            .SumAsync(x => x.AmountCents, ct);
        static string Simple(Referral r) => r.Status switch
        {
            ReferralStatuses.Rewarded => "rewarded",
            ReferralStatuses.Waiting or ReferralStatuses.NeedsReview => "paying",
            ReferralStatuses.Lapsed or ReferralStatuses.Rejected => "not_rewarded",
            _ => "joined",
        };
        return Results.Ok(new
        {
            enabled = settings.Enabled,
            canRefer,
            code = code?.Code,
            link = code is null ? null : settings.LinkFor(code.Code),
            referrerRewardCents = settings.ReferrerRewardCents,
            welcomeRewardCents = settings.ReferredRewardCents,
            daysToWait = settings.DaysToWait,
            referred = mine.Select(r => new { practiceName = names.GetValueOrDefault(r.ReferredAccountId) ?? "A practice", status = Simple(r), joinedUtc = r.CreatedUtc }),
            counts = new
            {
                joined = mine.Count,
                paying = mine.Count(r => Simple(r) is "paying" or "rewarded"),
                rewarded = mine.Count(r => r.Status == ReferralStatuses.Rewarded),
            },
            earnedCents = earned,
        });
    }

    /// <summary>A practice that signed up on Kavanii's own page with a referral code.</summary>
    private static async Task<IResult> PracticeLink(Guid practiceId, PracticeReferralLinkRequest? r, BackOfficeDbContext db,
        ReferralService service, CancellationToken ct)
    {
        var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
        if (account is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        var outcome = await service.LinkAsync(account, r?.Code, ReferralSources.Kavanii, null, ct);
        if (outcome.Referral is null)
            return Results.Json(new Dictionary<string, string>
            {
                ["error"] = outcome.Status switch { 404 => "invalid_code", 409 => "not_allowed", _ => "invalid_request" },
                ["message"] = outcome.Problem!,
            }, statusCode: outcome.Status);
        var referrer = await db.BillingAccounts.AsNoTracking().Where(a => a.Id == outcome.Referral.ReferrerAccountId)
            .Select(a => a.PracticeName).FirstAsync(ct);
        return Results.Ok(new { linked = true, referredBy = referrer });
    }

    private static async Task<IResult> CheckCode(string code, BackOfficeDbContext db, ReferralService service, CancellationToken ct)
    {
        var settings = await ReferralSettings.ReadAsync(db, ct);
        if (!settings.Enabled) return Results.Ok(new { valid = false, practiceName = (string?)null, welcomeRewardCents = 0L });
        var (referrer, _, _) = await service.FindUsableAsync(code, ct);
        return Results.Ok(new
        {
            valid = referrer is not null,
            practiceName = referrer?.PracticeName,
            welcomeRewardCents = referrer is null ? 0 : settings.ReferredRewardCents,
        });
    }
}
