using System.Net.Mail;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Pricing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

public sealed record SubscriptionChangeDto(long Id, string Field, string? OldValue, string? NewValue, string? OldLabel,
    string? NewLabel, string ChangedBy, string ChangedByName, string? Reason, DateTime ChangedUtc);

public sealed record BillingDetailsRequest(string? Abn, string? BillingAddress, string? BillingEmail);

public sealed record TrialCreditRequest(int? Credits, string? Reason, Guid? RequestId);

public sealed record TrialCreditDto(long Id, int Credits, string Reason, string Reference, string Outcome, int? Balance,
    string? StaffName, DateTime CreatedUtc);

public sealed record TrialCreditResultDto(bool Ok, string Message, TrialCreditDto Grant);

public sealed record SubscriptionPolicyRequest(int? TrialDays, int? GraceDays, int? TrialAiCredits, int? UnusedTrialRetentionDays);

public sealed record SubscriptionPolicyDto(int TrialDays, int GraceDays, int TrialAiCredits, int UnusedTrialRetentionDays,
    bool PushPending, DateTime? LastSentUtc, string? LastError, bool KavaniiConnected, string? Message = null);

public sealed record MismatchDto(long Id, Guid AccountId, string PracticeName, string Field, string FieldLabel,
    string? BackOfficeValue, string? StripeValue, DateTime FoundUtc, DateTime LastSeenUtc, DateTime? ResolvedUtc,
    string? ResolvedBy, string? ResolutionNote);

public sealed record MismatchListDto(IReadOnlyList<MismatchDto> Open, IReadOnlyList<MismatchDto> RecentlyResolved,
    DateTime? LastRunUtc, bool StripeConnected);

public sealed record ResolveMismatchRequest(string? Note);

/// <summary>
/// Subscription lifecycle screens (contract 7): status history, billing details, trial credits, the subscription policy
/// and the Stripe check. Billing and Admin act; Support can look. The policy is Admin only. Every action is audited.
/// </summary>
public static class LifecycleStaffEndpoints
{
    public const int MaxAddress = 500;
    public const int MaxEmail = 254;
    public const int MaxNote = 500;

    public static void MapLifecycleStaffEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/billing").WithTags("Billing").RequireAuthorization(Policies.BillingView);
        view.MapGet("/statuses", () => Results.Ok(BillingStatuses.All.Select(s => new { status = s, label = BillingStatuses.Label(s) })));
        view.MapGet("/accounts/{id:guid}/history", History);
        view.MapGet("/accounts/{id:guid}/trial-credits", TrialCredits);
        view.MapGet("/policy", GetPolicy);
        view.MapGet("/reconciliation", Mismatches);

        var act = app.MapGroup("/api/billing").WithTags("Billing").RequireAuthorization(Policies.Billing);
        act.MapPut("/accounts/{id:guid}/billing-details", SaveBillingDetails);
        act.MapPost("/accounts/{id:guid}/trial-credits", AddTrialCredits);
        act.MapPost("/reconciliation/run", RunReconciliation);
        act.MapPost("/reconciliation/{id:long}/resolve", ResolveMismatch);
        act.MapPost("/lifecycle/run", RunLifecycle);

        var admin = app.MapGroup("/api/billing").WithTags("Billing").RequireAuthorization(Policies.Admin);
        admin.MapPut("/policy", PutPolicy);
        admin.MapPost("/policy/push", PushPolicy);
    }

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    private static IResult NotFound() => Problem(StatusCodes.Status404NotFound, "That billing account wasn't found.");

    private static string Target(BillingAccount a) => $"{a.PracticeName} ({a.PracticeId})";

    // ---------- History ----------

    private static async Task<IResult> History(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        if (!await db.BillingAccounts.AnyAsync(a => a.Id == id, ct)) return NotFound();
        var rows = (await db.SubscriptionChanges.AsNoTracking().Where(c => c.AccountId == id).ToListAsync(ct))
            .OrderByDescending(c => c.ChangedUtc).ThenByDescending(c => c.Id).Take(200).ToList();
        return Results.Ok(new { items = rows.Select(ToDto).ToList() });
    }

    public static SubscriptionChangeDto ToDto(SubscriptionChange c) => new(c.Id, c.Field, c.OldValue, c.NewValue,
        c.Field == SubscriptionChangeFields.Status && c.OldValue is not null ? BillingStatuses.Label(c.OldValue) : c.OldValue,
        c.Field == SubscriptionChangeFields.Status && c.NewValue is not null ? BillingStatuses.Label(c.NewValue) : c.NewValue,
        c.ChangedBy, c.ChangedByName ?? c.ChangedBy switch
        {
            SubscriptionChangeActors.Stripe => "Stripe",
            SubscriptionChangeActors.Job => "Status check",
            SubscriptionChangeActors.Kavanii => "Kavanii",
            SubscriptionChangeActors.System => "Back Office",
            _ => "Staff member",
        }, c.Reason, c.ChangedUtc);

    // ---------- Billing details ----------

    private static async Task<IResult> SaveBillingDetails(Guid id, BillingDetailsRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IStripeGateway stripe, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Nothing to change.");

        var (abn, address, email, error) = CheckBillingDetails(request);
        if (error is not null) return Problem(StatusCodes.Status400BadRequest, error);

        var changes = new List<string>();
        if (abn != a.Abn) changes.Add($"ABN {(a.Abn ?? "none")} to {(abn ?? "none")}");
        if (address != a.BillingAddress) changes.Add("billing address");
        if (email != a.BillingEmail) changes.Add($"billing email {(a.BillingEmail ?? "none")} to {(email ?? "none")}");
        if (changes.Count > 0)
        {
            a.Abn = abn;
            a.BillingAddress = address;
            a.BillingEmail = email;
            a.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, BillingAuditActions.BillingDetails, Target(a), AuditStatus.Success,
                "Changed " + string.Join("; ", changes) + ".");
        }
        return Results.Ok(await BillingStaffEndpoints.DetailFor(a, db, stripe, clock, ct));
    }

    /// <summary>
    /// Cleans and checks billing details. Blank clears a value. The ABN must pass the ATO check; it's kept as 11 digits.
    /// </summary>
    public static (string? Abn, string? Address, string? Email, string? Error) CheckBillingDetails(BillingDetailsRequest r)
    {
        string? abn = null;
        if (!string.IsNullOrWhiteSpace(r.Abn))
        {
            abn = ZohoMove.Abn(r.Abn);
            if (abn is null) return (null, null, null, "That ABN isn't valid. Check the 11 digits.");
        }

        var address = string.IsNullOrWhiteSpace(r.BillingAddress)
            ? null
            : string.Join("\n", r.BillingAddress.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        if (address is { Length: > MaxAddress }) return (null, null, null, $"Keep the address to {MaxAddress} characters.");

        var email = string.IsNullOrWhiteSpace(r.BillingEmail) ? null : r.BillingEmail.Trim();
        if (email is not null && (email.Length > MaxEmail || !IsEmail(email)))
            return (null, null, null, "That billing email doesn't look right.");
        return (abn, address, email, null);
    }

    private static bool IsEmail(string value)
    {
        if (value.Contains(' ') || value.Count(c => c == '@') != 1) return false;
        try
        {
            var parsed = new MailAddress(value);
            return parsed.Address == value && parsed.Host.Contains('.');
        }
        catch (FormatException)
        {
            return false;
        }
    }

    // ---------- Trial credits ----------

    private static async Task<IResult> TrialCredits(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        if (!await db.BillingAccounts.AnyAsync(a => a.Id == id, ct)) return NotFound();
        var rows = (await db.TrialCreditGrants.AsNoTracking().Where(g => g.AccountId == id).ToListAsync(ct))
            .OrderByDescending(g => g.CreatedUtc).ThenByDescending(g => g.Id).Take(100).ToList();
        return Results.Ok(new { items = rows.Select(ToDto).ToList() });
    }

    private static TrialCreditDto ToDto(TrialCreditGrant g) =>
        new(g.Id, g.Credits, g.Reason, g.Reference, g.Outcome, g.Balance, g.StaffName, g.CreatedUtc);

    private static async Task<IResult> AddTrialCredits(Guid id, TrialCreditRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, TrialCreditService credits, Kavanii.KavaniiServiceClient kavanii, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (request?.Credits is not { } amount || amount is < TrialCreditService.MinCredits or > TrialCreditService.MaxCredits)
            return Problem(StatusCodes.Status400BadRequest,
                $"Add between {TrialCreditService.MinCredits} and {TrialCreditService.MaxCredits:N0} credits.");
        var reason = (request.Reason ?? "").Trim();
        if (reason.Length == 0) return Problem(StatusCodes.Status400BadRequest, "Give a reason for the credits.");
        if (reason.Length > TrialCreditService.MaxReason)
            return Problem(StatusCodes.Status400BadRequest, $"Keep the reason to {TrialCreditService.MaxReason} characters.");
        if (!kavanii.IsConfigured)
            return Problem(StatusCodes.Status503ServiceUnavailable, "The Kavanii connection isn't set up on this server.");

        try
        {
            var outcome = await credits.GrantAsync(a, amount, reason, request.RequestId, user, ct);
            if (outcome.Grant.Outcome == TrialCreditOutcomes.NotOnTrial)
                return Problem(StatusCodes.Status409Conflict, outcome.Message);
            if (!outcome.Ok) return Problem(StatusCodes.Status502BadGateway, outcome.Message);
            return Results.Ok(new TrialCreditResultDto(true, outcome.Message, ToDto(outcome.Grant)));
        }
        catch (ArgumentException e)
        {
            return Problem(StatusCodes.Status400BadRequest, e.Message);
        }
    }

    // ---------- Policy ----------

    private static async Task<SubscriptionPolicyDto> PolicyDto(BackOfficeDbContext db, SubscriptionPolicyService policy,
        Kavanii.KavaniiServiceClient kavanii, string? message, CancellationToken ct)
    {
        var v = await PricingPolicies.ReadAsync(db, ct);
        var state = await policy.StateAsync(ct);
        return new SubscriptionPolicyDto(v.TrialDays, v.GraceDays, v.TrialAiCredits, v.UnusedTrialRetentionDays,
            state.Pending, state.LastSentUtc, state.LastError, kavanii.IsConfigured, message);
    }

    private static async Task<IResult> GetPolicy(BackOfficeDbContext db, SubscriptionPolicyService policy,
        Kavanii.KavaniiServiceClient kavanii, CancellationToken ct) =>
        Results.Ok(await PolicyDto(db, policy, kavanii, null, ct));

    private static async Task<IResult> PutPolicy(SubscriptionPolicyRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, SubscriptionPolicyService policy, Kavanii.KavaniiServiceClient kavanii, CancellationToken ct)
    {
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Nothing to change.");
        var error = SubscriptionPolicyService.Check(request.TrialDays, request.GraceDays, request.TrialAiCredits,
            request.UnusedTrialRetentionDays);
        if (error is not null) return Problem(StatusCodes.Status400BadRequest, error);

        var before = await PricingPolicies.ReadAsync(db, ct);
        var after = before with
        {
            TrialDays = request.TrialDays ?? before.TrialDays,
            GraceDays = request.GraceDays ?? before.GraceDays,
            TrialAiCredits = request.TrialAiCredits ?? before.TrialAiCredits,
            UnusedTrialRetentionDays = request.UnusedTrialRetentionDays ?? before.UnusedTrialRetentionDays,
        };
        var result = await policy.SaveAsync(user, BillingAuditActions.Policy, before, after, ct);
        return Results.Ok(await PolicyDto(db, policy, kavanii, result.Changed ? result.PushMessage ?? "Saved." : "No change.", ct));
    }

    private static async Task<IResult> PushPolicy(ClaimsPrincipal user, BackOfficeDbContext db, SubscriptionPolicyService policy,
        Kavanii.KavaniiServiceClient kavanii, AuditLog audit, CancellationToken ct)
    {
        if (!kavanii.IsConfigured)
            return Problem(StatusCodes.Status503ServiceUnavailable, "The Kavanii connection isn't set up on this server.");
        var (sent, error) = await policy.PushAsync(ct);
        await audit.WriteStaffAsync(user, BillingAuditActions.PolicyPush, "PUT /service/v1/settings/subscription",
            sent ? AuditStatus.Success : AuditStatus.Failure, sent ? "Sent the subscription policy to Kavanii." : error);
        if (!sent) return Problem(StatusCodes.Status502BadGateway, $"Kavanii didn't take it: {error}");
        return Results.Ok(await PolicyDto(db, policy, kavanii, "Sent to Kavanii.", ct));
    }

    // ---------- Stripe check ----------

    public static string FieldLabel(string field) => field switch
    {
        StripeMismatchFields.Status => "Status",
        StripeMismatchFields.Plan => "Plan",
        StripeMismatchFields.PeriodEnd => "Paid until",
        StripeMismatchFields.Subscription => "Subscription",
        _ => field,
    };

    private static async Task<IResult> Mismatches(BackOfficeDbContext db, IStripeGateway stripe, TimeProvider clock,
        Guid? accountId, CancellationToken ct)
    {
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-30);
        var query = db.StripeMismatches.AsNoTracking();
        if (accountId is { } only) query = query.Where(m => m.AccountId == only);
        var rows = await query.Where(m => m.ResolvedUtc == null || m.ResolvedUtc >= since).ToListAsync(ct);
        var ids = rows.Select(r => r.AccountId).Distinct().ToList();
        var names = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.PracticeName, ct);
        MismatchDto Dto(StripeMismatch m) => new(m.Id, m.AccountId, names.GetValueOrDefault(m.AccountId, "Unknown"), m.Field,
            FieldLabel(m.Field), m.BackOfficeValue, m.StripeValue, m.FoundUtc, m.LastSeenUtc, m.ResolvedUtc, m.ResolvedBy,
            m.ResolutionNote);
        var lastRun = (await db.BillingSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == StripeReconciliation.LastRunKey, ct))?.Value;
        DateTime? last = DateTime.TryParse(lastRun, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal, out var d) ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : null;
        return Results.Ok(new MismatchListDto(
            rows.Where(m => m.ResolvedUtc == null).OrderBy(m => names.GetValueOrDefault(m.AccountId)).ThenBy(m => m.Field).Select(Dto).ToList(),
            rows.Where(m => m.ResolvedUtc != null).OrderByDescending(m => m.ResolvedUtc).Take(50).Select(Dto).ToList(),
            last, stripe.IsConfigured));
    }

    private static async Task<IResult> RunReconciliation(ClaimsPrincipal user, StripeReconciliation reconciliation,
        IStripeGateway stripe, AuditLog audit, CancellationToken ct)
    {
        if (!stripe.IsConfigured) return Problem(StatusCodes.Status503ServiceUnavailable, BillingMessages.NotConnected);
        try
        {
            var result = await reconciliation.RunAsync(ct);
            await audit.WriteStaffAsync(user, BillingAuditActions.Reconcile, "Stripe", AuditStatus.Success,
                $"Check now: {result.Checked} accounts, {result.Mismatches} differences ({result.New} new, {result.Closed} cleared, {result.Failed} not read).");
            return Results.Ok(result);
        }
        catch (StripeGatewayException e)
        {
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static async Task<IResult> ResolveMismatch(long id, ResolveMismatchRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var m = await db.StripeMismatches.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return Problem(StatusCodes.Status404NotFound, "That difference wasn't found.");
        if (m.ResolvedUtc is not null) return Problem(StatusCodes.Status409Conflict, "That difference is already closed.");
        var note = (request?.Note ?? "").Trim();
        if (note.Length == 0) return Problem(StatusCodes.Status400BadRequest, "Say what you found or did.");
        if (note.Length > MaxNote) return Problem(StatusCodes.Status400BadRequest, $"Keep the note to {MaxNote} characters.");

        m.ResolvedUtc = clock.GetUtcNow().UtcDateTime;
        m.ResolvedBy = user.FindFirst(StaffClaims.Name)?.Value ?? "Staff";
        m.ResolutionNote = note;
        await db.SaveChangesAsync(ct);
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == m.AccountId, ct);
        await audit.WriteStaffAsync(user, BillingAuditActions.MismatchResolve, account is null ? m.AccountId.ToString() : Target(account),
            AuditStatus.Success, $"Marked the {FieldLabel(m.Field).ToLowerInvariant()} difference as reviewed: {note}");
        return Results.Ok(new { id = m.Id, resolvedUtc = m.ResolvedUtc });
    }

    private static async Task<IResult> RunLifecycle(ClaimsPrincipal user, SubscriptionLifecycleJob job, AuditLog audit,
        CancellationToken ct)
    {
        var result = await job.RunAsync(ct);
        await audit.WriteStaffAsync(user, BillingAuditActions.Lifecycle, "Billing accounts", AuditStatus.Success,
            $"Status check now: {result.Checked} accounts checked, {result.Changes.Count} changed.");
        return Results.Ok(result);
    }
}
