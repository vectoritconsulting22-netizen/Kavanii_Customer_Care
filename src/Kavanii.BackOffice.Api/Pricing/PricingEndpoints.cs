using System.Security.Claims;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Pricing;

public sealed record PricingPlanDto(string Code, string Name, int IncludedPractitioners, long MonthlyExGstCents,
    long AnnualExGstCents, long ExtraPractitionerCents, int IncludedLocations, int Version,
    bool Active, bool NeedsSync, bool HasStripePrices, int SortOrder,
    string PricingModel = PricingModels.PerPractitioner, string UnitLabel = "practitioner");

public sealed record PricingPlanListDto(IReadOnlyList<PricingPlanDto> Plans, bool StripeConnected);

public sealed record UpdatePricingPlanRequest(string? Name, long? MonthlyExGstCents, long? AnnualExGstCents,
    int? IncludedPractitioners, long? ExtraPractitionerCents, int? IncludedLocations,
    bool? Active, string? PricingModel = null, string? UnitLabel = null);

public sealed record PriceVersionDto(Guid Id, string PlanCode, int Version, long MonthlyExGstCents, long AnnualExGstCents,
    int IncludedPractitioners, long ExtraPractitionerCents, int IncludedLocations,
    bool InStripe, DateTime CreatedUtc, string CreatedBy, bool IsCurrent);

public sealed record PolicyRequest(int? TrialDays, int? GraceDays, bool? CancelAtPeriodEnd, int? IncludedLocations,
    int? TrialAiCredits = null, int? UnusedTrialRetentionDays = null);

public sealed record AddOnDto(Guid Id, string Code, string Name, string Kind, int? Quantity, long PriceExGstCents,
    bool Recurring, bool Active, bool NeedsSync, bool InStripe, DateTime CreatedUtc, DateTime UpdatedUtc);

public sealed record AddOnListDto(IReadOnlyList<AddOnDto> AddOns, bool StripeConnected);

public sealed record AddOnRequest(string? Code, string? Name, string? Kind, int? Quantity, long? PriceExGstCents,
    bool? Recurring, bool? Active);

public sealed record AddOnSyncLine(string Code, string Result);

public static class PricingAuditActions
{
    public const string PlanPrice = "pricing.plan-price";
    public const string Policies = "pricing.policies";
    public const string AddOnCreate = "pricing.addon-create";
    public const string AddOnUpdate = "pricing.addon-update";
    public const string AddOnSync = "pricing.addon-sync";
    public const string PromotionSave = "pricing.promotion-save";
    public const string PromotionSubmit = "pricing.promotion-submit";
    public const string PromotionLive = "pricing.promotion-live";
    public const string PromotionReplace = "pricing.promotion-replace";
    public const string PromotionEnd = "pricing.promotion-end";
    public const string Discount = "pricing.discount";
    public const string FeatureSave = "pricing.feature-save";
    public const string PlanFeatureAdd = "pricing.plan-feature-add";
    public const string PlanFeatureRemove = "pricing.plan-feature-remove";
    public const string PriceMoveCreate = "pricing.price-move-create";
    public const string PriceMoveApprove = "pricing.price-move-approve";
    public const string PriceMoveReject = "pricing.price-move-reject";
    public const string PriceMoveCancel = "pricing.price-move-cancel";
    public const string PriceMoveStart = "pricing.price-move-start";
    public const string PriceMoveCustomer = "pricing.price-move-customer";
    public const string PriceMoveApplied = "pricing.price-move-applied";
    public const string PriceMoveDone = "pricing.price-move-done";
    public const string PriceMoveSettings = "pricing.price-move-settings";
}

/// <summary>
/// Subscription configuration: plan prices and their versions, add-ons and credit packs, policies, promotions and
/// one-off discounts. Everyone with billing view can look; only a Platform Owner changes prices, add-ons, policies and
/// makes promotions live. Billing staff draft promotions and give discounts up to 20%. Every change is audited.
/// </summary>
public static partial class PricingEndpoints
{
    public const long MaxPriceCents = BillingStaffEndpoints.MaxPriceCents;

    public static void MapPricingEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/pricing").WithTags("Pricing").RequireAuthorization(Policies.BillingView);
        view.MapGet("/plans", ListPlans);
        view.MapGet("/plans/{code}/versions", PlanVersions);
        view.MapGet("/versions", AllVersions);
        view.MapGet("/policies", GetPolicies);
        view.MapGet("/addons", ListAddOns);
        view.MapGet("/promotions", ListPromotions);
        view.MapGet("/accounts/{accountId:guid}/discounts", ListDiscounts);

        var owner = app.MapGroup("/api/pricing").WithTags("Pricing").RequireAuthorization(Policies.Pricing);
        owner.MapPut("/plans/{code}", UpdatePlan);
        owner.MapPut("/policies", PutPolicies);
        owner.MapPost("/addons", CreateAddOn);
        owner.MapPut("/addons/{id:guid}", UpdateAddOn);
        owner.MapPost("/addons/sync", SyncAddOns);
        owner.MapPost("/promotions/{id:guid}/approve", ApprovePromotion);
        owner.MapPost("/promotions/{id:guid}/end", EndPromotion);

        MapPhase3(view, owner);

        var billing = app.MapGroup("/api/pricing").WithTags("Pricing").RequireAuthorization(Policies.Billing);
        billing.MapPost("/promotions", CreatePromotion);
        billing.MapPut("/promotions/{id:guid}", UpdatePromotion);
        billing.MapPost("/promotions/{id:guid}/submit", SubmitPromotion);
        billing.MapPost("/accounts/{accountId:guid}/discount", GiveDiscount);
    }

    // ---------- Helpers ----------

    internal static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    internal static IResult NotConnected() => Problem(StatusCodes.Status503ServiceUnavailable, BillingMessages.NotConnected);

    internal static bool IsOwner(ClaimsPrincipal user) => Perms.Can(user, Perms.PricesEdit);

    internal static string StaffName(ClaimsPrincipal user) =>
        Cut(user.FindFirst(StaffClaims.Name)?.Value ?? user.FindFirst(StaffClaims.Email)?.Value ?? "Staff", 200);

    internal static string Money(long cents) => (cents / 100m).ToString("$#,##0.00");

    internal static string Cut(string value, int max) => value.Length <= max ? value : value[..max];

    internal static DateTime? Utc(DateTime? value) => value is not { } v ? null
        : v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : DateTime.SpecifyKind(v, DateTimeKind.Utc);

    [GeneratedRegex("^[A-Z0-9][A-Z0-9_-]{2,29}$")]
    internal static partial Regex CodePattern();

    // ---------- Plans and versions ----------

    private static async Task<IResult> ListPlans(BackOfficeDbContext db, IStripeGateway stripe, TimeProvider clock,
        CancellationToken ct)
    {
        await PricingVersions.EnsureAsync(db, await PricingPolicies.ReadAsync(db, ct), clock.GetUtcNow().UtcDateTime, ct);
        var plans = await db.Plans.AsNoTracking().OrderBy(p => p.SortOrder).ToListAsync(ct);
        var current = await CurrentVersions(db, ct);
        return Results.Ok(new PricingPlanListDto(
            plans.Select(p => ToDto(p, current.GetValueOrDefault(p.Code))).ToList(), stripe.IsConfigured));
    }

    private static async Task<Dictionary<string, PlanPriceVersion>> CurrentVersions(BackOfficeDbContext db,
        CancellationToken ct) =>
        (await db.Set<PlanPriceVersion>().AsNoTracking().Where(v => v.IsCurrent).ToListAsync(ct))
        .GroupBy(v => v.PlanCode)
        .ToDictionary(g => g.Key, g => g.MaxBy(v => v.Version)!);

    private static PricingPlanDto ToDto(Plan p, PlanPriceVersion? v) => new(p.Code, p.Name, p.Practitioners,
        p.MonthlyExGstCents, p.AnnualExGstCents, v?.ExtraPractitionerCents ?? 0, v?.IncludedLocations ?? 1,
        v?.Version ?? 1, p.Active, p.NeedsSync,
        p.StripeMonthlyPriceId is not null && p.StripeAnnualPriceId is not null, p.SortOrder, p.PricingModel, p.UnitLabel);

    private static PriceVersionDto ToDto(PlanPriceVersion v) => new(v.Id, v.PlanCode, v.Version, v.MonthlyExGstCents,
        v.AnnualExGstCents, v.IncludedPractitioners, v.ExtraPractitionerCents, v.IncludedLocations,
        v.StripeMonthlyPriceId is not null && v.StripeAnnualPriceId is not null, v.CreatedUtc, v.CreatedBy, v.IsCurrent);

    private static async Task<IResult> PlanVersions(string code, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        var planCode = code.Trim().ToUpperInvariant();
        if (!await db.Plans.AnyAsync(p => p.Code == planCode, ct))
            return Problem(StatusCodes.Status404NotFound, "That plan wasn't found.");
        await PricingVersions.EnsureAsync(db, await PricingPolicies.ReadAsync(db, ct), clock.GetUtcNow().UtcDateTime, ct);
        var versions = await db.Set<PlanPriceVersion>().AsNoTracking().Where(v => v.PlanCode == planCode)
            .OrderByDescending(v => v.Version).ToListAsync(ct);
        return Results.Ok(versions.Select(ToDto).ToList());
    }

    private static async Task<IResult> AllVersions(BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        await PricingVersions.EnsureAsync(db, await PricingPolicies.ReadAsync(db, ct), clock.GetUtcNow().UtcDateTime, ct);
        var order = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, p => p.SortOrder, ct);
        var versions = await db.Set<PlanPriceVersion>().AsNoTracking().ToListAsync(ct);
        return Results.Ok(versions.OrderBy(v => order.GetValueOrDefault(v.PlanCode, int.MaxValue)).ThenBy(v => v.PlanCode)
            .ThenByDescending(v => v.Version).Select(ToDto).ToList());
    }

    private static async Task<IResult> UpdatePlan(string code, UpdatePricingPlanRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IStripeGateway stripe, AuditLog audit, BillingService billing, TimeProvider clock,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var planCode = code.Trim().ToUpperInvariant();
        var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == planCode, ct);
        if (plan is null) return Problem(StatusCodes.Status404NotFound, "That plan wasn't found.");
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Nothing to change.");

        var name = request.Name?.Trim();
        if (name is not null && name.Length is 0 or > 100)
            return Problem(StatusCodes.Status400BadRequest, "Enter a plan name (up to 100 characters).");
        foreach (var amount in new[] { request.MonthlyExGstCents, request.AnnualExGstCents })
            if (amount is not null && amount is < 100 or > MaxPriceCents)
                return Problem(StatusCodes.Status400BadRequest, "Prices must be at least $1.00 and at most $100,000.");
        if (request.IncludedPractitioners is < 1 or > 500)
            return Problem(StatusCodes.Status400BadRequest, "Included practitioners must be between 1 and 500.");
        if (request.IncludedLocations is < 1 or > 100)
            return Problem(StatusCodes.Status400BadRequest, "Included locations must be between 1 and 100.");
        foreach (var amount in new[] { request.ExtraPractitionerCents })
            if (amount is not null && amount is < 0 or > MaxPriceCents)
                return Problem(StatusCodes.Status400BadRequest, "Extra prices must be $0 or more, up to $100,000.");
        var model = request.PricingModel?.Trim().ToLowerInvariant();
        if (model is not null && !PricingModels.IsKnown(model))
            return Problem(StatusCodes.Status400BadRequest, "Pricing model must be per_practitioner.");
        if (model is not null && !PricingModels.IsSelectable(model))
            return Problem(StatusCodes.Status400BadRequest, "Per resident pricing is coming later. It can't be chosen yet.");
        var unit = request.UnitLabel?.Trim();
        if (unit is not null && unit.Length is 0 or > 30)
            return Problem(StatusCodes.Status400BadRequest, "Enter what one unit is called (up to 30 characters), for example practitioner.");

        var policy = await PricingPolicies.ReadAsync(db, ct);
        await PricingVersions.EnsureAsync(db, policy, now, ct);
        var current = await db.Set<PlanPriceVersion>().Where(v => v.PlanCode == plan.Code && v.IsCurrent)
            .OrderByDescending(v => v.Version).FirstAsync(ct);

        var next = new PlanPriceVersion
        {
            PlanCode = plan.Code,
            MonthlyExGstCents = request.MonthlyExGstCents ?? current.MonthlyExGstCents,
            AnnualExGstCents = request.AnnualExGstCents ?? current.AnnualExGstCents,
            IncludedPractitioners = request.IncludedPractitioners ?? current.IncludedPractitioners,
            ExtraPractitionerCents = request.ExtraPractitionerCents ?? current.ExtraPractitionerCents,
            IncludedLocations = request.IncludedLocations ?? current.IncludedLocations,
        };

        var changes = new List<string>();
        if (next.MonthlyExGstCents != current.MonthlyExGstCents)
            changes.Add($"monthly {Money(current.MonthlyExGstCents)} to {Money(next.MonthlyExGstCents)}");
        if (next.AnnualExGstCents != current.AnnualExGstCents)
            changes.Add($"annual {Money(current.AnnualExGstCents)} to {Money(next.AnnualExGstCents)}");
        if (next.IncludedPractitioners != current.IncludedPractitioners)
            changes.Add($"practitioners {current.IncludedPractitioners} to {next.IncludedPractitioners}");
        if (next.ExtraPractitionerCents != current.ExtraPractitionerCents)
            changes.Add($"extra practitioner {Money(current.ExtraPractitionerCents)} to {Money(next.ExtraPractitionerCents)}");
        if (next.IncludedLocations != current.IncludedLocations)
            changes.Add($"locations {current.IncludedLocations} to {next.IncludedLocations}");
        var newVersion = changes.Count > 0;
        var stripeChange = next.MonthlyExGstCents != plan.MonthlyExGstCents || next.AnnualExGstCents != plan.AnnualExGstCents;

        if (newVersion)
        {
            next.Version = await db.Set<PlanPriceVersion>().Where(v => v.PlanCode == plan.Code).MaxAsync(v => v.Version, ct) + 1;
            next.CreatedUtc = now;
            next.CreatedBy = StaffName(user);
            next.IsCurrent = true;
            current.IsCurrent = false;
            db.Set<PlanPriceVersion>().Add(next);
            plan.MonthlyExGstCents = next.MonthlyExGstCents;
            plan.AnnualExGstCents = next.AnnualExGstCents;
            plan.Practitioners = next.IncludedPractitioners;
        }
        if (name is not null && name != plan.Name)
        {
            changes.Add($"name \"{plan.Name}\" to \"{name}\"");
            plan.Name = name;
            stripeChange = true;
        }
        if (request.Active is { } active && active != plan.Active)
        {
            changes.Add(active ? "made active" : "made inactive");
            plan.Active = active;
        }
        if (model is not null && model != plan.PricingModel)
        {
            changes.Add($"pricing model {PricingModels.Label(plan.PricingModel).ToLowerInvariant()} to {PricingModels.Label(model).ToLowerInvariant()}");
            plan.PricingModel = model;
        }
        if (unit is not null && unit != plan.UnitLabel)
        {
            changes.Add($"unit \"{plan.UnitLabel}\" to \"{unit}\"");
            plan.UnitLabel = unit;
        }

        if (changes.Count == 0)
            return Results.Ok(ToDto(plan, current));
        if (stripeChange) plan.NeedsSync = true;
        await db.SaveChangesAsync(ct);

        await audit.WriteStaffAsync(user, PricingAuditActions.PlanPrice, plan.Code, AuditStatus.Success,
            "Changed " + string.Join("; ", changes) + " (ex GST)." +
            (newVersion ? $" New price version v{next.Version}; existing customers keep theirs until moved." : "") +
            (stripeChange ? " Needs syncing to Stripe." : ""));
        return Results.Ok(ToDto(plan, newVersion ? next : current));
    }

    // ---------- Policies ----------

    private static async Task<IResult> GetPolicies(BackOfficeDbContext db, CancellationToken ct) =>
        Results.Ok(await PricingPolicies.ReadAsync(db, ct));

    private static async Task<IResult> PutPolicies(PolicyRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        SubscriptionPolicyService policy, CancellationToken ct)
    {
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Nothing to change.");
        // Trial, grace, trial credits and retention are Kavanii's too: the contract 7.3 ranges apply.
        var error = SubscriptionPolicyService.Check(request.TrialDays, request.GraceDays, request.TrialAiCredits,
            request.UnusedTrialRetentionDays);
        if (error is not null) return Problem(StatusCodes.Status400BadRequest, error);
        if (request.IncludedLocations is < 1 or > 100)
            return Problem(StatusCodes.Status400BadRequest, "Included locations must be between 1 and 100.");

        var before = await PricingPolicies.ReadAsync(db, ct);
        var after = new PricingPolicyValues(
            request.TrialDays ?? before.TrialDays,
            request.GraceDays ?? before.GraceDays,
            request.CancelAtPeriodEnd ?? before.CancelAtPeriodEnd,
            request.IncludedLocations ?? before.IncludedLocations,
            request.TrialAiCredits ?? before.TrialAiCredits,
            request.UnusedTrialRetentionDays ?? before.UnusedTrialRetentionDays);
        var result = await policy.SaveAsync(user, PricingAuditActions.Policies, before, after, ct);
        return Results.Ok(result.Values);
    }

    // ---------- Add-ons and credit packs ----------

    private static AddOnDto ToDto(PricingAddOn a) => new(a.Id, a.Code, a.Name, a.Kind, a.Quantity, a.PriceExGstCents,
        a.Recurring, a.Active, a.NeedsSync, a.StripePriceId is not null, a.CreatedUtc, a.UpdatedUtc);

    private static async Task<IResult> ListAddOns(BackOfficeDbContext db, IStripeGateway stripe, CancellationToken ct)
    {
        var rows = await db.Set<PricingAddOn>().AsNoTracking().ToListAsync(ct);
        return Results.Ok(new AddOnListDto(rows.OrderByDescending(a => a.Active).ThenBy(a => a.Kind).ThenBy(a => a.Code)
            .Select(ToDto).ToList(), stripe.IsConfigured));
    }

    private static string? ValidateAddOn(string name, string kind, int? quantity, long price)
    {
        if (name.Length is 0 or > 100) return "Enter a name (up to 100 characters).";
        if (!AddOnKinds.All.Contains(kind))
            return "Kind must be ai-credits, sms-credits, phone-usage or premium-module.";
        if (kind is AddOnKinds.AiCredits or AddOnKinds.SmsCredits && quantity is null)
            return "Enter how many credits are in the pack.";
        if (quantity is < 1 or > 10_000_000) return "The number of credits must be between 1 and 10,000,000.";
        if (price is < 1 or > MaxPriceCents) return "The price must be more than $0, up to $100,000.";
        return null;
    }

    private static async Task<IResult> CreateAddOn(AddOnRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Fill in the add-on.");
        var code = (request.Code ?? "").Trim().ToUpperInvariant();
        if (!CodePattern().IsMatch(code))
            return Problem(StatusCodes.Status400BadRequest, "Codes are 3 to 30 letters, numbers, dashes or underscores.");
        var name = (request.Name ?? "").Trim();
        var kind = (request.Kind ?? "").Trim().ToLowerInvariant();
        var price = request.PriceExGstCents ?? 0;
        if (ValidateAddOn(name, kind, request.Quantity, price) is { } error)
            return Problem(StatusCodes.Status400BadRequest, error);
        if (await db.Set<PricingAddOn>().AnyAsync(a => a.Code == code, ct))
            return Problem(StatusCodes.Status409Conflict, $"There's already an add-on with the code {code}.");

        var now = clock.GetUtcNow().UtcDateTime;
        var addOn = new PricingAddOn
        {
            Code = code, Name = name, Kind = kind, Quantity = request.Quantity, PriceExGstCents = price,
            Recurring = request.Recurring ?? false, Active = request.Active ?? true, NeedsSync = true,
            CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<PricingAddOn>().Add(addOn);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.AddOnCreate, code, AuditStatus.Success,
            $"Added {name} ({kind}{(addOn.Quantity is { } q ? $", {q} credits" : "")}), {Money(price)} ex GST" +
            (addOn.Recurring ? " a month." : " one-off."));
        return Results.Ok(ToDto(addOn));
    }

    private static async Task<IResult> UpdateAddOn(Guid id, AddOnRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var addOn = await db.Set<PricingAddOn>().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (addOn is null) return Problem(StatusCodes.Status404NotFound, "That add-on wasn't found.");
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Nothing to change.");
        if (request.Code is { } c && c.Trim().ToUpperInvariant() != addOn.Code)
            return Problem(StatusCodes.Status400BadRequest, "An add-on's code can't be changed. Add a new one instead.");

        var name = request.Name?.Trim() ?? addOn.Name;
        var kind = request.Kind?.Trim().ToLowerInvariant() ?? addOn.Kind;
        var quantity = request.Quantity ?? addOn.Quantity;
        if (kind == AddOnKinds.PremiumModule && request.Kind is not null && request.Quantity is null) quantity = null;
        var price = request.PriceExGstCents ?? addOn.PriceExGstCents;
        var recurring = request.Recurring ?? addOn.Recurring;
        if (ValidateAddOn(name, kind, quantity, price) is { } error)
            return Problem(StatusCodes.Status400BadRequest, error);

        var changes = new List<string>();
        var stripeChange = false;
        if (name != addOn.Name) { changes.Add($"name to \"{name}\""); stripeChange = true; }
        if (kind != addOn.Kind) changes.Add($"kind to {kind}");
        if (quantity != addOn.Quantity) changes.Add($"credits to {quantity?.ToString() ?? "none"}");
        if (price != addOn.PriceExGstCents) { changes.Add($"price {Money(addOn.PriceExGstCents)} to {Money(price)} ex GST"); stripeChange = true; }
        if (recurring != addOn.Recurring) { changes.Add(recurring ? "now monthly" : "now one-off"); stripeChange = true; }
        if (request.Active is { } active && active != addOn.Active)
        {
            changes.Add(active ? "made active" : "made inactive");
            addOn.Active = active;
            stripeChange = true;
        }
        if (changes.Count == 0) return Results.Ok(ToDto(addOn));

        addOn.Name = name;
        addOn.Kind = kind;
        addOn.Quantity = quantity;
        addOn.PriceExGstCents = price;
        addOn.Recurring = recurring;
        if (stripeChange) addOn.NeedsSync = true;
        addOn.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.AddOnUpdate, addOn.Code, AuditStatus.Success,
            "Changed " + string.Join("; ", changes) + (stripeChange ? ". Needs syncing to Stripe." : "."));
        return Results.Ok(ToDto(addOn));
    }

    private static async Task<IResult> SyncAddOns(ClaimsPrincipal user, BackOfficeDbContext db, IStripeGateway stripe,
        AuditLog audit, CancellationToken ct)
    {
        if (!stripe.IsConfigured) return NotConnected();
        var lines = new List<AddOnSyncLine>();
        try
        {
            foreach (var a in await db.Set<PricingAddOn>().Where(x => x.NeedsSync).OrderBy(x => x.Code).ToListAsync(ct))
            {
                var changes = new List<string>();
                if (!a.Active)
                {
                    if (a.StripePriceId is not null)
                    {
                        await stripe.ArchivePriceAsync(a.StripePriceId, ct);
                        a.StripePriceId = null;
                        a.StripePriceCents = null;
                        a.StripeRecurring = null;
                        changes.Add("Stripe price archived");
                    }
                    else changes.Add("inactive, nothing to do");
                }
                else
                {
                    var hadProduct = a.StripeProductId is not null;
                    a.StripeProductId = await stripe.UpsertAddOnProductAsync(a.StripeProductId, a.Code, a.Name, ct);
                    changes.Add(hadProduct ? "product updated" : "product created");
                    if (a.StripePriceId is null || a.StripePriceCents != a.PriceExGstCents || a.StripeRecurring != a.Recurring)
                    {
                        var old = a.StripePriceId;
                        a.StripePriceId = await stripe.CreateAddOnPriceAsync(a.StripeProductId, a.Code, a.PriceExGstCents,
                            a.Recurring, ct);
                        a.StripePriceCents = a.PriceExGstCents;
                        a.StripeRecurring = a.Recurring;
                        if (old is not null) await stripe.ArchivePriceAsync(old, ct);
                        changes.Add(old is null ? "price created" : "new price (old one archived)");
                    }
                }
                a.NeedsSync = false;
                await db.SaveChangesAsync(ct);
                lines.Add(new AddOnSyncLine(a.Code, string.Join(", ", changes)));
            }
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteStaffAsync(user, PricingAuditActions.AddOnSync, "Stripe", AuditStatus.Failure, e.Message);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }

        await audit.WriteStaffAsync(user, PricingAuditActions.AddOnSync, "Stripe", AuditStatus.Success,
            lines.Count == 0 ? "Nothing needed syncing." : string.Join("; ", lines.Select(l => $"{l.Code}: {l.Result}")));
        return Results.Ok(lines);
    }
}
