using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

public sealed record MoneySettingsDto(long ApprovalThresholdCents, int AiCreditCents, int SmsCreditCents,
    IReadOnlyList<int> ReminderDays, string AccountCodeSubscription, string AccountCodeCredits, string AccountCodeOneOff,
    string? Message = null);

public sealed record MoneySettingsRequest(long? ApprovalThresholdCents, int? AiCreditCents, int? SmsCreditCents,
    int[]? ReminderDays, string? AccountCodeSubscription, string? AccountCodeCredits, string? AccountCodeOneOff);

/// <summary>Id is the Stripe invoice id, or "zoho-{n}" for an invoice imported from Zoho (read-only history).</summary>
public sealed record BillingInvoiceDto(string Id, long? RowId, Guid AccountId, string PracticeName, string? Number,
    string Source, string Kind, string KindLabel, string Status, long AmountExGst, long Gst, long TotalIncGst,
    long AmountPaid, long AmountRemaining, DateTime Date, DateTime? DueDate, DateTime? PaidUtc, string? Url,
    long Refunded, long Refundable, long Reducible, bool Disputed);

public sealed record InvoicePageDto(int Page, int PageSize, int Total, IReadOnlyList<BillingInvoiceDto> Items);

public sealed record RefundDto(long Id, Guid AccountId, string PracticeName, string? InvoiceNumber, long AmountCents,
    string Status, string? Reason, DateTime CreatedUtc, string StripeRefundId, long? MoneyRequestId);

public sealed record CreditNoteDto(long Id, Guid AccountId, string PracticeName, string? Number, string? InvoiceNumber,
    long AmountCents, string Mode, string Status, string? Reason, DateTime CreatedUtc, string Source, long? MoneyRequestId);

public sealed record PaymentDto(DateTime Date, Guid AccountId, string PracticeName, string Source, string? InvoiceNumber,
    long AmountCents, string? Method, string? Reference);

public sealed record DisputeDto(long Id, Guid? AccountId, string? PracticeName, string? InvoiceNumber, long AmountCents,
    string Reason, string Status, string StatusLabel, bool Open, DateTime? EvidenceDueUtc, string? Outcome,
    DateTime CreatedUtc, DateTime? ClosedUtc, string StripeUrl);

public sealed record OutstandingRowDto(string Id, long? RowId, Guid AccountId, string PracticeName, string? OrgNumber,
    string Source, string? Number, string Kind, long AmountRemaining, long Total, DateTime DueOn, int DaysOverdue,
    string Bucket, int Attempts, DateTime? NextRetryUtc, DateTime? LastReminderUtc, bool Disputed, string? Url,
    string AccountStatus, string AccountStatusLabel);

public sealed record OutstandingDto(IReadOnlyList<OutstandingRowDto> Items, IReadOnlyDictionary<string, long> BucketCents,
    IReadOnlyDictionary<string, int> BucketCounts, long TotalCents, IReadOnlyList<int> ReminderDays, bool StripeConnected);

public sealed record ReminderDto(long Id, string Kind, int? Step, string? SentTo, string Outcome, string? Error,
    string? SentByName, DateTime SentUtc, string? InvoiceNumber);

public sealed record MoneyRequestDto(long Id, Guid AccountId, string PracticeName, string Kind, string KindLabel,
    string Summary, long AmountCents, long? AmountExGstCents, string? CreditType, long? Credits, decimal? PercentOff,
    int? Months, string? InvoiceId, string? InvoiceNumber, string? CreditNoteMode, string? Description, bool? ChargeNow,
    string Reason, string Status, string StatusLabel, bool NeedsApproval, string RequestedByName, DateTime RequestedUtc,
    string? DecidedByName, DateTime? DecidedUtc, string? RejectReason, string? Outcome, string? Reference, int Attempts,
    DateTime? DoneUtc, bool Mine, bool CanApprove, bool CanCancel, bool CanRetry);

/// <summary>Title repeats the message when it didn't go through, so screens show it like any other error.</summary>
public sealed record MoneyResultDto(bool Ok, bool Pending, string Message, MoneyRequestDto? Request, string? Title = null);

public sealed record AccountMoneyDto(IReadOnlyList<BillingInvoiceDto> Invoices, IReadOnlyList<RefundDto> Refunds,
    IReadOnlyList<CreditNoteDto> CreditNotes, IReadOnlyList<DisputeDto> Disputes, IReadOnlyList<MoneyRequestDto> Requests,
    IReadOnlyList<ReminderDto> Reminders, MoneySettingsDto Settings, int OpenDisputes, long OutstandingCents,
    bool StripeConnected, bool KavaniiConnected, DateTime? LastRefreshedUtc);

public sealed record MoneyOverviewDto(int PendingApprovals, int MyPending, int WaitingForMe, int Failed, int OpenDisputes,
    long OutstandingCents, int OverdueInvoices);

public sealed record RejectRequest(string? Reason);

/// <summary>
/// Money operations (Phase 2): the one billing history, payments and refunds, unpaid invoices and reminders, money
/// requests with a second approver over the limit (D16), disputes and the accounting export. Every action is audited.
/// </summary>
public static class MoneyEndpoints
{
    public const int PageSize = 50;

    public static void MapMoneyEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/billing").WithTags("Billing: money").RequireAuthorization(Policies.BillingView);
        view.MapGet("/money-settings", GetSettings);
        view.MapGet("/money-overview", Overview);
        view.MapGet("/accounts/{id:guid}/money", AccountMoney);
        view.MapPost("/accounts/{id:guid}/refresh-invoices", RefreshInvoices);
        view.MapGet("/invoices", Invoices);
        view.MapGet("/payments", Payments);
        view.MapGet("/refunds", Refunds);
        view.MapGet("/credit-notes", CreditNotes);
        view.MapGet("/disputes", Disputes);
        view.MapGet("/money-requests", Requests);

        app.MapPut("/api/billing/money-settings", PutSettings).WithTags("Billing: money").RequireAuthorization(Policies.Pricing);

        var money = app.MapGroup("/api/billing").WithTags("Billing: money").RequireAuthorization(Perms.Policy(Perms.MoneyEdit));
        money.MapPost("/accounts/{id:guid}/money-requests", Ask);
        money.MapPost("/money-requests/{id:long}/cancel", (long id, ClaimsPrincipal user, MoneyOperations ops, BackOfficeDbContext db, CancellationToken ct) =>
            Respond(ops.CancelAsync(id, user, ct), user, db, ct));

        var approve = app.MapGroup("/api/billing").WithTags("Billing: money").RequireAuthorization(Perms.Policy(Perms.MoneyApprove));
        approve.MapPost("/money-requests/{id:long}/approve", (long id, ClaimsPrincipal user, MoneyOperations ops, BackOfficeDbContext db, CancellationToken ct) =>
            Respond(ops.ApproveAsync(id, user, ct), user, db, ct));
        approve.MapPost("/money-requests/{id:long}/reject", (long id, RejectRequest? body, ClaimsPrincipal user, MoneyOperations ops, BackOfficeDbContext db, CancellationToken ct) =>
            Respond(ops.RejectAsync(id, body?.Reason, user, ct), user, db, ct));

        // Money edit or approve; the service checks which (a request that needed approval needs an approver).
        view.MapPost("/money-requests/{id:long}/retry", (long id, ClaimsPrincipal user, MoneyOperations ops, BackOfficeDbContext db, CancellationToken ct) =>
            Perms.Can(user, Perms.MoneyEdit, Perms.MoneyApprove)
                ? Respond(ops.RetryAsync(id, user, ct), user, db, ct)
                : Task.FromResult(Problem(StatusCodes.Status403Forbidden, "You can't try money requests again.")));

        var outstanding = app.MapGroup("/api/billing").WithTags("Billing: money").RequireAuthorization(Perms.Policy(Perms.OutstandingView));
        outstanding.MapGet("/outstanding", Outstanding);
        outstanding.MapGet("/outstanding.csv", OutstandingCsv);

        var remind = app.MapGroup("/api/billing").WithTags("Billing: money").RequireAuthorization(Perms.Policy(Perms.OutstandingEdit));
        remind.MapPost("/outstanding/{rowId:long}/remind", Remind);
        remind.MapPost("/accounts/{id:guid}/ask-new-card", AskNewCard);
        remind.MapPost("/reminders/run", RunReminders);

        app.MapGet("/api/billing/export/{kind}.csv", Export).WithTags("Billing: money").RequireAuthorization(Perms.Policy(Perms.ExportView));
    }

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    private static IResult NotFound() => Problem(StatusCodes.Status404NotFound, "That billing account wasn't found.");

    private static string Target(BillingAccount a) => $"{a.PracticeName} ({a.PracticeId})";

    // ---------- Settings ----------

    private static MoneySettingsDto ToDto(MoneySettings s, string? message = null) => new(s.ApprovalThresholdCents, s.AiCreditCents,
        s.SmsCreditCents, s.ReminderDays, s.AccountCodeSubscription, s.AccountCodeCredits, s.AccountCodeOneOff, message);

    private static async Task<IResult> GetSettings(BackOfficeDbContext db, CancellationToken ct) =>
        Results.Ok(ToDto(await MoneySettings.ReadAsync(db, ct)));

    private static async Task<IResult> PutSettings(MoneySettingsRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Nothing to change.");
        var before = await MoneySettings.ReadAsync(db, ct);
        var after = before with
        {
            ApprovalThresholdCents = request.ApprovalThresholdCents ?? before.ApprovalThresholdCents,
            AiCreditCents = request.AiCreditCents ?? before.AiCreditCents,
            SmsCreditCents = request.SmsCreditCents ?? before.SmsCreditCents,
            ReminderDays = request.ReminderDays is { } days ? days.Distinct().Order().ToList() : before.ReminderDays,
            AccountCodeSubscription = request.AccountCodeSubscription?.Trim() ?? before.AccountCodeSubscription,
            AccountCodeCredits = request.AccountCodeCredits?.Trim() ?? before.AccountCodeCredits,
            AccountCodeOneOff = request.AccountCodeOneOff?.Trim() ?? before.AccountCodeOneOff,
        };
        if (after.Check() is { } error) return Problem(StatusCodes.Status400BadRequest, error);

        var changes = new List<string>();
        if (after.ApprovalThresholdCents != before.ApprovalThresholdCents)
            changes.Add($"approval limit {MoneyMirror.Money(before.ApprovalThresholdCents)} to {MoneyMirror.Money(after.ApprovalThresholdCents)}");
        if (after.AiCreditCents != before.AiCreditCents) changes.Add($"AI credit value {before.AiCreditCents}c to {after.AiCreditCents}c");
        if (after.SmsCreditCents != before.SmsCreditCents) changes.Add($"SMS credit value {before.SmsCreditCents}c to {after.SmsCreditCents}c");
        if (!after.ReminderDays.SequenceEqual(before.ReminderDays))
            changes.Add($"reminder days {string.Join(", ", before.ReminderDays)} to {(after.ReminderDays.Count == 0 ? "none" : string.Join(", ", after.ReminderDays))}");
        if (after.AccountCodeSubscription != before.AccountCodeSubscription || after.AccountCodeCredits != before.AccountCodeCredits ||
            after.AccountCodeOneOff != before.AccountCodeOneOff)
            changes.Add($"account codes to {after.AccountCodeSubscription} / {after.AccountCodeCredits} / {after.AccountCodeOneOff}");
        if (changes.Count == 0) return Results.Ok(ToDto(after, "No change."));

        await after.SaveAsync(db, clock.GetUtcNow().UtcDateTime, ct);
        await audit.WriteStaffAsync(user, MoneyAuditActions.Settings, "Money settings", AuditStatus.Success,
            "Changed " + string.Join("; ", changes) + ".");
        return Results.Ok(ToDto(after, "Saved."));
    }

    // ---------- Shapes ----------

    private sealed record InvoiceMath(Dictionary<long, long> Refunded, Dictionary<long, long> Credited,
        Dictionary<string, long> Waiting, HashSet<long> Disputed);

    private static async Task<InvoiceMath> MathForAsync(BackOfficeDbContext db, IReadOnlyCollection<BillingInvoice> invoices,
        BillingReminderService reminders, CancellationToken ct)
    {
        var ids = invoices.Select(i => i.Id).ToList();
        var charges = invoices.Where(i => i.ChargeId != null).ToDictionary(i => i.ChargeId!, i => i.Id);
        var intents = invoices.Where(i => i.PaymentIntentId != null).GroupBy(i => i.PaymentIntentId!).ToDictionary(g => g.Key, g => g.First().Id);
        var chargeIds = charges.Keys.ToList();
        var refunds = await db.BillingRefunds.AsNoTracking()
            .Where(r => (r.BillingInvoiceId != null && ids.Contains(r.BillingInvoiceId.Value)) || (r.ChargeId != null && chargeIds.Contains(r.ChargeId)))
            .Where(r => r.Status != "failed" && r.Status != "canceled").ToListAsync(ct);
        var refunded = new Dictionary<long, long>();
        foreach (var r in refunds)
        {
            var id = r.BillingInvoiceId ?? (r.ChargeId is not null && charges.TryGetValue(r.ChargeId, out var c) ? c
                : r.PaymentIntentId is not null && intents.TryGetValue(r.PaymentIntentId, out var p) ? p : (long?)null);
            if (id is { } k) refunded[k] = refunded.GetValueOrDefault(k) + r.AmountCents;
        }
        var credited = (await db.BillingCreditNotes.AsNoTracking()
                .Where(n => n.BillingInvoiceId != null && ids.Contains(n.BillingInvoiceId.Value) && n.Status != "void" && n.Mode == CreditNoteModes.Credit)
                .Select(n => new { n.BillingInvoiceId, n.AmountCents }).ToListAsync(ct))
            .GroupBy(n => n.BillingInvoiceId!.Value).ToDictionary(g => g.Key, g => g.Sum(x => x.AmountCents));
        var stripeIds = invoices.Select(i => i.StripeInvoiceId).ToList();
        var waiting = (await db.MoneyRequests.AsNoTracking()
                .Where(r => r.StripeInvoiceId != null && stripeIds.Contains(r.StripeInvoiceId) &&
                            (r.Status == MoneyRequestStatuses.PendingApproval || r.Status == MoneyRequestStatuses.Approved || r.Status == MoneyRequestStatuses.Failed))
                .Select(r => new { r.StripeInvoiceId, r.AmountCents }).ToListAsync(ct))
            .GroupBy(r => r.StripeInvoiceId!).ToDictionary(g => g.Key, g => g.Sum(x => x.AmountCents));
        return new InvoiceMath(refunded, credited, waiting, await reminders.DisputedInvoiceIdsAsync(ct));
    }

    private static BillingInvoiceDto ToDto(BillingInvoice i, string practice, InvoiceMath m)
    {
        var refunded = m.Refunded.GetValueOrDefault(i.Id);
        var waiting = m.Waiting.GetValueOrDefault(i.StripeInvoiceId);
        var refundable = i.Status == "paid" || i.AmountPaidCents > 0
            ? Math.Max(0, i.AmountPaidCents - refunded - m.Credited.GetValueOrDefault(i.Id) - waiting)
            : 0;
        var reducible = i.Status == "open" ? Math.Max(0, i.AmountRemainingCents - waiting) : 0;
        return new BillingInvoiceDto(i.StripeInvoiceId, i.Id, i.AccountId, practice, i.Number, "stripe", i.Kind,
            InvoiceKinds.Label(i.Kind), i.Status, i.AmountExGstCents, i.GstCents, i.TotalIncGstCents, i.AmountPaidCents,
            i.AmountRemainingCents, i.InvoiceDate, i.DueDate, i.PaidUtc, i.PdfUrl ?? i.HostedUrl, refunded,
            refundable, reducible, m.Disputed.Contains(i.Id));
    }

    private static BillingInvoiceDto ToDto(ImportedInvoice i, string practice) => new("zoho-" + i.Id, null, i.AccountId,
        practice, i.Number, i.Source, InvoiceKinds.Subscription, "Subscription", i.Status, i.TotalIncGstCents - (long)Math.Round(i.TotalIncGstCents / 11m),
        (long)Math.Round(i.TotalIncGstCents / 11m), i.TotalIncGstCents, i.TotalIncGstCents - i.BalanceCents, i.BalanceCents, i.Date,
        null, null, null, 0, 0, 0, false);

    private static RefundDto ToDto(BillingRefund r, string practice, string? invoice) => new(r.Id, r.AccountId, practice, invoice,
        r.AmountCents, r.Status, r.Reason, r.CreatedUtc, r.StripeRefundId, r.MoneyRequestId);

    private static CreditNoteDto ToDto(BillingCreditNote n, string practice, string? invoice) => new(n.Id, n.AccountId, practice,
        n.Number ?? n.StripeCreditNoteId, invoice ?? n.StripeInvoiceId, n.AmountCents, n.Mode, n.Status, n.Reason, n.CreatedUtc,
        "stripe", n.MoneyRequestId);

    public static DisputeDto ToDto(BillingDispute d, string? practice, string? invoice) => new(d.Id, d.AccountId, practice, invoice,
        d.AmountCents, d.Reason, d.Status, DisputeStatuses.Label(d.Status), DisputeStatuses.IsOpen(d.Status), d.EvidenceDueUtc,
        DisputeStatuses.Outcome(d.Status), d.CreatedUtc, d.ClosedUtc,
        $"https://dashboard.stripe.com/disputes/{Uri.EscapeDataString(d.StripeDisputeId)}");

    private static ReminderDto ToDto(BillingReminder r, string? invoice) => new(r.Id, r.Kind, r.Step, r.SentTo, r.Outcome, r.Error,
        r.SentByName, r.SentUtc, invoice);

    public static MoneyRequestDto ToDto(MoneyRequest r, string practice, string? invoiceNumber, ClaimsPrincipal user, DateTime now)
    {
        var me = MoneyOperations.StaffId(user);
        var mine = r.RequestedById == me;
        var stale = r.Status == MoneyRequestStatuses.Approved && (r.LastAttemptUtc ?? r.DecidedUtc ?? r.RequestedUtc) < now - MoneyOperations.StaleAfter;
        var retryable = r.Status == MoneyRequestStatuses.Failed || stale;
        var canRetry = retryable && (r.NeedsApproval ? Perms.Can(user, Perms.MoneyApprove) && !mine : Perms.Can(user, Perms.MoneyEdit, Perms.MoneyApprove));
        return new MoneyRequestDto(r.Id, r.AccountId, practice, r.Kind, MoneyRequestKinds.Label(r.Kind), MoneyOperations.Describe(r),
            r.AmountCents, r.AmountExGstCents, r.CreditType, r.Credits, r.PercentOff, r.Months, r.StripeInvoiceId, invoiceNumber,
            r.CreditNoteMode, r.Description, r.ChargeNow, r.Reason, r.Status, MoneyRequestStatuses.Label(r.Status), r.NeedsApproval,
            r.RequestedByName, r.RequestedUtc, r.DecidedByName, r.DecidedUtc, r.RejectReason, r.Outcome, r.Reference, r.Attempts,
            r.DoneUtc, mine,
            r.Status == MoneyRequestStatuses.PendingApproval && !mine && Perms.Can(user, Perms.MoneyApprove),
            mine && r.Status is MoneyRequestStatuses.PendingApproval or MoneyRequestStatuses.Failed && Perms.Can(user, Perms.MoneyEdit),
            canRetry);
    }

    private static async Task<Dictionary<Guid, string>> NamesAsync(BackOfficeDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        return await db.BillingAccounts.AsNoTracking().Where(a => wanted.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.PracticeName, ct);
    }

    private static async Task<Dictionary<string, string>> NumbersByStripeIdAsync(BackOfficeDbContext db, IEnumerable<string?> ids,
        CancellationToken ct)
    {
        var wanted = ids.OfType<string>().Distinct().ToList();
        return await db.BillingInvoices.AsNoTracking().Where(i => wanted.Contains(i.StripeInvoiceId))
            .ToDictionaryAsync(i => i.StripeInvoiceId, i => i.Number ?? i.StripeInvoiceId, ct);
    }

    private static async Task<Dictionary<long, string>> NumbersByRowAsync(BackOfficeDbContext db, IEnumerable<long?> ids,
        CancellationToken ct)
    {
        var wanted = ids.OfType<long>().Distinct().ToList();
        return await db.BillingInvoices.AsNoTracking().Where(i => wanted.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => i.Number ?? i.StripeInvoiceId, ct);
    }

    private static async Task<IReadOnlyList<MoneyRequestDto>> RequestDtosAsync(BackOfficeDbContext db, List<MoneyRequest> rows,
        ClaimsPrincipal user, TimeProvider clock, CancellationToken ct)
    {
        var names = await NamesAsync(db, rows.Select(r => r.AccountId), ct);
        var numbers = await NumbersByStripeIdAsync(db, rows.Select(r => r.StripeInvoiceId), ct);
        var now = clock.GetUtcNow().UtcDateTime;
        return rows.Select(r => ToDto(r, names.GetValueOrDefault(r.AccountId, "Unknown practice"),
            r.StripeInvoiceId is null ? null : numbers.GetValueOrDefault(r.StripeInvoiceId), user, now)).ToList();
    }

    private static async Task<IResult> Respond(Task<MoneyOutcome> work, ClaimsPrincipal user, BackOfficeDbContext db,
        CancellationToken ct)
    {
        var outcome = await work;
        if (outcome.Request is null) return Problem(outcome.Status, outcome.Message);
        var name = (await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == outcome.Request.AccountId, ct))?.PracticeName ?? "";
        var number = outcome.Request.StripeInvoiceId is null ? null
            : (await db.BillingInvoices.AsNoTracking().FirstOrDefaultAsync(i => i.StripeInvoiceId == outcome.Request.StripeInvoiceId, ct))?.Number;
        var dto = ToDto(outcome.Request, name, number, user, DateTime.UtcNow);
        var body = new MoneyResultDto(outcome.Ok, outcome.Request.Status == MoneyRequestStatuses.PendingApproval, outcome.Message, dto,
            outcome.Ok ? null : outcome.Message);
        return Results.Json(body, statusCode: outcome.Status);
    }

    // ---------- Account ----------

    private static async Task<IResult> AccountMoney(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, IStripeGateway stripe,
        KavaniiServiceClient kavanii, BillingReminderService reminders, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        var invoices = await db.BillingInvoices.AsNoTracking().Where(i => i.AccountId == id).ToListAsync(ct);
        var math = await MathForAsync(db, invoices, reminders, ct);
        var imported = await db.ImportedInvoices.AsNoTracking().Where(i => i.AccountId == id && i.Kind == ImportedDocumentKinds.Invoice).ToListAsync(ct);
        var history = invoices.Select(i => ToDto(i, a.PracticeName, math)).Concat(imported.Select(i => ToDto(i, a.PracticeName)))
            .OrderByDescending(i => i.Date).ToList();
        var byRow = invoices.ToDictionary(i => i.Id, i => i.Number ?? i.StripeInvoiceId);

        var refunds = (await db.BillingRefunds.AsNoTracking().Where(r => r.AccountId == id).ToListAsync(ct))
            .OrderByDescending(r => r.CreatedUtc).Select(r => ToDto(r, a.PracticeName, r.BillingInvoiceId is { } k ? byRow.GetValueOrDefault(k) : null)).ToList();
        var notes = (await db.BillingCreditNotes.AsNoTracking().Where(n => n.AccountId == id).ToListAsync(ct))
            .OrderByDescending(n => n.CreatedUtc).Select(n => ToDto(n, a.PracticeName, n.BillingInvoiceId is { } k ? byRow.GetValueOrDefault(k) : null)).ToList();
        var disputes = (await db.BillingDisputes.AsNoTracking().Where(d => d.AccountId == id).ToListAsync(ct))
            .OrderByDescending(d => d.CreatedUtc).Select(d => ToDto(d, a.PracticeName, d.BillingInvoiceId is { } k ? byRow.GetValueOrDefault(k) : null)).ToList();
        var requests = (await db.MoneyRequests.AsNoTracking().Where(r => r.AccountId == id).ToListAsync(ct))
            .OrderByDescending(r => r.RequestedUtc).ThenByDescending(r => r.Id).Take(100).ToList();
        var sent = (await db.BillingReminders.AsNoTracking().Where(r => r.AccountId == id).ToListAsync(ct))
            .OrderByDescending(r => r.SentUtc).Take(50).Select(r => ToDto(r, r.BillingInvoiceId is { } k ? byRow.GetValueOrDefault(k) : null)).ToList();
        var settings = await MoneySettings.ReadAsync(db, ct);
        var refreshed = invoices.Count == 0 ? (DateTime?)null : invoices.Max(i => i.UpdatedUtc);

        return Results.Ok(new AccountMoneyDto(history, refunds, notes, disputes, await RequestDtosAsync(db, requests, user, clock, ct),
            sent, ToDto(settings), disputes.Count(d => d.Open),
            invoices.Where(i => i.Status == "open").Sum(i => i.AmountRemainingCents) + imported.Where(i => i.Status != "void" && i.Status != "paid").Sum(i => i.BalanceCents),
            stripe.IsConfigured, kavanii.IsConfigured, refreshed));
    }

    private static async Task<IResult> RefreshInvoices(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, IStripeGateway stripe,
        MoneyMirror mirror, AuditLog audit, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (a.StripeCustomerId is null)
            return Problem(StatusCodes.Status409Conflict, "This practice isn't in Stripe yet, so there's nothing to refresh.");
        if (!stripe.IsConfigured) return Problem(StatusCodes.Status503ServiceUnavailable, BillingMessages.NotConnected);
        try
        {
            var count = await mirror.RefreshAccountAsync(a, stripe, ct);
            await audit.WriteStaffAsync(user, MoneyAuditActions.Refresh, Target(a), AuditStatus.Success,
                $"Refreshed {count} invoices from Stripe.");
            return Results.Ok(new { count, message = $"Refreshed {count} invoice{(count == 1 ? "" : "s")} from Stripe." });
        }
        catch (StripeGatewayException e)
        {
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static async Task<IResult> Ask(Guid id, MoneyRequestInput? input, ClaimsPrincipal user, BackOfficeDbContext db,
        MoneyOperations ops, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (input is null) return Problem(StatusCodes.Status400BadRequest, "Fill in the request.");
        try
        {
            return await Respond(ops.CreateAsync(a, input, user, ct), user, db, ct);
        }
        catch (StripeGatewayException e)
        {
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    // ---------- Lists ----------

    private static async Task<IResult> Overview(ClaimsPrincipal user, BackOfficeDbContext db, BillingReminderService reminders,
        TimeProvider clock, CancellationToken ct)
    {
        var me = MoneyOperations.StaffId(user);
        var pending = await db.MoneyRequests.AsNoTracking().Where(r => r.Status == MoneyRequestStatuses.PendingApproval)
            .Select(r => r.RequestedById).ToListAsync(ct);
        var failed = await db.MoneyRequests.CountAsync(r => r.Status == MoneyRequestStatuses.Failed, ct);
        var disputes = await db.BillingDisputes.CountAsync(d => DisputeStatuses.Open.Contains(d.Status), ct);
        var open = await db.BillingInvoices.AsNoTracking().Where(i => i.Status == "open" && i.AmountRemainingCents > 0).ToListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        return Results.Ok(new MoneyOverviewDto(pending.Count, pending.Count(p => p == me),
            Perms.Can(user, Perms.MoneyApprove) ? pending.Count(p => p != me) : 0, failed, disputes,
            open.Sum(i => i.AmountRemainingCents), open.Count(i => BillingReminderService.DaysOverdue(i.DueOn, now) > 0)));
    }

    private static async Task<IResult> Invoices(BackOfficeDbContext db, BillingReminderService reminders, Guid? accountId,
        string? search, string? status, string? kind, string? source, DateTime? from, DateTime? to, int? page, CancellationToken ct)
    {
        var current = Math.Max(1, page ?? 1);
        var stripeQuery = db.BillingInvoices.AsNoTracking().Where(i => i.Status != "draft");
        var zohoQuery = db.ImportedInvoices.AsNoTracking().Where(i => i.Kind == ImportedDocumentKinds.Invoice);
        if (accountId is { } only)
        {
            stripeQuery = stripeQuery.Where(i => i.AccountId == only);
            zohoQuery = zohoQuery.Where(i => i.AccountId == only);
        }
        if (from is { } f)
        {
            stripeQuery = stripeQuery.Where(i => i.InvoiceDate >= f.Date);
            zohoQuery = zohoQuery.Where(i => i.Date >= f.Date);
        }
        if (to is { } t)
        {
            var end = t.Date.AddDays(1);
            stripeQuery = stripeQuery.Where(i => i.InvoiceDate < end);
            zohoQuery = zohoQuery.Where(i => i.Date < end);
        }
        var wantStatus = (status ?? "").Trim().ToLowerInvariant();
        if (wantStatus.Length > 0)
        {
            stripeQuery = stripeQuery.Where(i => i.Status == wantStatus);
            zohoQuery = zohoQuery.Where(i => i.Status == wantStatus);
        }
        var wantKind = (kind ?? "").Trim().ToLowerInvariant();
        if (wantKind.Length > 0) stripeQuery = stripeQuery.Where(i => i.Kind == wantKind);
        var wantSource = (source ?? "").Trim().ToLowerInvariant();

        var stripe = wantSource == "zoho" ? [] : await stripeQuery.ToListAsync(ct);
        var zoho = wantSource == "stripe" || (wantKind.Length > 0 && wantKind != InvoiceKinds.Subscription) ? [] : await zohoQuery.ToListAsync(ct);
        var names = await NamesAsync(db, stripe.Select(i => i.AccountId).Concat(zoho.Select(i => i.AccountId)), ct);
        var term = (search ?? "").Trim();
        bool Matches(string practice, string? number) => term.Length == 0 ||
            practice.Contains(term, StringComparison.OrdinalIgnoreCase) || (number ?? "").Contains(term, StringComparison.OrdinalIgnoreCase);

        var stripeRows = stripe.Where(i => Matches(names.GetValueOrDefault(i.AccountId, ""), i.Number)).ToList();
        var zohoRows = zoho.Where(i => Matches(names.GetValueOrDefault(i.AccountId, ""), i.Number)).ToList();
        var all = stripeRows.Select(i => (i.InvoiceDate, Stripe: (BillingInvoice?)i, Zoho: (ImportedInvoice?)null))
            .Concat(zohoRows.Select(i => (i.Date, Stripe: (BillingInvoice?)null, Zoho: (ImportedInvoice?)i)))
            .OrderByDescending(x => x.Item1).ToList();
        var pageRows = all.Skip((current - 1) * PageSize).Take(PageSize).ToList();
        var math = await MathForAsync(db, pageRows.Where(x => x.Stripe is not null).Select(x => x.Stripe!).ToList(), reminders, ct);
        var items = pageRows.Select(x => x.Stripe is { } s
            ? ToDto(s, names.GetValueOrDefault(s.AccountId, "Unknown practice"), math)
            : ToDto(x.Zoho!, names.GetValueOrDefault(x.Zoho!.AccountId, "Unknown practice"))).ToList();
        return Results.Ok(new InvoicePageDto(current, PageSize, all.Count, items));
    }

    private static async Task<IResult> Payments(BackOfficeDbContext db, DateTime? from, DateTime? to, Guid? accountId, CancellationToken ct)
    {
        var start = from?.Date ?? DateTime.UtcNow.Date.AddDays(-90);
        var end = (to?.Date ?? DateTime.UtcNow.Date).AddDays(1);
        var stripeQuery = db.BillingInvoices.AsNoTracking().Where(i => i.PaidUtc >= start && i.PaidUtc < end && i.AmountPaidCents > 0);
        var zohoQuery = db.ImportedPayments.AsNoTracking().Where(p => p.Date >= start && p.Date < end);
        if (accountId is { } only)
        {
            stripeQuery = stripeQuery.Where(i => i.AccountId == only);
            zohoQuery = zohoQuery.Where(p => p.AccountId == only);
        }
        var stripe = await stripeQuery.ToListAsync(ct);
        var zoho = await zohoQuery.ToListAsync(ct);
        var names = await NamesAsync(db, stripe.Select(i => i.AccountId).Concat(zoho.Select(p => p.AccountId)), ct);
        var items = stripe.Select(i => new PaymentDto(i.PaidUtc!.Value, i.AccountId, names.GetValueOrDefault(i.AccountId, ""), "stripe",
                i.Number ?? i.StripeInvoiceId, i.AmountPaidCents, InvoiceKinds.Label(i.Kind), i.PaymentIntentId ?? i.ChargeId))
            .Concat(zoho.Select(p => new PaymentDto(p.Date, p.AccountId, names.GetValueOrDefault(p.AccountId, ""), "zoho", p.InvoiceNumbers,
                p.AmountCents, p.Mode, p.Number)))
            .OrderByDescending(p => p.Date).Take(500).ToList();
        return Results.Ok(new { items, from = start, to = end.AddDays(-1) });
    }

    private static async Task<IResult> Refunds(BackOfficeDbContext db, DateTime? from, DateTime? to, CancellationToken ct)
    {
        var start = from?.Date ?? DateTime.UtcNow.Date.AddDays(-90);
        var end = (to?.Date ?? DateTime.UtcNow.Date).AddDays(1);
        var rows = await db.BillingRefunds.AsNoTracking().Where(r => r.CreatedUtc >= start && r.CreatedUtc < end).ToListAsync(ct);
        var names = await NamesAsync(db, rows.Select(r => r.AccountId), ct);
        var numbers = await NumbersByRowAsync(db, rows.Select(r => r.BillingInvoiceId), ct);
        return Results.Ok(new
        {
            items = rows.OrderByDescending(r => r.CreatedUtc).Take(500)
                .Select(r => ToDto(r, names.GetValueOrDefault(r.AccountId, ""), r.BillingInvoiceId is { } k ? numbers.GetValueOrDefault(k) : null)).ToList(),
        });
    }

    private static async Task<IResult> CreditNotes(BackOfficeDbContext db, DateTime? from, DateTime? to, CancellationToken ct)
    {
        var start = from?.Date ?? DateTime.UtcNow.Date.AddDays(-90);
        var end = (to?.Date ?? DateTime.UtcNow.Date).AddDays(1);
        var rows = await db.BillingCreditNotes.AsNoTracking().Where(n => n.CreatedUtc >= start && n.CreatedUtc < end).ToListAsync(ct);
        var zoho = await db.ImportedInvoices.AsNoTracking().Where(i => i.Kind == ImportedDocumentKinds.CreditNote && i.Date >= start && i.Date < end).ToListAsync(ct);
        var names = await NamesAsync(db, rows.Select(r => r.AccountId).Concat(zoho.Select(z => z.AccountId)), ct);
        var numbers = await NumbersByRowAsync(db, rows.Select(r => r.BillingInvoiceId), ct);
        var items = rows.Select(n => ToDto(n, names.GetValueOrDefault(n.AccountId, ""), n.BillingInvoiceId is { } k ? numbers.GetValueOrDefault(k) : null))
            .Concat(zoho.Select(z => new CreditNoteDto(-z.Id, z.AccountId, names.GetValueOrDefault(z.AccountId, ""), z.Number, null,
                z.TotalIncGstCents, CreditNoteModes.Credit, z.Status, null, z.Date, "zoho", null)))
            .OrderByDescending(n => n.CreatedUtc).Take(500).ToList();
        return Results.Ok(new { items });
    }

    private static async Task<IResult> Disputes(BackOfficeDbContext db, string? status, CancellationToken ct)
    {
        var rows = await db.BillingDisputes.AsNoTracking().ToListAsync(ct);
        if (status == "open") rows = rows.Where(d => DisputeStatuses.IsOpen(d.Status)).ToList();
        else if (status == "closed") rows = rows.Where(d => !DisputeStatuses.IsOpen(d.Status)).ToList();
        var names = await NamesAsync(db, rows.Where(d => d.AccountId != null).Select(d => d.AccountId!.Value), ct);
        var numbers = await NumbersByRowAsync(db, rows.Select(d => d.BillingInvoiceId), ct);
        var items = rows
            .OrderBy(d => DisputeStatuses.IsOpen(d.Status) ? 0 : 1).ThenBy(d => d.EvidenceDueUtc ?? DateTime.MaxValue).ThenByDescending(d => d.CreatedUtc)
            .Select(d => ToDto(d, d.AccountId is { } a ? names.GetValueOrDefault(a) : null, d.BillingInvoiceId is { } k ? numbers.GetValueOrDefault(k) : null))
            .ToList();
        return Results.Ok(new { items, open = items.Count(d => d.Open), openCents = items.Where(d => d.Open).Sum(d => d.AmountCents) });
    }

    private static async Task<IResult> Requests(ClaimsPrincipal user, BackOfficeDbContext db, TimeProvider clock, string? status,
        bool? mine, Guid? accountId, CancellationToken ct)
    {
        var query = db.MoneyRequests.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status))
        {
            var wanted = status.Trim().ToLowerInvariant();
            if (!MoneyRequestStatuses.All.Contains(wanted))
                return Problem(StatusCodes.Status400BadRequest, "Status must be one of: " + string.Join(", ", MoneyRequestStatuses.All) + ".");
            query = query.Where(r => r.Status == wanted);
        }
        if (mine == true)
        {
            var me = MoneyOperations.StaffId(user);
            query = query.Where(r => r.RequestedById == me);
        }
        if (accountId is { } only) query = query.Where(r => r.AccountId == only);
        var rows = (await query.ToListAsync(ct)).OrderByDescending(r => r.RequestedUtc).ThenByDescending(r => r.Id).Take(200).ToList();
        return Results.Ok(new { items = await RequestDtosAsync(db, rows, user, clock, ct) });
    }

    // ---------- Outstanding ----------

    private static async Task<OutstandingDto> BuildOutstandingAsync(BackOfficeDbContext db, BillingReminderService reminders,
        IStripeGateway stripe, TimeProvider clock, string? bucket, string? search, bool? disputedOnly, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var settings = await MoneySettings.ReadAsync(db, ct);
        var open = await db.BillingInvoices.AsNoTracking().Where(i => i.Status == "open" && i.AmountRemainingCents > 0).ToListAsync(ct);
        var zoho = await db.ImportedInvoices.AsNoTracking()
            .Where(i => i.Kind == ImportedDocumentKinds.Invoice && i.BalanceCents > 0 && i.Status != "void" && i.Status != "paid").ToListAsync(ct);
        var accounts = await db.BillingAccounts.AsNoTracking()
            .Where(a => open.Select(i => i.AccountId).Contains(a.Id) || zoho.Select(z => z.AccountId).Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, ct);
        var disputed = await reminders.DisputedInvoiceIdsAsync(ct);
        var disputedAccounts = (await db.BillingDisputes.AsNoTracking().Where(d => DisputeStatuses.Open.Contains(d.Status) && d.AccountId != null)
            .Select(d => d.AccountId!.Value).ToListAsync(ct)).ToHashSet();

        OutstandingRowDto Row(string id, long? rowId, Guid accountId, string source, string? number, string kind, long remaining, long total,
            DateTime dueOn, int attempts, DateTime? next, DateTime? lastReminder, bool isDisputed, string? url)
        {
            var a = accounts.GetValueOrDefault(accountId);
            var days = BillingReminderService.DaysOverdue(dueOn, now);
            return new OutstandingRowDto(id, rowId, accountId, a?.PracticeName ?? "Unknown practice", a is null ? null : OrgNumbers.Format(a.OrgNumber),
                source, number, kind, remaining, total, dueOn, days, BillingReminderService.Bucket(days), attempts, next, lastReminder,
                isDisputed, url, a?.Status ?? "", BillingStatuses.Label(a?.Status));
        }

        var rows = open.Select(i => Row(i.StripeInvoiceId, i.Id, i.AccountId, "stripe", i.Number, i.Kind, i.AmountRemainingCents,
                i.TotalIncGstCents, i.DueOn, i.AttemptCount, i.NextPaymentAttemptUtc, i.LastReminderUtc, disputed.Contains(i.Id),
                i.HostedUrl ?? i.PdfUrl))
            .Concat(zoho.Select(z => Row("zoho-" + z.Id, null, z.AccountId, "zoho", z.Number, InvoiceKinds.Subscription, z.BalanceCents,
                z.TotalIncGstCents, z.Date, 0, null, null, disputedAccounts.Contains(z.AccountId), null)))
            .ToList();

        var term = (search ?? "").Trim();
        if (term.Length > 0)
            rows = rows.Where(r => r.PracticeName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                   (r.Number ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                   (r.OrgNumber ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        if (disputedOnly == true) rows = rows.Where(r => r.Disputed).ToList();
        var bucketCents = BillingReminderService.Buckets.ToDictionary(b => b, b => rows.Where(r => r.Bucket == b).Sum(r => r.AmountRemaining));
        var bucketCounts = BillingReminderService.Buckets.ToDictionary(b => b, b => rows.Count(r => r.Bucket == b));
        if (!string.IsNullOrWhiteSpace(bucket)) rows = rows.Where(r => r.Bucket == bucket).ToList();
        rows = rows.OrderByDescending(r => r.DaysOverdue).ThenByDescending(r => r.AmountRemaining).ToList();
        return new OutstandingDto(rows, bucketCents, bucketCounts, bucketCents.Values.Sum(), settings.ReminderDays, stripe.IsConfigured);
    }

    private static async Task<IResult> Outstanding(BackOfficeDbContext db, BillingReminderService reminders, IStripeGateway stripe,
        TimeProvider clock, string? bucket, string? search, bool? disputed, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(bucket) && !BillingReminderService.Buckets.Contains(bucket))
            return Problem(StatusCodes.Status400BadRequest, "Choose current, 1-30, 31-60, 61-90 or 90+.");
        return Results.Ok(await BuildOutstandingAsync(db, reminders, stripe, clock, bucket, search, disputed, ct));
    }

    private static async Task<IResult> OutstandingCsv(ClaimsPrincipal user, BackOfficeDbContext db, BillingReminderService reminders,
        IStripeGateway stripe, AuditLog audit, TimeProvider clock, string? bucket, string? search, bool? disputed, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(bucket) && !BillingReminderService.Buckets.Contains(bucket))
            return Problem(StatusCodes.Status400BadRequest, "Choose current, 1-30, 31-60, 61-90 or 90+.");
        var data = await BuildOutstandingAsync(db, reminders, stripe, clock, bucket, search, disputed, ct);
        var csv = AccountingExport.Build(
            ["Practice", "Customer number", "Invoice", "Source", "Kind", "Still owed", "Total", "Due", "Days overdue", "Age",
             "Payment tries", "Next try", "Last reminder", "Disputed", "Account status"],
            data.Items.Select(r => new[]
            {
                r.PracticeName, r.OrgNumber ?? "", r.Number ?? r.Id, r.Source, InvoiceKinds.Label(r.Kind),
                (r.AmountRemaining / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                (r.Total / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), r.DueOn.ToString("yyyy-MM-dd"),
                r.DaysOverdue.ToString(), r.Bucket, r.Attempts.ToString(), r.NextRetryUtc?.ToString("yyyy-MM-dd") ?? "",
                r.LastReminderUtc?.ToString("yyyy-MM-dd") ?? "", r.Disputed ? "yes" : "no", r.AccountStatusLabel,
            }), [5, 6, 8, 10]);
        var now = clock.GetUtcNow().UtcDateTime;
        await audit.WriteStaffAsync(user, MoneyAuditActions.Export, "Unpaid invoices", AuditStatus.Success,
            $"Downloaded the unpaid invoices list ({data.Items.Count} rows{(bucket is null ? "" : $", {bucket} days")}).");
        return Results.File(AccountingExport.Bytes(csv), "text/csv", $"unpaid-invoices-{now:yyyyMMdd}.csv");
    }

    private static async Task<IResult> Remind(long rowId, ClaimsPrincipal user, BackOfficeDbContext db, BillingReminderService reminders,
        AuditLog audit, CancellationToken ct)
    {
        var invoice = await db.BillingInvoices.FirstOrDefaultAsync(i => i.Id == rowId, ct);
        if (invoice is null) return Problem(StatusCodes.Status404NotFound, "That invoice wasn't found.");
        var account = await db.BillingAccounts.FirstAsync(a => a.Id == invoice.AccountId, ct);
        if ((await reminders.DisputedInvoiceIdsAsync(ct)).Contains(invoice.Id))
            return Problem(StatusCodes.Status409Conflict, "This payment is disputed, so no reminder is sent.");
        if (!await reminders.StillOwedAsync(invoice, ct))
            return Problem(StatusCodes.Status409Conflict, invoice.Status switch
            {
                "paid" => "This invoice is paid. No reminder needed.",
                "void" => "This invoice was cancelled (voided). No reminder needed.",
                _ => "Nothing is owed on this invoice now.",
            });
        var result = await reminders.SendReminderAsync(invoice, account, ReminderKinds.Manual, null, null,
            MoneyOperations.StaffId(user), user.FindFirst(StaffClaims.Name)?.Value ?? "Staff", ct);
        await audit.WriteStaffAsync(user, MoneyAuditActions.Reminder, Target(account), result.Ok ? AuditStatus.Success : AuditStatus.Failure,
            $"Reminder for invoice {invoice.Number ?? invoice.StripeInvoiceId} ({MoneyMirror.Money(invoice.AmountRemainingCents)}): {result.Message}");
        return result.Ok ? Results.Ok(new { message = result.Message }) : Problem(StatusCodes.Status502BadGateway, result.Message);
    }

    private static async Task<IResult> AskNewCard(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, BillingReminderService reminders,
        AuditLog audit, CancellationToken ct)
    {
        var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null) return NotFound();
        try
        {
            var result = await reminders.SendNewCardAsync(account, MoneyOperations.StaffId(user), user.FindFirst(StaffClaims.Name)?.Value ?? "Staff", ct);
            await audit.WriteStaffAsync(user, MoneyAuditActions.NewCard, Target(account), result.Ok ? AuditStatus.Success : AuditStatus.Failure,
                result.Message);
            return result.Ok ? Results.Ok(new { message = result.Message }) : Problem(StatusCodes.Status409Conflict, result.Message);
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteStaffAsync(user, MoneyAuditActions.NewCard, Target(account), AuditStatus.Failure, e.Message);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static async Task<IResult> RunReminders(ClaimsPrincipal user, BillingReminderService reminders, AuditLog audit,
        CancellationToken ct)
    {
        var result = await reminders.RunAsync(ct);
        await audit.WriteStaffAsync(user, MoneyAuditActions.Reminder, "Daily reminders", AuditStatus.Success,
            $"Run now: {result.Checked} unpaid invoices checked, {result.Sent} reminders sent, {result.Failed} failed, {result.Skipped} skipped.");
        return Results.Ok(result);
    }

    // ---------- Export ----------

    public static readonly TimeSpan LongestExport = TimeSpan.FromDays(3700);

    private static async Task<IResult> Export(string kind, DateTime? from, DateTime? to, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, CancellationToken ct)
    {
        var name = (kind ?? "").Trim().ToLowerInvariant();
        if (!AccountingExport.Kinds.Contains(name))
            return Problem(StatusCodes.Status404NotFound, "Choose invoices, payments, refunds, credit-notes, xero or transactions.");
        if (from is not { } start || to is not { } end) return Problem(StatusCodes.Status400BadRequest, "Choose the dates to export (from and to).");
        if (end.Date < start.Date) return Problem(StatusCodes.Status400BadRequest, "The end date must be on or after the start date.");
        if (end.Date - start.Date > LongestExport) return Problem(StatusCodes.Status400BadRequest, "Export up to 10 years at a time.");

        var (csv, rows) = await AccountingExport.CreateAsync(db, name, start, end, ct);
        await audit.WriteStaffAsync(user, MoneyAuditActions.Export, $"Accounting export: {name}", AuditStatus.Success,
            $"Downloaded {name} from {start:yyyy-MM-dd} to {end:yyyy-MM-dd} ({rows} rows).");
        return Results.File(AccountingExport.Bytes(csv), "text/csv", $"kavanii-{name}-{start:yyyyMMdd}-{end:yyyyMMdd}.csv");
    }
}
