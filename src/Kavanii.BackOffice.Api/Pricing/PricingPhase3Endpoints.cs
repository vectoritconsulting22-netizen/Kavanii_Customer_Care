using System.Security.Claims;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Pricing;

public sealed record FeatureDto(string Key, string Name, string Group, string Kind, string KindLabel, string? Description,
    int SortOrder, bool Active);

public sealed record MatrixPlanDto(string Code, string Name, bool Active, int Customers, IReadOnlyList<string> FeatureKeys);

public sealed record GrandfatheredDto(string FeatureKey, string PlanCode, int Customers);

public sealed record FeatureMatrixDto(IReadOnlyList<FeatureDto> Features, IReadOnlyList<MatrixPlanDto> Plans,
    IReadOnlyList<GrandfatheredDto> Grandfathered);

public sealed record FeatureRequest(string? Key, string? Name, string? Group, string? Kind, string? Description,
    int? SortOrder, bool? Active, bool? AddToAllPlans);

public sealed record RemovePlanFeatureRequest(bool? Grandfather, string? Reason);

public sealed record PriceMoveDto(Guid Id, string PlanCode, string PlanName, string Interval, long FromCents, long ToCents,
    bool IsRise, DateTime EffectiveUtc, DateTime NotifyByUtc, int NoticeDays, string Status, string StatusLabel,
    string? Note, string CreatedBy, DateTime CreatedUtc, string? ApprovedBy, DateTime? ApprovedUtc, string? RejectedReason,
    string? CancelledBy, DateTime? CancelledUtc, int AffectedCustomers, int NotOnStripe, int TrialsOnPlan,
    long MonthlyRevenueEffectCents, int Moved, int Failed, bool CanApprove, bool CanCancel, string? LastError,
    int? AppliedVersion);

public sealed record PriceMoveListDto(IReadOnlyList<PriceMoveDto> Items, int NoticeDays);

public sealed record PriceMoveRequest(string? PlanCode, string? Interval, long? NewPriceExGstCents, DateTime? EffectiveDate,
    string? Note);

public sealed record PriceMoveDecision(string? Reason);

public sealed record PriceMoveSettingsRequest(int? NoticeDays);

/// <summary>Someone who must be told about a price move, and when their new price starts.</summary>
public sealed record PriceMoveCustomerDto(Guid AccountId, string OrgNumber, string PracticeName, string Status,
    string? BillingEmail, DateTime? RenewsUtc, DateTime? NewPriceFromUtc, bool OnStripe, string? Moved, string? Error,
    string? Notice = null, string? NoticeLabel = null, DateTime? ToldUtc = null);

/// <summary>
/// Phase 3, pricing and features: the plan-feature matrix (D7) and scheduled price moves (D16). Everyone with billing
/// view can look. Only a Platform Owner changes features or books and cancels moves. A price rise is approved by a
/// second person (Platform Owner or money approver), never the one who booked it.
/// </summary>
public static partial class PricingEndpoints
{
    private static void MapPhase3(RouteGroupBuilder view, RouteGroupBuilder owner)
    {
        view.MapGet("/features", FeatureMatrix);
        owner.MapPost("/features", CreateFeature);
        owner.MapPut("/features/{key}", UpdateFeature);
        owner.MapPut("/plans/{code}/features/{key}", AddPlanFeature);
        owner.MapPost("/plans/{code}/features/{key}/remove", RemovePlanFeature);

        view.MapGet("/price-moves", ListPriceMoves);
        view.MapGet("/price-moves/{id:guid}/customers", PriceMoveCustomers);
        // Approvers may be Platform Owners or money approvers; checked inline.
        view.MapPost("/price-moves/{id:guid}/approve", ApprovePriceMove);
        view.MapPost("/price-moves/{id:guid}/reject", RejectPriceMove);
        owner.MapPost("/price-moves", CreatePriceMove);
        owner.MapPost("/price-moves/{id:guid}/cancel", CancelPriceMove);
        owner.MapPut("/price-moves/settings", PutPriceMoveSettings);
    }

    /// <summary>Statuses that still have a plan's features: everyone except cancelled practices and ended trials.</summary>
    internal static readonly string[] HoldsFeatures = BillingStatuses.All
        .Where(s => s is not (BillingStatuses.Cancelled or BillingStatuses.TrialExpired)).ToArray();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,49}$")]
    private static partial Regex FeatureKeyPattern();

    private static string StaffId(ClaimsPrincipal user) => user.FindFirst(StaffClaims.Subject)?.Value ?? "";

    private static bool CanApproveMoves(ClaimsPrincipal user) => Perms.Can(user, Perms.PricesEdit, Perms.MoneyApprove);

    // ---------- Features ----------

    private static FeatureDto ToDto(PlanFeature f) => new(f.Key, f.Name, f.Group, f.Kind, FeatureKinds.Label(f.Kind),
        f.Description, f.SortOrder, f.Active);

    private static async Task<IResult> FeatureMatrix(BackOfficeDbContext db, CancellationToken ct)
    {
        var features = await db.Set<PlanFeature>().AsNoTracking().ToListAsync(ct);
        var links = await db.Set<PlanFeatureLink>().AsNoTracking().ToListAsync(ct);
        var plans = await db.Plans.AsNoTracking().OrderBy(p => p.SortOrder).ToListAsync(ct);
        var customers = await db.BillingAccounts.AsNoTracking()
            .Where(a => a.PlanCode != null && HoldsFeatures.Contains(a.Status))
            .GroupBy(a => a.PlanCode!).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var grandfathered = await db.Set<FeatureGrandfather>().AsNoTracking()
            .GroupBy(g => new { g.FeatureKey, g.PlanCode })
            .Select(g => new { g.Key.FeatureKey, g.Key.PlanCode, Count = g.Count() }).ToListAsync(ct);

        return Results.Ok(new FeatureMatrixDto(
            features.OrderBy(f => f.SortOrder).ThenBy(f => f.Name).Select(ToDto).ToList(),
            plans.Select(p => new MatrixPlanDto(p.Code, p.Name, p.Active, customers.GetValueOrDefault(p.Code),
                links.Where(l => l.PlanCode == p.Code).Select(l => l.FeatureKey).Order().ToList())).ToList(),
            grandfathered.Select(g => new GrandfatheredDto(g.FeatureKey, g.PlanCode, g.Count)).ToList()));
    }

    private static string? ValidateFeature(string name, string group, string kind, string? description)
    {
        if (name.Length is 0 or > 100) return "Enter a name (up to 100 characters).";
        if (group.Length is 0 or > 50) return "Enter a group (up to 50 characters), for example Money.";
        if (!FeatureKinds.All.Contains(kind)) return "Kind must be core (in the plans) or add_on (a paid add-on).";
        if (description is { Length: > 300 }) return "Keep the description to 300 characters.";
        return null;
    }

    private static async Task<IResult> CreateFeature(FeatureRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Fill in the feature.");
        var key = (request.Key ?? "").Trim().ToLowerInvariant();
        if (!FeatureKeyPattern().IsMatch(key))
            return Problem(StatusCodes.Status400BadRequest, "Keys are 2 to 50 lower-case letters, numbers or dashes.");
        var name = (request.Name ?? "").Trim();
        var group = (request.Group ?? "").Trim();
        var kind = (request.Kind ?? FeatureKinds.Core).Trim().ToLowerInvariant();
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (ValidateFeature(name, group, kind, description) is { } error) return Problem(StatusCodes.Status400BadRequest, error);
        if (await db.Set<PlanFeature>().AnyAsync(f => f.Key == key, ct))
            return Problem(StatusCodes.Status409Conflict, $"There's already a feature with the key {key}.");

        var now = clock.GetUtcNow().UtcDateTime;
        var feature = new PlanFeature
        {
            Key = key, Name = name, Group = group, Kind = kind, Description = description,
            SortOrder = request.SortOrder ?? (await db.Set<PlanFeature>().MaxAsync(f => (int?)f.SortOrder, ct) ?? 0) + 10,
            Active = request.Active ?? true, CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<PlanFeature>().Add(feature);
        // A core feature is in every plan (D7); an add-on is in none until it is put in one.
        var addToAll = request.AddToAllPlans ?? kind == FeatureKinds.Core;
        var plans = addToAll ? await db.Plans.Select(p => p.Code).ToListAsync(ct) : [];
        foreach (var plan in plans)
            db.Set<PlanFeatureLink>().Add(new PlanFeatureLink { PlanCode = plan, FeatureKey = key, AddedUtc = now, AddedBy = StaffName(user) });
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.FeatureSave, key, AuditStatus.Success,
            $"Added feature \"{name}\" ({FeatureKinds.Label(kind).ToLowerInvariant()}, {group})" +
            (plans.Count > 0 ? $", in all {plans.Count} plans." : ", not in any plan yet."));
        return Results.Ok(ToDto(feature));
    }

    private static async Task<IResult> UpdateFeature(string key, FeatureRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var featureKey = key.Trim().ToLowerInvariant();
        var feature = await db.Set<PlanFeature>().FirstOrDefaultAsync(f => f.Key == featureKey, ct);
        if (feature is null) return Problem(StatusCodes.Status404NotFound, "That feature wasn't found.");
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Nothing to change.");
        if (request.Key is { } k && k.Trim().ToLowerInvariant() != feature.Key)
            return Problem(StatusCodes.Status400BadRequest, "A feature's key can't be changed.");

        var name = request.Name?.Trim() ?? feature.Name;
        var group = request.Group?.Trim() ?? feature.Group;
        var kind = request.Kind?.Trim().ToLowerInvariant() ?? feature.Kind;
        var description = request.Description is null ? feature.Description
            : string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (ValidateFeature(name, group, kind, description) is { } error) return Problem(StatusCodes.Status400BadRequest, error);

        var changes = new List<string>();
        if (name != feature.Name) changes.Add($"name to \"{name}\"");
        if (group != feature.Group) changes.Add($"group to {group}");
        if (kind != feature.Kind) changes.Add($"kind to {FeatureKinds.Label(kind).ToLowerInvariant()}");
        if (description != feature.Description) changes.Add("description");
        if (request.SortOrder is { } order && order != feature.SortOrder) { changes.Add($"order to {order}"); feature.SortOrder = order; }
        if (request.Active is { } active && active != feature.Active)
        {
            // Hiding a feature that plans include would take it off customers' plan cards.
            if (!active && await db.Set<PlanFeatureLink>().AnyAsync(l => l.FeatureKey == feature.Key, ct))
                return Problem(StatusCodes.Status409Conflict,
                    "Plans still include this feature. Take it out of each plan first (customers keep it).");
            changes.Add(active ? "shown" : "hidden");
            feature.Active = active;
        }
        if (changes.Count == 0) return Results.Ok(ToDto(feature));

        feature.Name = name;
        feature.Group = group;
        feature.Kind = kind;
        feature.Description = description;
        feature.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.FeatureSave, feature.Key, AuditStatus.Success,
            "Changed " + string.Join("; ", changes) + ". Plans that include it keep it.");
        return Results.Ok(ToDto(feature));
    }

    private static async Task<IResult> AddPlanFeature(string code, string key, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var planCode = code.Trim().ToUpperInvariant();
        var featureKey = key.Trim().ToLowerInvariant();
        if (!await db.Plans.AnyAsync(p => p.Code == planCode, ct)) return Problem(StatusCodes.Status404NotFound, "That plan wasn't found.");
        var feature = await db.Set<PlanFeature>().FirstOrDefaultAsync(f => f.Key == featureKey, ct);
        if (feature is null) return Problem(StatusCodes.Status404NotFound, "That feature wasn't found.");
        if (!feature.Active) return Problem(StatusCodes.Status409Conflict, "Show the feature first, then add it to plans.");
        if (await db.Set<PlanFeatureLink>().AnyAsync(l => l.PlanCode == planCode && l.FeatureKey == featureKey, ct))
            return Results.Ok(new { planCode, featureKey, included = true });

        db.Set<PlanFeatureLink>().Add(new PlanFeatureLink
        {
            PlanCode = planCode, FeatureKey = featureKey, AddedUtc = clock.GetUtcNow().UtcDateTime, AddedBy = StaffName(user),
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.PlanFeatureAdd, $"{planCode} {featureKey}", AuditStatus.Success,
            $"{planCode} now includes \"{feature.Name}\".");
        return Results.Ok(new { planCode, featureKey, included = true });
    }

    /// <summary>
    /// D7: existing entitlements are never taken away. A feature leaves a plan with customers on it only when each of them
    /// keeps it (grandfathered); otherwise 409.
    /// </summary>
    private static async Task<IResult> RemovePlanFeature(string code, string key, RemovePlanFeatureRequest? request,
        ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var planCode = code.Trim().ToUpperInvariant();
        var featureKey = key.Trim().ToLowerInvariant();
        var link = await db.Set<PlanFeatureLink>().FirstOrDefaultAsync(l => l.PlanCode == planCode && l.FeatureKey == featureKey, ct);
        if (link is null) return Problem(StatusCodes.Status404NotFound, "That plan doesn't include that feature.");
        var feature = await db.Set<PlanFeature>().FirstAsync(f => f.Key == featureKey, ct);

        var holders = await db.BillingAccounts.Where(a => a.PlanCode == planCode && HoldsFeatures.Contains(a.Status))
            .Select(a => a.Id).ToListAsync(ct);
        var reason = request?.Reason?.Trim();
        var grandfathered = 0;
        if (holders.Count > 0)
        {
            if (request?.Grandfather != true)
                return Problem(StatusCodes.Status409Conflict,
                    $"{holders.Count} customer{(holders.Count == 1 ? " is" : "s are")} on this plan and {(holders.Count == 1 ? "has" : "have")} " +
                    $"\"{feature.Name}\". Existing customers never lose a feature: choose to let them keep it, then remove it.");
            if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
                return Problem(StatusCodes.Status400BadRequest, "Say why the feature is leaving the plan (up to 500 characters).");

            var now = clock.GetUtcNow().UtcDateTime;
            var already = await db.Set<FeatureGrandfather>().Where(g => g.FeatureKey == featureKey && holders.Contains(g.AccountId))
                .Select(g => g.AccountId).ToListAsync(ct);
            foreach (var id in holders.Except(already))
            {
                db.Set<FeatureGrandfather>().Add(new FeatureGrandfather
                {
                    AccountId = id, FeatureKey = featureKey, PlanCode = planCode, Reason = reason, CreatedBy = StaffName(user),
                    CreatedUtc = now,
                });
                grandfathered++;
            }
        }

        db.Set<PlanFeatureLink>().Remove(link);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.PlanFeatureRemove, $"{planCode} {featureKey}", AuditStatus.Success,
            $"{planCode} no longer includes \"{feature.Name}\" for new customers." +
            (holders.Count > 0 ? $" {holders.Count} existing customer{(holders.Count == 1 ? "" : "s")} keep it ({grandfathered} newly recorded). Reason: {reason}" : " No customers were on the plan."));
        return Results.Ok(new { planCode, featureKey, included = false, customersKeepingIt = holders.Count });
    }

    // ---------- Scheduled price moves ----------

    private sealed record MoveStats(int Affected, int NotOnStripe, int Trials, int Moved, int Failed);

    private static async Task<Dictionary<Guid, MoveStats>> MoveStatsAsync(BackOfficeDbContext db, IReadOnlyList<PriceMove> moves,
        CancellationToken ct)
    {
        var paying = BillingStatuses.PayingStatuses;
        var trials = BillingStatuses.TrialStatuses;
        var plans = moves.Select(m => m.PlanCode).Distinct().ToList();
        var accounts = await db.BillingAccounts.AsNoTracking().Where(a => a.PlanCode != null && plans.Contains(a.PlanCode))
            .Select(a => new { a.Id, a.PlanCode, a.Interval, a.Status, a.StripeSubscriptionId, a.StripePriceId }).ToListAsync(ct);
        var ids = moves.Select(m => m.Id).ToList();
        var rows = await db.Set<PriceMoveAccount>().AsNoTracking().Where(r => ids.Contains(r.MoveId))
            .Select(r => new { r.MoveId, r.AccountId, r.Status }).ToListAsync(ct);

        var result = new Dictionary<Guid, MoveStats>();
        foreach (var m in moves)
        {
            var mine = rows.Where(r => r.MoveId == m.Id).ToList();
            var moved = mine.Where(r => r.Status == PriceMoveAccountStatuses.Moved).Select(r => r.AccountId).ToHashSet();
            var onPlan = accounts.Where(a => a.PlanCode == m.PlanCode && a.Interval == m.Interval).ToList();
            var payingOnPlan = onPlan.Where(a => paying.Contains(a.Status)).ToList();
            var finished = m.Status is PriceMoveStatuses.Done or PriceMoveStatuses.Cancelled or PriceMoveStatuses.Rejected;
            result[m.Id] = new MoveStats(
                finished ? moved.Count
                    : payingOnPlan.Count(a => a.StripeSubscriptionId != null && (moved.Contains(a.Id) || m.StripePriceId == null || a.StripePriceId != m.StripePriceId)),
                finished ? 0 : payingOnPlan.Count(a => a.StripeSubscriptionId == null),
                finished ? 0 : onPlan.Count(a => trials.Contains(a.Status)),
                moved.Count,
                mine.Count(r => r.Status == PriceMoveAccountStatuses.Failed));
        }
        return result;
    }

    private static PriceMoveDto ToDto(PriceMove m, string planName, MoveStats stats, ClaimsPrincipal user) => new(
        m.Id, m.PlanCode, planName, m.Interval, m.FromCents, m.ToCents, m.IsRise, m.EffectiveUtc, m.NotifyByUtc, m.NoticeDays,
        m.Status, PriceMoveStatuses.Label(m.Status), m.Note, m.CreatedBy, m.CreatedUtc, m.ApprovedBy, m.ApprovedUtc,
        m.RejectedReason, m.CancelledBy, m.CancelledUtc, stats.Affected, stats.NotOnStripe, stats.Trials,
        BillingMath.RoundCents(BillingMath.MonthlyEffectCents(m.ToCents - m.FromCents, m.Interval) * stats.Affected),
        stats.Moved, stats.Failed,
        m.Status == PriceMoveStatuses.PendingApproval && CanApproveMoves(user) && m.CreatedById != StaffId(user),
        PriceMoveStatuses.Waiting.Contains(m.Status) && IsOwner(user), m.LastError, m.AppliedVersion);

    private static async Task<IResult> ListPriceMoves(ClaimsPrincipal user, BackOfficeDbContext db, CancellationToken ct)
    {
        var moves = await db.Set<PriceMove>().AsNoTracking().ToListAsync(ct);
        moves = moves.OrderBy(m => PriceMoveStatuses.Open.Contains(m.Status) ? 0 : 1).ThenByDescending(m => m.EffectiveUtc).ToList();
        var names = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, p => p.Name, ct);
        var stats = await MoveStatsAsync(db, moves, ct);
        return Results.Ok(new PriceMoveListDto(
            moves.Select(m => ToDto(m, names.GetValueOrDefault(m.PlanCode, m.PlanCode), stats[m.Id], user)).ToList(),
            await PriceMoveSettings.NoticeDaysAsync(db, ct)));
    }

    private static async Task<IResult> OneMove(PriceMove m, ClaimsPrincipal user, BackOfficeDbContext db, CancellationToken ct)
    {
        var name = (await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == m.PlanCode, ct))?.Name ?? m.PlanCode;
        var stats = await MoveStatsAsync(db, [m], ct);
        return Results.Ok(ToDto(m, name, stats[m.Id], user));
    }

    /// <summary>Who must be told (Phase 4 sends the notices) and when each one's new price starts.</summary>
    private static async Task<IResult> PriceMoveCustomers(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        var move = await db.Set<PriceMove>().AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct);
        if (move is null) return Problem(StatusCodes.Status404NotFound, "That price move wasn't found.");
        var paying = BillingStatuses.PayingStatuses;
        var accounts = await db.BillingAccounts.AsNoTracking()
            .Where(a => a.PlanCode == move.PlanCode && a.Interval == move.Interval && paying.Contains(a.Status))
            .OrderBy(a => a.PracticeName).ToListAsync(ct);
        var rows = await db.Set<PriceMoveAccount>().AsNoTracking().Where(r => r.MoveId == id)
            .ToDictionaryAsync(r => r.AccountId, ct);
        // Who was told: the price change notice for this move, per practice.
        var related = id.ToString();
        var told = await db.Set<Notices.NoticeSend>().AsNoTracking()
            .Where(s => s.RelatedId == related && s.Trigger == Notices.NoticeTriggers.PriceChange)
            .ToDictionaryAsync(s => s.AccountId, ct);
        return Results.Ok(accounts.Select(a =>
        {
            rows.TryGetValue(a.Id, out var row);
            told.TryGetValue(a.Id, out var notice);
            return new PriceMoveCustomerDto(a.Id, OrgNumbers.Format(a.OrgNumber), a.PracticeName, BillingStatuses.Label(a.Status),
                a.BillingEmail, a.CurrentPeriodEndUtc, FirstRenewalOnOrAfter(a.CurrentPeriodEndUtc, move.EffectiveUtc, a.Interval),
                a.StripeSubscriptionId is not null, row?.Status == PriceMoveAccountStatuses.Moved ? "moved" : null, row?.Error,
                notice?.Status, notice is null ? null : Notices.NoticeSendStatuses.Label(notice.Status), notice?.SentUtc);
        }).ToList());
    }

    /// <summary>The first renewal on or after <paramref name="effective"/>, counting on from the next renewal.</summary>
    public static DateTime? FirstRenewalOnOrAfter(DateTime? renews, DateTime effective, string interval)
    {
        if (renews is not { } at) return null;
        for (var i = 0; at < effective && i < 1000; i++)
            at = interval == BillingIntervals.Year ? at.AddYears(1) : at.AddMonths(1);
        return at;
    }

    private static async Task<IResult> CreatePriceMove(PriceMoveRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, Notices.NoticeEngine notices, CancellationToken ct)
    {
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Fill in the price move.");
        var planCode = (request.PlanCode ?? "").Trim().ToUpperInvariant();
        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == planCode, ct);
        if (plan is null) return Problem(StatusCodes.Status400BadRequest, "Choose a plan.");
        var interval = (request.Interval ?? "").Trim().ToLowerInvariant();
        if (!BillingIntervals.IsValid(interval)) return Problem(StatusCodes.Status400BadRequest, "Choose monthly or annual.");
        if (request.NewPriceExGstCents is not { } to || to < 100 || to > MaxPriceCents)
            return Problem(StatusCodes.Status400BadRequest, "The new price must be at least $1.00 and at most $100,000.");
        var from = plan.PriceFor(interval);
        if (to == from) return Problem(StatusCodes.Status400BadRequest, "That's the price already.");
        if (request.EffectiveDate is not { } date) return Problem(StatusCodes.Status400BadRequest, "Choose the day the new price starts.");
        var note = request.Note?.Trim();
        if (note is { Length: > 500 }) return Problem(StatusCodes.Status400BadRequest, "Keep the note to 500 characters.");

        var now = clock.GetUtcNow().UtcDateTime;
        var effective = (Utc(date) ?? date).Date;
        effective = DateTime.SpecifyKind(effective, DateTimeKind.Utc);
        var noticeDays = await PriceMoveSettings.NoticeDaysAsync(db, ct);
        var earliest = now.Date.AddDays(Math.Max(1, noticeDays));
        if (effective < earliest)
            return Problem(StatusCodes.Status400BadRequest,
                $"Price moves start at least {noticeDays} days ahead, so customers can be told. The earliest day is {earliest:d MMM yyyy}.");
        if (await db.Set<PriceMove>().AnyAsync(m => m.PlanCode == planCode && m.Interval == interval &&
                                                     PriceMoveStatuses.Open.Contains(m.Status), ct))
            return Problem(StatusCodes.Status409Conflict,
                "This plan already has a price move booked for that billing period. Cancel it first.");

        var move = new PriceMove
        {
            PlanCode = planCode, Interval = interval, FromCents = from, ToCents = to, EffectiveUtc = effective,
            NoticeDays = noticeDays, NotifyByUtc = effective.AddDays(-noticeDays),
            Status = to > from ? PriceMoveStatuses.PendingApproval : PriceMoveStatuses.Scheduled,
            Note = string.IsNullOrEmpty(note) ? null : note, CreatedById = StaffId(user), CreatedBy = StaffName(user),
            CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<PriceMove>().Add(move);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.PriceMoveCreate, PriceMoveJob.Target(move), AuditStatus.Success,
            $"Booked {PriceMoveJob.Describe(move)}. Customers to be told by {move.NotifyByUtc:d MMM yyyy}." +
            (move.IsRise ? " A price rise: waiting for a second person to approve." : " A price drop: scheduled."));
        if (move.Status == PriceMoveStatuses.Scheduled) await TellCustomersAsync(move, user, notices, audit, ct);
        return await OneMove(move, user, db, ct);
    }

    private static async Task<IResult> ApprovePriceMove(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, Notices.NoticeEngine notices, CancellationToken ct)
    {
        if (!CanApproveMoves(user))
            return Problem(StatusCodes.Status403Forbidden, "Only a Platform Owner or a money approver can approve price rises.");
        var move = await db.Set<PriceMove>().FirstOrDefaultAsync(m => m.Id == id, ct);
        if (move is null) return Problem(StatusCodes.Status404NotFound, "That price move wasn't found.");
        if (move.Status != PriceMoveStatuses.PendingApproval)
            return Problem(StatusCodes.Status409Conflict, "Only a price move waiting for approval can be approved.");
        if (move.CreatedById == StaffId(user))
            return Problem(StatusCodes.Status403Forbidden, "You booked this price rise, so someone else must approve it.");
        var now = clock.GetUtcNow().UtcDateTime;
        if (now.Date > move.NotifyByUtc)
            return Problem(StatusCodes.Status409Conflict,
                $"It's too late to tell customers {move.NoticeDays} days ahead. Cancel this one and book a later date.");

        // Only one person can approve it, however many press Approve at once.
        var updated = await db.Set<PriceMove>()
            .Where(m => m.Id == id && m.Status == PriceMoveStatuses.PendingApproval)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, PriceMoveStatuses.Scheduled)
                .SetProperty(m => m.ApprovedById, StaffId(user)).SetProperty(m => m.ApprovedBy, StaffName(user))
                .SetProperty(m => m.ApprovedUtc, now).SetProperty(m => m.UpdatedUtc, now), ct);
        if (updated == 0) return Problem(StatusCodes.Status409Conflict, "Someone else has just decided this one.");
        await db.Entry(move).ReloadAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.PriceMoveApprove, PriceMoveJob.Target(move), AuditStatus.Success,
            $"Approved {PriceMoveJob.Describe(move)}, booked by {move.CreatedBy}.");
        await TellCustomersAsync(move, user, notices, audit, ct);
        return await OneMove(move, user, db, ct);
    }

    /// <summary>
    /// Makes the price change notices as soon as a move is scheduled, well before its "tell customers by" date. They go out
    /// with the next send (within a minute); each practice told is recorded against the move.
    /// </summary>
    private static async Task TellCustomersAsync(PriceMove move, ClaimsPrincipal user, Notices.NoticeEngine notices, AuditLog audit,
        CancellationToken ct)
    {
        var made = await notices.QueuePriceMovesAsync(move.Id, null, ct);
        await audit.WriteStaffAsync(user, Notices.NoticeService.AuditSend, PriceMoveJob.Target(move), AuditStatus.Success,
            made == 0
                ? "No price change notices made (no practices to tell, or the notice is switched off)."
                : $"Made {made} price change notice{(made == 1 ? "" : "s")}, to go out before {move.NotifyByUtc:d MMM yyyy}.");
    }

    private static async Task<IResult> RejectPriceMove(Guid id, PriceMoveDecision? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!CanApproveMoves(user))
            return Problem(StatusCodes.Status403Forbidden, "Only a Platform Owner or a money approver can turn down price rises.");
        var move = await db.Set<PriceMove>().FirstOrDefaultAsync(m => m.Id == id, ct);
        if (move is null) return Problem(StatusCodes.Status404NotFound, "That price move wasn't found.");
        if (move.Status != PriceMoveStatuses.PendingApproval)
            return Problem(StatusCodes.Status409Conflict, "Only a price move waiting for approval can be turned down.");
        if (move.CreatedById == StaffId(user))
            return Problem(StatusCodes.Status403Forbidden, "You booked this one. Cancel it instead.");
        var reason = request?.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
            return Problem(StatusCodes.Status400BadRequest, "Say why (up to 500 characters).");

        var now = clock.GetUtcNow().UtcDateTime;
        move.Status = PriceMoveStatuses.Rejected;
        move.RejectedReason = reason;
        move.ApprovedById = StaffId(user);
        move.ApprovedBy = StaffName(user);
        move.ApprovedUtc = now;
        move.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.PriceMoveReject, PriceMoveJob.Target(move), AuditStatus.Success,
            $"Turned down {PriceMoveJob.Describe(move)}: {reason}");
        return await OneMove(move, user, db, ct);
    }

    private static async Task<IResult> CancelPriceMove(Guid id, PriceMoveDecision? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var move = await db.Set<PriceMove>().FirstOrDefaultAsync(m => m.Id == id, ct);
        if (move is null) return Problem(StatusCodes.Status404NotFound, "That price move wasn't found.");
        if (!PriceMoveStatuses.Waiting.Contains(move.Status))
            return Problem(StatusCodes.Status409Conflict, move.Status == PriceMoveStatuses.Started
                ? "Customers are already being moved, so this can't be cancelled. Book a new price move to change it back."
                : "This price move has already finished.");

        var now = clock.GetUtcNow().UtcDateTime;
        var updated = await db.Set<PriceMove>()
            .Where(m => m.Id == id && PriceMoveStatuses.Waiting.Contains(m.Status))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, PriceMoveStatuses.Cancelled)
                .SetProperty(m => m.CancelledBy, StaffName(user)).SetProperty(m => m.CancelledUtc, now)
                .SetProperty(m => m.UpdatedUtc, now), ct);
        if (updated == 0) return Problem(StatusCodes.Status409Conflict, "This price move has just started, so it can't be cancelled.");
        await db.Entry(move).ReloadAsync(ct);
        var reason = request?.Reason?.Trim();
        await audit.WriteStaffAsync(user, PricingAuditActions.PriceMoveCancel, PriceMoveJob.Target(move), AuditStatus.Success,
            $"Cancelled {PriceMoveJob.Describe(move)}." + (string.IsNullOrEmpty(reason) ? "" : $" Reason: {Cut(reason, 400)}"));
        return await OneMove(move, user, db, ct);
    }

    private static async Task<IResult> PutPriceMoveSettings(PriceMoveSettingsRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request?.NoticeDays is not { } days || days is < 0 or > PriceMoveSettings.MaxNoticeDays)
            return Problem(StatusCodes.Status400BadRequest, $"Notice must be 0 to {PriceMoveSettings.MaxNoticeDays} days.");
        var before = await PriceMoveSettings.NoticeDaysAsync(db, ct);
        if (before == days) return Results.Ok(new { noticeDays = days });
        var now = clock.GetUtcNow().UtcDateTime;
        var row = await db.BillingSettings.FirstOrDefaultAsync(s => s.Key == PriceMoveSettings.NoticeDaysKey, ct);
        var value = days.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (row is null) db.BillingSettings.Add(new BillingSetting { Key = PriceMoveSettings.NoticeDaysKey, Value = value, UpdatedUtc = now });
        else
        {
            row.Value = value;
            row.UpdatedUtc = now;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.PriceMoveSettings, "Price moves", AuditStatus.Success,
            $"Notice for price moves changed from {before} to {days} days. Moves already booked keep their dates.");
        return Results.Ok(new { noticeDays = days });
    }
}
