using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

public sealed record BillingSummaryDto(long MrrCents, int Active, int Trial, int PastDue, int CancelledThisMonth,
    int Total, bool StripeConnected, bool KavaniiConnected, DateTime? LastKavaniiSyncUtc,
    int TrialExpired = 0, int RenewingIn30Days = 0, int TrialsEndingIn7Days = 0, int CancellingAtPeriodEnd = 0,
    IReadOnlyList<PlanMrrDto>? MrrByPlan = null, int GracePeriod = 0, int Suspended = 0, int OpenMismatches = 0,
    IReadOnlyDictionary<string, int>? ByStatus = null);

/// <summary>Monthly revenue (ex GST) from one plan, and how many accounts pay it.</summary>
public sealed record PlanMrrDto(string? PlanCode, string Name, long MrrCents, int Accounts);

public sealed record AccountRowDto(Guid Id, Guid PracticeId, string PracticeName, string Status, string? PlanCode,
    string? PlanName, string Interval, int Places, long MrrCents, DateTime? TrialEndsUtc, DateTime? CurrentPeriodEndUtc,
    bool CancelAtPeriodEnd, DateTime? RegisteredUtc = null, string? OwnerName = null, string? OwnerEmail = null);

public sealed record AccountPageDto(int Page, int PageSize, int Total, IReadOnlyList<AccountRowDto> Items);

public sealed record KavaniiPushDto(string State, DateTime? SentUtc, DateTime? LastAttemptUtc, DateTime? NextAttemptUtc,
    int Attempts, string? LastError);

public sealed record AccountDetailDto(
    Guid Id, Guid PracticeId, string PracticeName, string Status, string? PlanCode, string? PlanName, string Interval,
    int Places, long MrrCents, DateTime? TrialEndsUtc, DateTime? CurrentPeriodEndUtc, bool CancelAtPeriodEnd,
    DateTime? CancelledUtc, NextPayment? NextPayment, string? PaymentMethodType, string? PaymentMethodLabel,
    string? StripeCustomerId, string? StripeSubscriptionId, bool HasStripeCustomer, bool HasLiveSubscription,
    long? LegacyAmountOffCents, decimal? LegacyPercentOff, DateTime? LegacyPriceUntilUtc, bool HasLegacyCoupon,
    DateTime? LastKavaniiSyncUtc, DateTime CreatedUtc, DateTime UpdatedUtc, KavaniiPushDto KavaniiPush,
    bool StripeConnected, string? ZohoSubscriptionId = null, DateTime? MovedFromZohoUtc = null, long? ZohoAmountCents = null,
    string? ZohoCustomerId = null, long ZohoOwedCents = 0, long ZohoUnusedCreditCents = 0, string? Abn = null,
    string? BillingAddress = null, string? BillingEmail = null, string? StatusLabel = null, DateTime? GraceEndsUtc = null,
    DateTime? StatusChangedUtc = null, bool OnTrial = false, bool NoticesHeld = false, string? NoticesHeldReason = null,
    int? KavaniiPractitioners = null);

public sealed record ExtendTrialRequest(DateTime? TrialEndsUtc);

public sealed record LegacyPriceRequest(long? AmountOffCents, decimal? PercentOff);

public sealed record CheckoutLinkRequest(string? PlanCode, string? Interval);

public sealed record StaffPlanDto(string Code, string Name, int Practitioners, long MonthlyExGstCents,
    long AnnualExGstCents, bool Active, bool NeedsSync, DateTime? SyncedUtc, bool HasStripePrices, int SortOrder);

public sealed record PlanListDto(IReadOnlyList<StaffPlanDto> Plans, bool StripeConnected);

public sealed record UpdatePlanRequest(string? Name, long? MonthlyExGstCents, long? AnnualExGstCents, bool? Active);

/// <summary>
/// Staff screens: Billing and Admin can view and act; Support can only view. Every action is audited.
/// </summary>
public static class BillingStaffEndpoints
{
    public const long MaxPriceCents = 10_000_000; // $100,000
    public static readonly TimeSpan LongestTrialExtension = TimeSpan.FromDays(365);

    public static void MapBillingStaffEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/billing").WithTags("Billing").RequireAuthorization(Policies.BillingView);
        view.MapGet("/summary", Summary);
        view.MapGet("/accounts", Accounts);
        view.MapGet("/accounts/{id:guid}", Account);
        view.MapGet("/accounts/{id:guid}/invoices", AccountInvoices);
        view.MapGet("/plans", Plans);

        var act = app.MapGroup("/api/billing").WithTags("Billing").RequireAuthorization(Policies.Billing);
        act.MapPost("/sync-kavanii", SyncKavanii);
        act.MapPost("/accounts/{id:guid}/extend-trial", ExtendTrial);
        act.MapPost("/accounts/{id:guid}/refresh-from-kavanii", RefreshFromKavanii);
        act.MapPost("/accounts/{id:guid}/legacy-price", LegacyPrice);
        act.MapPost("/accounts/{id:guid}/cancel-at-period-end", (Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
            BillingService billing, IStripeGateway stripe, AuditLog audit, CancellationToken ct) =>
            SetCancel(id, true, user, db, billing, stripe, audit, ct));
        act.MapPost("/accounts/{id:guid}/resume", (Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
            BillingService billing, IStripeGateway stripe, AuditLog audit, CancellationToken ct) =>
            SetCancel(id, false, user, db, billing, stripe, audit, ct));
        act.MapPost("/accounts/{id:guid}/checkout-link", CheckoutLink);
        // Prices are Platform Owner only (also through /api/pricing, which records versions).
        act.MapPut("/plans/{code}", UpdatePlan).RequireAuthorization(Policies.Pricing);
        act.MapPost("/plans/sync", SyncPlans);

        // Moving practices off Zoho Billing (Admin only): preview first, then save. The CSV comes as text in a JSON body.
        var move = app.MapGroup("/api/billing/zoho-move").WithTags("Billing").RequireAuthorization(Policies.Admin);
        move.MapPost("/refresh-from-kavanii", (ZohoMoveRequest? request, ClaimsPrincipal user, ZohoMove zoho, AuditLog audit, CancellationToken ct) =>
            RunMove(user, audit, "Refresh from Kavanii", request?.Preview ?? true, () => zoho.RefreshFromKavaniiAsync(request?.Preview ?? true, ct)));
        move.MapPost("/subscriptions", (ZohoMoveRequest? request, ClaimsPrincipal user, ZohoMove zoho, AuditLog audit, CancellationToken ct) =>
            RunMove(user, audit, "Zoho subscriptions import", request?.Preview ?? true, () => zoho.ImportSubscriptionsAsync(request?.Csv ?? "", request?.Preview ?? true, ct)))
            .WithMetadata(new RequestSizeLimitMetadata(ZohoMoveBodyLimit));
        move.MapPost("/invoices", (ZohoMoveRequest? request, ClaimsPrincipal user, ZohoMove zoho, AuditLog audit, CancellationToken ct) =>
            RunMove(user, audit, "Zoho invoices import", request?.Preview ?? true, () => zoho.ImportInvoicesAsync(request?.Csv ?? "", request?.Preview ?? true, ct)))
            .WithMetadata(new RequestSizeLimitMetadata(ZohoMoveBodyLimit));
        move.MapPost("/customers", (ZohoMoveRequest? request, ClaimsPrincipal user, ZohoMove zoho, AuditLog audit, CancellationToken ct) =>
            RunMove(user, audit, "Zoho customers import", request?.Preview ?? true, () => zoho.ImportCustomersAsync(request?.Csv ?? "", request?.Preview ?? true, ct)))
            .WithMetadata(new RequestSizeLimitMetadata(ZohoMoveBodyLimit));
        move.MapPost("/credit-notes", (ZohoMoveRequest? request, ClaimsPrincipal user, ZohoMove zoho, AuditLog audit, CancellationToken ct) =>
            RunMove(user, audit, "Zoho credit notes import", request?.Preview ?? true, () => zoho.ImportCreditNotesAsync(request?.Csv ?? "", request?.Preview ?? true, ct)))
            .WithMetadata(new RequestSizeLimitMetadata(ZohoMoveBodyLimit));
        move.MapPost("/payments", (ZohoMoveRequest? request, ClaimsPrincipal user, ZohoMove zoho, AuditLog audit, CancellationToken ct) =>
            RunMove(user, audit, "Zoho payments import", request?.Preview ?? true, () => zoho.ImportPaymentsAsync(request?.Csv ?? "", request?.Preview ?? true, ct)))
            .WithMetadata(new RequestSizeLimitMetadata(ZohoMoveBodyLimit));
        move.MapGet("/reconciliation", async (ZohoMove zoho, CancellationToken ct) => Results.Ok(await zoho.ReconcileAsync(ct)));
        move.MapGet("/reconciliation.csv", async (ClaimsPrincipal user, ZohoMove zoho, AuditLog audit, CancellationToken ct) =>
        {
            var report = await zoho.ReconcileAsync(ct);
            await audit.WriteStaffAsync(user, BillingAuditActions.ZohoMove, "Reconciliation export", AuditStatus.Success,
                $"Downloaded the Zoho reconciliation ({report.Practices} practices).");
            return Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(ZohoMove.ReconciliationCsv(report))).ToArray(),
                "text/csv", $"zoho-reconciliation-{report.GeneratedUtc:yyyyMMdd-HHmm}.csv");
        });
    }

    public const int ZohoMoveBodyLimit = 20 * 1024 * 1024;

    public sealed record ZohoMoveRequest(string? Csv, bool Preview = true);

    private static async Task<IResult> RunMove(ClaimsPrincipal user, AuditLog audit, string step, bool preview, Func<Task<ZohoMoveResult>> run)
    {
        try
        {
            var result = await run();
            if (!preview)
                await audit.WriteStaffAsync(user, BillingAuditActions.ZohoMove, step, AuditStatus.Success,
                    $"{step}: {result.Rows} rows, {result.Matched} matched, {result.Updated} changed, {result.Skipped} skipped.");
            return Results.Ok(result);
        }
        catch (ZohoImportException e)
        {
            return Problem(StatusCodes.Status400BadRequest, e.Message);
        }
        catch (KavaniiServiceException e)
        {
            return Problem(StatusCodes.Status503ServiceUnavailable, e.Message);
        }
    }

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    private static IResult NotConnected() => Problem(StatusCodes.Status503ServiceUnavailable, BillingMessages.NotConnected);

    private static bool HasLiveSubscription(BillingAccount a) =>
        a.StripeSubscriptionId is not null && a.Status != BillingStatuses.Cancelled;

    /// <summary>cus_ABCDEFGH1234 becomes cus_…1234. Enough to match with Stripe's dashboard, not to copy.</summary>
    public static string? Mask(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var underscore = id.IndexOf('_');
        var prefix = underscore > 0 ? id[..(underscore + 1)] : "";
        return id.Length - prefix.Length <= 4 ? id : $"{prefix}…{id[^4..]}";
    }

    private static string Money(long cents) => (cents / 100m).ToString("$#,##0.00");

    private static string Date(DateTime? value) => value?.ToString("d MMM yyyy") ?? "none";

    // ---------- Views ----------

    private static async Task<IResult> Summary(BackOfficeDbContext db, IStripeGateway stripe,
        KavaniiServiceClient kavanii, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var accounts = await db.BillingAccounts.AsNoTracking().ToListAsync(ct);
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);

        var mrr = accounts.Sum(a => BillingMath.MrrCents(a, PlanOf(a, plans), now));
        var byPlan = accounts
            .Select(a => (a, cents: BillingMath.MrrCents(a, PlanOf(a, plans), now)))
            .Where(x => x.cents > 0)
            .GroupBy(x => x.a.PlanCode)
            .Select(g => new PlanMrrDto(g.Key, g.Key is { } code && plans.TryGetValue(code, out var p) ? p.Name : "No plan",
                BillingMath.RoundCents(g.Sum(x => x.cents)), g.Count()))
            .OrderByDescending(x => x.MrrCents).ToList();
        var paying = BillingStatuses.PayingStatuses;
        var openMismatches = await db.StripeMismatches.CountAsync(m => m.ResolvedUtc == null, ct);
        return Results.Ok(new BillingSummaryDto(
            BillingMath.RoundCents(mrr),
            accounts.Count(a => BillingStatuses.IsPaying(a.Status) && !BillingStatuses.IsOverdue(a.Status)),
            accounts.Count(a => BillingStatuses.IsTrial(a.Status)),
            accounts.Count(a => BillingStatuses.IsOverdue(a.Status)),
            accounts.Count(a => a.Status == BillingStatuses.Cancelled && a.CancelledUtc >= monthStart),
            accounts.Count,
            stripe.IsConfigured,
            kavanii.IsConfigured,
            accounts.Max(a => a.LastKavaniiSyncUtc),
            accounts.Count(a => a.Status == BillingStatuses.TrialExpired),
            accounts.Count(a => paying.Contains(a.Status) && !a.CancelAtPeriodEnd &&
                                a.CurrentPeriodEndUtc >= now && a.CurrentPeriodEndUtc < now.AddDays(30)),
            accounts.Count(a => BillingStatuses.IsTrial(a.Status) && a.TrialEndsUtc >= now && a.TrialEndsUtc < now.AddDays(7)),
            accounts.Count(a => paying.Contains(a.Status) && a.CancelAtPeriodEnd),
            byPlan,
            accounts.Count(a => a.Status == BillingStatuses.GracePeriod),
            accounts.Count(a => a.Status == BillingStatuses.Suspended),
            openMismatches,
            BillingStatuses.All.ToDictionary(x => x, x => accounts.Count(a => a.Status == x))));
    }

    /// <summary>What happens next: the trial ending, or the subscription renewing or ending.</summary>
    private static DateTime? NextDate(BillingAccount a) =>
        BillingStatuses.IsTrial(a.Status) || a.Status == BillingStatuses.TrialExpired ? a.TrialEndsUtc
        : a.Status == BillingStatuses.GracePeriod ? a.GraceEndsUtc ?? a.CurrentPeriodEndUtc
        : a.CurrentPeriodEndUtc;

    private static Plan? PlanOf(BillingAccount a, IReadOnlyDictionary<string, Plan> plans) =>
        a.PlanCode is not null && plans.TryGetValue(a.PlanCode, out var plan) ? plan : null;

    private static async Task<IResult> Accounts(BackOfficeDbContext db, TimeProvider clock, string? search,
        string? status, int? page, int? pageSize, string? sort, CancellationToken ct)
    {
        var size = Math.Clamp(pageSize ?? 50, 1, 200);
        var current = Math.Max(page ?? 1, 1);
        var query = db.BillingAccounts.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(status))
        {
            var wanted = status.Trim().ToLowerInvariant();
            if (!BillingStatuses.All.Contains(wanted))
                return Problem(StatusCodes.Status400BadRequest,
                    "Status must be one of: " + string.Join(", ", BillingStatuses.All) + ".");
            query = query.Where(a => a.Status == wanted);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var lower = term.ToLowerInvariant();
            Guid.TryParse(term, out var asGuid);
            // Also the registered owner (or any active contact) by name or email.
            var byContact = db.Set<Customers.CustomerContact>().Where(c => !c.IsArchived &&
                (c.Name.ToLower().Contains(lower) || (c.Email != null && c.Email.Contains(lower)))).Select(c => c.AccountId);
            query = query.Where(a => a.PracticeName.ToLower().Contains(lower) || a.PracticeId == asGuid ||
                                     a.StripeCustomerId == term || byContact.Contains(a.Id));
        }

        var sortKey = (sort ?? "name").Trim().ToLowerInvariant();
        if (sortKey is not ("name" or "" or "-name" or "mrr" or "next" or "registered" or "-registered"))
            return Problem(StatusCodes.Status400BadRequest, "Sort must be name, -name, mrr, next, registered or -registered.");

        var total = await query.CountAsync(ct);
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        List<BillingAccount> rows;
        if (sortKey is "mrr" or "next")
        {
            // MRR depends on the plan and the date, so these two sort in memory (accounts number in the hundreds).
            var everything = await query.ToListAsync(ct);
            var ordered = sortKey == "mrr"
                ? everything.OrderByDescending(a => BillingMath.MrrCents(a, PlanOf(a, plans), now))
                : everything.OrderBy(a => NextDate(a) is null).ThenBy(a => NextDate(a));
            rows = ordered.ThenBy(a => a.PracticeName).ThenBy(a => a.Id).Skip((current - 1) * size).Take(size).ToList();
        }
        else
        {
            var ordered = sortKey switch
            {
                "-name" => query.OrderByDescending(a => a.PracticeName),
                // Newest registrations first; practices not yet dated by the sync last either way.
                "registered" => query.OrderBy(a => a.RegisteredUtc == null).ThenByDescending(a => a.RegisteredUtc).ThenBy(a => a.PracticeName),
                "-registered" => query.OrderBy(a => a.RegisteredUtc == null).ThenBy(a => a.RegisteredUtc).ThenBy(a => a.PracticeName),
                _ => query.OrderBy(a => a.PracticeName),
            };
            rows = await ordered.ThenBy(a => a.Id).Skip((current - 1) * size).Take(size).ToListAsync(ct);
        }

        // The registered owner: an active Owner contact (primary first), else the primary contact.
        var ids = rows.Select(a => a.Id).ToList();
        var owners = (await db.Set<Customers.CustomerContact>().AsNoTracking()
                .Where(c => ids.Contains(c.AccountId) && !c.IsArchived && (c.Role == Customers.ContactRoles.Owner || c.IsPrimary))
                .Select(c => new { c.AccountId, c.Name, c.Email, c.Role, c.IsPrimary, c.CreatedUtc }).ToListAsync(ct))
            .GroupBy(c => c.AccountId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.Role == Customers.ContactRoles.Owner)
                .ThenByDescending(c => c.IsPrimary).ThenBy(c => c.CreatedUtc).First());

        var items = rows.Select(a =>
        {
            var plan = PlanOf(a, plans);
            var owner = owners.GetValueOrDefault(a.Id);
            return new AccountRowDto(a.Id, a.PracticeId, a.PracticeName, a.Status, a.PlanCode, plan?.Name, a.Interval,
                a.Places, BillingMath.RoundCents(BillingMath.MrrCents(a, plan, now)), a.TrialEndsUtc,
                a.CurrentPeriodEndUtc, a.CancelAtPeriodEnd, a.RegisteredUtc, owner?.Name, owner?.Email);
        }).ToList();
        return Results.Ok(new AccountPageDto(current, size, total, items));
    }

    private static async Task<IResult> Account(Guid id, BackOfficeDbContext db, IStripeGateway stripe,
        TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Problem(StatusCodes.Status404NotFound, "That billing account wasn't found.");
        return Results.Ok(await Detail(a, db, stripe, clock, ct));
    }

    private static async Task<AccountDetailDto> Detail(BillingAccount a, BackOfficeDbContext db, IStripeGateway stripe,
        TimeProvider clock, CancellationToken ct)
    {
        var plan = a.PlanCode is null ? null : await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == a.PlanCode, ct);
        var lastSent = await db.KavaniiOutbox.AsNoTracking()
            .Where(o => o.PracticeId == a.PracticeId && o.SentUtc != null)
            .OrderByDescending(o => o.Id).FirstOrDefaultAsync(ct);
        var pending = await db.KavaniiOutbox.AsNoTracking()
            .Where(o => o.PracticeId == a.PracticeId && o.SentUtc == null)
            .OrderByDescending(o => o.Id).FirstOrDefaultAsync(ct);

        var push = pending is not null
            ? new KavaniiPushDto(pending.LastError is null ? "pending" : "failing", lastSent?.SentUtc,
                pending.LastAttemptUtc, pending.NextAttemptUtc, pending.Attempts, pending.LastError)
            : lastSent is not null
                ? new KavaniiPushDto("sent", lastSent.SentUtc, lastSent.LastAttemptUtc, null, lastSent.Attempts, null)
                : new KavaniiPushDto("never", null, null, null, 0, null);

        var now = clock.GetUtcNow().UtcDateTime;
        return new AccountDetailDto(a.Id, a.PracticeId, a.PracticeName, a.Status, a.PlanCode, plan?.Name, a.Interval,
            a.Places, BillingMath.RoundCents(BillingMath.MrrCents(a, plan, now)), a.TrialEndsUtc, a.CurrentPeriodEndUtc,
            a.CancelAtPeriodEnd, a.CancelledUtc, BillingMath.Next(a, plan), a.PaymentMethodType, a.PaymentMethodLabel,
            Mask(a.StripeCustomerId), Mask(a.StripeSubscriptionId), a.StripeCustomerId is not null, HasLiveSubscription(a),
            a.LegacyAmountOffCents, a.LegacyPercentOff, a.LegacyPriceUntilUtc, a.LegacyCouponId is not null,
            a.LastKavaniiSyncUtc, a.CreatedUtc, a.UpdatedUtc, push, stripe.IsConfigured, a.ZohoSubscriptionId, a.MovedFromZohoUtc,
            a.ZohoAmountCents, a.ZohoCustomerId,
            await db.ImportedInvoices.Where(i => i.AccountId == a.Id && i.Kind == ImportedDocumentKinds.Invoice && i.Status != "void").SumAsync(i => i.BalanceCents, ct),
            await db.ImportedInvoices.Where(i => i.AccountId == a.Id && i.Kind == ImportedDocumentKinds.CreditNote && i.Status != "void").SumAsync(i => i.BalanceCents, ct),
            a.Abn, a.BillingAddress, a.BillingEmail, BillingStatuses.Label(a.Status), a.GraceEndsUtc, a.StatusChangedUtc,
            BillingStatuses.IsTrial(a.Status), a.NoticesHeld, a.NoticesHeldReason, a.KavaniiPractitioners);
    }

    /// <summary>For the lifecycle endpoints (same shape as the account page).</summary>
    internal static Task<AccountDetailDto> DetailFor(BillingAccount a, BackOfficeDbContext db, IStripeGateway stripe,
        TimeProvider clock, CancellationToken ct) => Detail(a, db, stripe, clock, ct);

    private static async Task<IResult> AccountInvoices(Guid id, BackOfficeDbContext db, IStripeGateway stripe,
        CancellationToken ct)
    {
        var a = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Problem(StatusCodes.Status404NotFound, "That billing account wasn't found.");
        var imported = await BillingServiceEndpoints.ImportedFor(db, a.Id, ct);
        if (a.StripeCustomerId is null) return Results.Ok(new InvoiceList(imported));
        if (!stripe.IsConfigured) return imported.Count > 0 ? Results.Ok(new InvoiceList(imported)) : NotConnected();
        try
        {
            var all = (await BillingServiceEndpoints.InvoicesFor(stripe, a.StripeCustomerId, ct)).Concat(imported)
                .OrderByDescending(i => i.Date).ToList();
            return Results.Ok(new InvoiceList(all));
        }
        catch (StripeGatewayException e)
        {
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static async Task<IResult> Plans(BackOfficeDbContext db, IStripeGateway stripe, CancellationToken ct)
    {
        var plans = await db.Plans.AsNoTracking().OrderBy(p => p.SortOrder).ToListAsync(ct);
        return Results.Ok(new PlanListDto(plans.Select(ToStaffDto).ToList(), stripe.IsConfigured));
    }

    private static StaffPlanDto ToStaffDto(Plan p) => new(p.Code, p.Name, p.Practitioners, p.MonthlyExGstCents,
        p.AnnualExGstCents, p.Active, p.NeedsSync, p.SyncedUtc,
        p.StripeMonthlyPriceId is not null && p.StripeAnnualPriceId is not null, p.SortOrder);

    // ---------- Actions ----------

    private static async Task<IResult> SyncKavanii(ClaimsPrincipal user, KavaniiPracticeSync sync,
        KavaniiServiceClient kavanii, AuditLog audit, CancellationToken ct)
    {
        if (!kavanii.IsConfigured)
            return Problem(StatusCodes.Status503ServiceUnavailable, "The Kavanii connection isn't set up on this server.");
        try
        {
            var result = await sync.RunAsync(ct);
            await audit.WriteStaffAsync(user, BillingAuditActions.KavaniiSync, "GET /service/v1/practices",
                AuditStatus.Success,
                $"Sync now: checked {result.Seen} practices, {result.Created} new, {result.Renamed} renamed, " +
                $"{result.Removed} removed (deleted in Kavanii), {result.Restored} back again.");
            return Results.Ok(result);
        }
        catch (KavaniiServiceException e)
        {
            await audit.WriteStaffAsync(user, BillingAuditActions.KavaniiSync, "GET /service/v1/practices",
                AuditStatus.Failure, e.Message);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static async Task<IResult> ExtendTrial(Guid id, ExtendTrialRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, BillingService billing, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Problem(StatusCodes.Status404NotFound, "That billing account wasn't found.");
        if (!BillingStatuses.IsTrial(a.Status) && a.Status != BillingStatuses.TrialExpired)
            return Problem(StatusCodes.Status409Conflict, "Only a practice on a trial (or whose trial ended) can have its trial extended.");
        if (HasLiveSubscription(a))
            return Problem(StatusCodes.Status409Conflict,
                "This practice already has a Stripe subscription, so its trial is set in Stripe, not here.");

        var now = clock.GetUtcNow().UtcDateTime;
        if (request?.TrialEndsUtc is not { } wanted)
            return Problem(StatusCodes.Status400BadRequest, "Choose the date the trial should end.");
        // A picked date keeps access to the end of that day in Sydney, not to 11 am on it (defect 84).
        var ends = TrialDates.FromStaffChoice(wanted);
        if (ends <= now) return Problem(StatusCodes.Status400BadRequest, "The new trial end must be in the future.");
        if (ends - now > LongestTrialExtension)
            return Problem(StatusCodes.Status400BadRequest, "A trial can be extended by up to a year from today.");

        var previous = a.TrialEndsUtc;
        a.TrialEndsUtc = ends;
        db.ChangeActor = SubscriptionChangeActor.Staff(user, $"Trial extended to {Date(ends)}.");
        billing.SetStatus(a, BillingStatuses.TrialExtended);
        a.UpdatedUtc = now;
        await billing.EnqueuePushAsync(a, ct);
        await db.SaveChangesAsync(ct);

        await audit.WriteStaffAsync(user, BillingAuditActions.ExtendTrial, $"{a.PracticeName} ({a.PracticeId})",
            AuditStatus.Success,
            $"Trial end moved from {Date(previous)} to {Date(ends)}. Kavanii only; nothing changed in Stripe.");
        return Results.Ok(await Detail(a, db, billing.Stripe, clock, ct));
    }

    /// <summary>
    /// Reads the practice from Kavanii now: its practitioners (and so its plan, when it isn't on Stripe yet), onboarding,
    /// activation and registered owners. The same as the hourly sync, for one practice.
    /// </summary>
    private static async Task<IResult> RefreshFromKavanii(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        global::Kavanii.BackOffice.Api.Trials.TrialActivitySync sync, KavaniiServiceClient kavanii, BillingService billing,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Problem(StatusCodes.Status404NotFound, "That billing account wasn't found.");
        if (!kavanii.IsConfigured) return Problem(StatusCodes.Status503ServiceUnavailable, "The Kavanii connection isn't set up on this server.");

        var planBefore = a.PlanCode;
        var placesBefore = a.Places;
        if (await sync.SyncAsync(a, clock.GetUtcNow().UtcDateTime, ct) is null)
            return Problem(StatusCodes.Status502BadGateway, "Kavanii didn't answer. Try again shortly.");
        await db.SaveChangesAsync(ct);

        var plan = a.PlanCode == planBefore && a.Places == placesBefore
            ? $"plan unchanged ({a.PlanCode ?? "none"})"
            : $"plan {planBefore ?? "none"} ({placesBefore} practitioners) to {a.PlanCode} ({a.Places} practitioners)";
        await audit.WriteStaffAsync(user, BillingAuditActions.KavaniiRefresh, $"{a.PracticeName} ({a.PracticeId})",
            AuditStatus.Success, $"Refreshed from Kavanii: {a.KavaniiPractitioners} practitioners, {plan}.");
        return Results.Ok(await Detail(a, db, billing.Stripe, clock, ct));
    }

    private static async Task<IResult> LegacyPrice(Guid id, LegacyPriceRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, BillingService billing, IStripeGateway stripe, AuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Problem(StatusCodes.Status404NotFound, "That billing account wasn't found.");

        var amountOff = request?.AmountOffCents;
        var percentOff = request?.PercentOff;
        if ((amountOff is null) == (percentOff is null))
            return Problem(StatusCodes.Status400BadRequest, "Enter either a dollar amount off or a percentage off, not both.");
        if (amountOff is not null && amountOff is < 1 or > MaxPriceCents)
            return Problem(StatusCodes.Status400BadRequest, "The amount off must be more than $0.");
        if (percentOff is not null && (percentOff <= 0 || percentOff > 100))
            return Problem(StatusCodes.Status400BadRequest, "The percentage off must be more than 0 and at most 100.");
        if (!stripe.IsConfigured) return NotConnected();

        var now = clock.GetUtcNow().UtcDateTime;
        var until = now.AddMonths(12);
        var describe = amountOff is not null ? $"{Money(amountOff.Value)} off each invoice" : $"{percentOff:0.##}% off";
        try
        {
            var couponId = await stripe.CreateCouponAsync(
                new StripeCouponRequest($"Legacy price {a.PracticeName}", amountOff, percentOff, 12), ct);
            var appliedNow = HasLiveSubscription(a);
            if (appliedNow) await stripe.ApplyCouponAsync(a.StripeSubscriptionId!, couponId, ct);

            a.LegacyCouponId = couponId;
            a.LegacyAmountOffCents = amountOff;
            a.LegacyPercentOff = percentOff;
            a.LegacyPriceUntilUtc = until;
            a.UpdatedUtc = now;
            await db.SaveChangesAsync(ct);

            await audit.WriteStaffAsync(user, BillingAuditActions.LegacyPrice, $"{a.PracticeName} ({a.PracticeId})",
                AuditStatus.Success,
                $"Legacy price: {describe} for 12 months, until {Date(until)}. " +
                (appliedNow ? "Applied to the Stripe subscription." : "Will apply when they subscribe."));
            return Results.Ok(await Detail(a, db, stripe, clock, ct));
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteStaffAsync(user, BillingAuditActions.LegacyPrice, $"{a.PracticeName} ({a.PracticeId})",
                AuditStatus.Failure, e.Message);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static async Task<IResult> SetCancel(Guid id, bool cancel, ClaimsPrincipal user, BackOfficeDbContext db,
        BillingService billing, IStripeGateway stripe, AuditLog audit, CancellationToken ct)
    {
        var action = cancel ? BillingAuditActions.CancelAtPeriodEnd : BillingAuditActions.Resume;
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Problem(StatusCodes.Status404NotFound, "That billing account wasn't found.");
        if (!HasLiveSubscription(a))
            return Problem(StatusCodes.Status409Conflict, "This practice has no Stripe subscription to change.");
        if (a.CancelAtPeriodEnd == cancel)
            return Problem(StatusCodes.Status409Conflict, cancel
                ? "This subscription is already set to cancel at the end of the period."
                : "This subscription isn't set to cancel, so there's nothing to resume.");
        if (!stripe.IsConfigured) return NotConnected();

        try
        {
            var info = await stripe.SetCancelAtPeriodEndAsync(a.StripeSubscriptionId!, cancel, ct, PracticePortalEndpoints.CancelKey(a, cancel));
            var before = BillingService.PayloadFor(a);
            db.ChangeActor = SubscriptionChangeActor.Staff(user,
                cancel ? "Set to cancel at the end of the period." : "Cancellation withdrawn.");
            await billing.ApplySubscriptionAsync(a, info, ct);
            a.CancelAtPeriodEnd = cancel;
            billing.MatchCancellation(a, cancel ? "Set to cancel at the end of the period." : "Cancellation withdrawn.");
            a.UpdatedUtc = billing.Clock.GetUtcNow().UtcDateTime;
            if (BillingService.PayloadFor(a) != before) await billing.EnqueuePushAsync(a, ct);
            await db.SaveChangesAsync(ct);

            await audit.WriteStaffAsync(user, action, $"{a.PracticeName} ({a.PracticeId})", AuditStatus.Success,
                cancel
                    ? $"Set to cancel at the end of the period ({Date(a.CurrentPeriodEndUtc)}). No refund; access continues until then."
                    : "Cancellation withdrawn. The subscription renews as normal.");
            return Results.Ok(await Detail(a, db, stripe, billing.Clock, ct));
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteStaffAsync(user, action, $"{a.PracticeName} ({a.PracticeId})", AuditStatus.Failure, e.Message);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static async Task<IResult> CheckoutLink(Guid id, CheckoutLinkRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, BillingService billing, IStripeGateway stripe, AuditLog audit, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Problem(StatusCodes.Status404NotFound, "That billing account wasn't found.");

        var interval = (request?.Interval ?? "").Trim().ToLowerInvariant();
        if (!BillingIntervals.IsValid(interval))
            return Problem(StatusCodes.Status400BadRequest, "Choose monthly or annual.");
        var code = (request?.PlanCode ?? "").Trim().ToUpperInvariant();
        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == code && p.Active, ct);
        if (plan is null) return Problem(StatusCodes.Status400BadRequest, "Choose one of the active plans.");
        if (HasLiveSubscription(a))
            return Problem(StatusCodes.Status409Conflict,
                "This practice already has a Stripe subscription. They can change plan in Kavanii's Settings, Subscription.");
        var returnUrl = billing.ReturnUrls.FirstOrDefault();
        if (returnUrl is null)
            return Problem(StatusCodes.Status409Conflict,
                "Kavanii:ReturnUrls isn't set on this server, so there's nowhere to send the practice after paying.");
        if (!stripe.IsConfigured) return NotConnected();

        try
        {
            var outcome = await billing.CheckoutAsync(a, plan, interval, returnUrl, ct);
            if (outcome is not CheckoutOutcome.Url link)
                return Problem(StatusCodes.Status409Conflict,
                    "That plan hasn't been set up in Stripe yet. Use Sync plans to Stripe on the Plans page first.");

            await audit.WriteStaffAsync(user, BillingAuditActions.CheckoutLink, $"{a.PracticeName} ({a.PracticeId})",
                AuditStatus.Success,
                $"Checkout link made for {plan.Name}, {(interval == BillingIntervals.Year ? "annual" : "monthly")}.");
            return Results.Ok(new { url = link.CheckoutUrl });
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteStaffAsync(user, BillingAuditActions.CheckoutLink, $"{a.PracticeName} ({a.PracticeId})",
                AuditStatus.Failure, e.Message);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static async Task<IResult> UpdatePlan(string code, UpdatePlanRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, CancellationToken ct)
    {
        var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == code.ToUpper(), ct);
        if (plan is null) return Problem(StatusCodes.Status404NotFound, "That plan wasn't found.");
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Nothing to change.");

        var name = request.Name?.Trim();
        if (name is not null && name.Length is 0 or > 100)
            return Problem(StatusCodes.Status400BadRequest, "Enter a plan name (up to 100 characters).");
        foreach (var amount in new[] { request.MonthlyExGstCents, request.AnnualExGstCents })
            if (amount is not null && amount is < 100 or > MaxPriceCents)
                return Problem(StatusCodes.Status400BadRequest, "Prices must be at least $1.00 and at most $100,000.");

        var changes = new List<string>();
        var stripeChange = false;
        if (name is not null && name != plan.Name)
        {
            changes.Add($"name \"{plan.Name}\" to \"{name}\"");
            plan.Name = name;
            stripeChange = true;
        }
        if (request.MonthlyExGstCents is { } monthly && monthly != plan.MonthlyExGstCents)
        {
            changes.Add($"monthly {Money(plan.MonthlyExGstCents)} to {Money(monthly)} ex GST");
            plan.MonthlyExGstCents = monthly;
            stripeChange = true;
        }
        if (request.AnnualExGstCents is { } annual && annual != plan.AnnualExGstCents)
        {
            changes.Add($"annual {Money(plan.AnnualExGstCents)} to {Money(annual)} ex GST");
            plan.AnnualExGstCents = annual;
            stripeChange = true;
        }
        if (request.Active is { } active && active != plan.Active)
        {
            changes.Add(active ? "made active" : "made inactive");
            plan.Active = active;
        }

        if (changes.Count == 0) return Results.Ok(ToStaffDto(plan));
        if (stripeChange) plan.NeedsSync = true;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BillingAuditActions.PlanUpdate, plan.Code, AuditStatus.Success,
            "Changed " + string.Join("; ", changes) + (stripeChange ? ". Needs syncing to Stripe." : "."));
        return Results.Ok(ToStaffDto(plan));
    }

    private static async Task<IResult> SyncPlans(ClaimsPrincipal user, PlanSyncService sync, IStripeGateway stripe,
        AuditLog audit, CancellationToken ct)
    {
        if (!stripe.IsConfigured) return NotConnected();
        try
        {
            var result = await sync.RunAsync(ct);
            await audit.WriteStaffAsync(user, BillingAuditActions.PlanSync, "Stripe", AuditStatus.Success,
                string.Join("; ", result.Plans.Select(p => $"{p.Code}: {p.Result}")) + ". " + result.TaxRate);
            return Results.Ok(result);
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteStaffAsync(user, BillingAuditActions.PlanSync, "Stripe", AuditStatus.Failure, e.Message);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }
}
