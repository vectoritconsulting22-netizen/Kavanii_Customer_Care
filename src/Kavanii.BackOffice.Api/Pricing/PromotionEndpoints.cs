using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Pricing;

public sealed record PromotionDto(Guid Id, string Code, string Kind, decimal Value, string AppliesTo,
    IReadOnlyList<string> AppliesToCodes, string Audience, string Duration, int? DurationMonths, DateTime? StartsUtc,
    DateTime? EndsUtc, int? MaxRedemptions, bool OnePerCustomer, string Status, bool InStripe, string CreatedBy,
    string? ApprovedBy, Guid? ReplacesId, int Redemptions, DateTime CreatedUtc, DateTime UpdatedUtc);

/// <summary>
/// Action: "draft" (save as draft), "submit" (send for approval) or "live" (Platform Owner only). Value is percent off,
/// cents off, free months or free credits depending on Kind. PlanCodes is for AppliesTo = plans; AddOnCode for add-on.
/// </summary>
public sealed record PromotionRequest(string? Code, string? Kind, decimal? Value, string? AppliesTo, string[]? PlanCodes,
    string? AddOnCode, string? Audience, string? Duration, int? DurationMonths, DateTime? StartsUtc, DateTime? EndsUtc,
    int? MaxRedemptions, bool? OnePerCustomer, string? Action);

public sealed record DiscountRequest(decimal? PercentOff, int? Months, string? Reason);

public sealed record CustomerDiscountDto(Guid Id, decimal PercentOff, int Months, string Reason,
    bool AppliedToSubscription, string CreatedBy, DateTime CreatedUtc);

public sealed record DiscountResultDto(CustomerDiscountDto Discount, string Message);

public static partial class PricingEndpoints
{
    /// <summary>Billing staff may give up to this much off without a Platform Owner.</summary>
    public const decimal BillingDiscountLimit = 20m;

    public const string OwnerOnlyLive = "Only a Platform Owner can make a promotion live. Send it for approval instead.";

    private static PromotionDto ToDto(Promotion p) => new(p.Id, p.Code, p.Kind, p.Value, p.AppliesTo, Codes(p),
        p.Audience, p.Duration, p.DurationMonths, p.StartsUtc, p.EndsUtc, p.MaxRedemptions, p.OnePerCustomer, p.Status,
        p.StripePromotionCodeId is not null, p.CreatedBy, p.ApprovedBy, p.ReplacesId, p.Redemptions, p.CreatedUtc,
        p.UpdatedUtc);

    private static string[] Codes(Promotion p) =>
        (p.AppliesToCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static async Task<IResult> ListPromotions(BackOfficeDbContext db, CancellationToken ct)
    {
        var rows = await db.Set<Promotion>().AsNoTracking().ToListAsync(ct);
        static int Rank(string s) => s switch
        {
            PromotionStatuses.PendingApproval => 0,
            PromotionStatuses.Live => 1,
            PromotionStatuses.Draft => 2,
            _ => 3,
        };
        return Results.Ok(rows.OrderBy(p => Rank(p.Status)).ThenByDescending(p => p.CreatedUtc).Select(ToDto).ToList());
    }

    /// <summary>Checks a request and copies it onto <paramref name="p"/>. Returns a message when something's wrong.</summary>
    private static async Task<string?> Fill(Promotion p, PromotionRequest r, BackOfficeDbContext db, DateTime now,
        CancellationToken ct)
    {
        var code = (r.Code ?? "").Trim().ToUpperInvariant();
        if (!CodePattern().IsMatch(code)) return "Codes are 3 to 30 letters, numbers, dashes or underscores.";
        var kind = (r.Kind ?? "").Trim().ToLowerInvariant();
        if (!PromotionKinds.All.Contains(kind)) return "Choose a discount type: percent, amount, free-months or free-credits.";
        if (r.Value is not { } value) return "Enter the discount value.";
        switch (kind)
        {
            case PromotionKinds.Percent when value is <= 0 or > 100:
                return "A percentage off must be more than 0 and at most 100.";
            case PromotionKinds.Amount when value < 1 || value > MaxPriceCents || value != decimal.Truncate(value):
                return "An amount off must be in whole cents, more than $0 and at most $100,000.";
            case PromotionKinds.FreeMonths when value < 1 || value > 24 || value != decimal.Truncate(value):
                return "Free months must be a whole number from 1 to 24.";
            case PromotionKinds.FreeCredits when value < 1 || value > 10_000_000 || value != decimal.Truncate(value):
                return "Free credits must be a whole number of at least 1.";
        }

        var appliesTo = (r.AppliesTo ?? PromotionTargets.All).Trim().ToLowerInvariant();
        if (!PromotionTargets.Every.Contains(appliesTo)) return "Applies to must be all, plans, yearly or add-on.";
        string? codes = null;
        if (appliesTo == PromotionTargets.Plans)
        {
            var wanted = (r.PlanCodes ?? []).Select(c => c.Trim().ToUpperInvariant()).Where(c => c.Length > 0)
                .Distinct().ToArray();
            if (wanted.Length == 0) return "Choose at least one plan.";
            var known = await db.Plans.AsNoTracking().Where(x => wanted.Contains(x.Code)).Select(x => x.Code).ToListAsync(ct);
            var unknown = wanted.Except(known).ToArray();
            if (unknown.Length > 0) return $"Unknown plan: {string.Join(", ", unknown)}.";
            codes = string.Join(",", wanted);
        }
        else if (appliesTo == PromotionTargets.AddOn)
        {
            var addOnCode = (r.AddOnCode ?? "").Trim().ToUpperInvariant();
            if (addOnCode.Length == 0) return "Choose the add-on it applies to.";
            if (!await db.Set<PricingAddOn>().AnyAsync(a => a.Code == addOnCode, ct)) return $"Unknown add-on: {addOnCode}.";
            codes = addOnCode;
        }
        if (kind == PromotionKinds.FreeCredits && appliesTo != PromotionTargets.AddOn)
            return "Free credits must apply to a credit pack (add-on).";

        var audience = (r.Audience ?? PromotionAudiences.New).Trim().ToLowerInvariant();
        if (!PromotionAudiences.All.Contains(audience)) return "Audience must be new, existing, specialty or partner.";

        string duration;
        int? months = null;
        if (kind == PromotionKinds.FreeMonths)
        {
            duration = PromotionDurations.Repeating;
            months = (int)value;
        }
        else if (kind == PromotionKinds.FreeCredits)
        {
            duration = PromotionDurations.Once;
        }
        else
        {
            duration = (r.Duration ?? PromotionDurations.Once).Trim().ToLowerInvariant();
            if (!PromotionDurations.All.Contains(duration)) return "Duration must be once, repeating or forever.";
            if (duration == PromotionDurations.Repeating)
            {
                if (r.DurationMonths is not (>= 1 and <= 36)) return "For a repeating discount, enter 1 to 36 months.";
                months = r.DurationMonths;
            }
        }

        var starts = Utc(r.StartsUtc);
        var ends = Utc(r.EndsUtc);
        if (ends is not null && ends <= now) return "The end date must be in the future.";
        if (starts is not null && ends is not null && ends <= starts) return "The end date must be after the start date.";
        if (r.MaxRedemptions is < 1 or > 1_000_000) return "The redemption limit must be at least 1 (or left empty).";

        if (code != p.Code && await db.Set<Promotion>().AnyAsync(x => x.Code == code, ct))
            return $"The code {code} has been used before. Choose another.";

        p.Code = code;
        p.Kind = kind;
        p.Value = value;
        p.AppliesTo = appliesTo;
        p.AppliesToCodes = codes;
        p.Audience = audience;
        p.Duration = duration;
        p.DurationMonths = months;
        p.StartsUtc = starts;
        p.EndsUtc = ends;
        p.MaxRedemptions = r.MaxRedemptions;
        p.OnePerCustomer = r.OnePerCustomer ?? true;
        p.UpdatedUtc = now;
        return null;
    }

    private static string Describe(Promotion p)
    {
        var what = p.Kind switch
        {
            PromotionKinds.Percent => $"{p.Value:0.##}% off",
            PromotionKinds.Amount => $"{Money((long)p.Value)} off",
            PromotionKinds.FreeMonths => $"{p.Value:0} free months",
            _ => $"{p.Value:0} free credits",
        };
        var target = p.AppliesTo switch
        {
            PromotionTargets.Plans => "plans " + p.AppliesToCodes,
            PromotionTargets.AddOn => "add-on " + p.AppliesToCodes,
            PromotionTargets.Yearly => "yearly plans",
            _ => "all plans",
        };
        var duration = p.Duration == PromotionDurations.Repeating ? $"for {p.DurationMonths} months" : p.Duration;
        return $"{p.Code}: {what} on {target}, {duration}, for {p.Audience} customers (before GST)";
    }

    private static string? ReadAction(PromotionRequest r, out string action)
    {
        action = (r.Action ?? "draft").Trim().ToLowerInvariant();
        return action is "draft" or "submit" or "live" ? null : "Action must be draft, submit or live.";
    }

    private static async Task<IResult> CreatePromotion(PromotionRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IStripeGateway stripe, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Fill in the promotion.");
        if (ReadAction(request, out var action) is { } bad) return Problem(StatusCodes.Status400BadRequest, bad);
        if (action == "live" && !IsOwner(user)) return Problem(StatusCodes.Status403Forbidden, OwnerOnlyLive);

        var now = clock.GetUtcNow().UtcDateTime;
        var promo = new Promotion { CreatedBy = StaffName(user), CreatedUtc = now };
        if (await Fill(promo, request, db, now, ct) is { } error) return Problem(StatusCodes.Status400BadRequest, error);
        if (action == "live" && !stripe.IsConfigured) return NotConnected();

        promo.Status = action == "submit" ? PromotionStatuses.PendingApproval : PromotionStatuses.Draft;
        db.Set<Promotion>().Add(promo);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, action == "submit" ? PricingAuditActions.PromotionSubmit : PricingAuditActions.PromotionSave,
            promo.Code, AuditStatus.Success,
            (action == "submit" ? "Sent for approval. " : "Saved as draft. ") + Describe(promo) + ".");

        if (action == "live") return await GoLive(promo, user, db, stripe, audit, now, ct);
        return Results.Ok(ToDto(promo));
    }

    private static async Task<IResult> UpdatePromotion(Guid id, PromotionRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IStripeGateway stripe, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var promo = await db.Set<Promotion>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (promo is null) return Problem(StatusCodes.Status404NotFound, "That promotion wasn't found.");
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Nothing to change.");
        if (ReadAction(request, out var action) is { } bad) return Problem(StatusCodes.Status400BadRequest, bad);
        var now = clock.GetUtcNow().UtcDateTime;

        if (promo.Status == PromotionStatuses.Ended)
            return Problem(StatusCodes.Status409Conflict, "This promotion has ended and can't be changed. Make a new one.");

        if (promo.Status == PromotionStatuses.Live)
            return await ReplaceLive(promo, request, user, db, stripe, audit, now, ct);

        if (action == "live" && !IsOwner(user)) return Problem(StatusCodes.Status403Forbidden, OwnerOnlyLive);
        if (await Fill(promo, request, db, now, ct) is { } error)
        {
            db.Entry(promo).State = EntityState.Unchanged;
            return Problem(StatusCodes.Status400BadRequest, error);
        }
        if (action == "live" && !stripe.IsConfigured) return NotConnected();

        if (action != "live")
            promo.Status = action == "submit" ? PromotionStatuses.PendingApproval : PromotionStatuses.Draft;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, action == "submit" ? PricingAuditActions.PromotionSubmit : PricingAuditActions.PromotionSave,
            promo.Code, AuditStatus.Success,
            (action == "submit" ? "Changed and sent for approval. " : "Changed. ") + Describe(promo) + ".");
        if (action == "live") return await GoLive(promo, user, db, stripe, audit, now, ct);
        return Results.Ok(ToDto(promo));
    }

    /// <summary>A live code can't change: make a new promotion (live straight away) and end the old code.</summary>
    private static async Task<IResult> ReplaceLive(Promotion old, PromotionRequest request, ClaimsPrincipal user,
        BackOfficeDbContext db, IStripeGateway stripe, AuditLog audit, DateTime now, CancellationToken ct)
    {
        if (!IsOwner(user))
            return Problem(StatusCodes.Status403Forbidden,
                "This code is live. Only a Platform Owner can change it, which makes a new code.");
        if (!stripe.IsConfigured) return NotConnected();

        var wanted = (request.Code ?? "").Trim().ToUpperInvariant();
        if (wanted.Length == 0 || wanted == old.Code) wanted = await NextCode(db, old.Code, ct);
        var replacement = new Promotion { CreatedBy = StaffName(user), CreatedUtc = now, ReplacesId = old.Id };
        if (await Fill(replacement, request with { Code = wanted }, db, now, ct) is { } error)
            return Problem(StatusCodes.Status400BadRequest, error);

        replacement.Status = PromotionStatuses.Draft;
        db.Set<Promotion>().Add(replacement);
        await db.SaveChangesAsync(ct);

        var result = await GoLive(replacement, user, db, stripe, audit, now, ct);
        if (replacement.Status != PromotionStatuses.Live) return result;

        try
        {
            if (old.StripePromotionCodeId is not null) await stripe.DeactivatePromotionCodeAsync(old.StripePromotionCodeId, ct);
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteStaffAsync(user, PricingAuditActions.PromotionEnd, old.Code, AuditStatus.Failure,
                $"{replacement.Code} is live, but {old.Code} couldn't be turned off in Stripe: {e.Message}");
            return Problem(StatusCodes.Status502BadGateway,
                $"{replacement.Code} is live, but {old.Code} couldn't be turned off in Stripe. End it again. {e.Message}");
        }
        old.Status = PromotionStatuses.Ended;
        old.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.PromotionReplace, old.Code, AuditStatus.Success,
            $"Replaced by {replacement.Code}. {old.Code} no longer works for new customers; customers already on it keep it.");
        return result;
    }

    private static async Task<string> NextCode(BackOfficeDbContext db, string code, CancellationToken ct)
    {
        var stem = System.Text.RegularExpressions.Regex.Replace(code, "V\\d+$", "");
        for (var n = 2; ; n++)
        {
            var suffix = $"V{n}";
            var candidate = (stem.Length + suffix.Length > 30 ? stem[..(30 - suffix.Length)] : stem) + suffix;
            if (!await db.Set<Promotion>().AnyAsync(p => p.Code == candidate, ct)) return candidate;
        }
    }

    private static async Task<IResult> SubmitPromotion(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var promo = await db.Set<Promotion>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (promo is null) return Problem(StatusCodes.Status404NotFound, "That promotion wasn't found.");
        if (promo.Status != PromotionStatuses.Draft)
            return Problem(StatusCodes.Status409Conflict, "Only a draft can be sent for approval.");
        promo.Status = PromotionStatuses.PendingApproval;
        promo.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.PromotionSubmit, promo.Code, AuditStatus.Success,
            "Sent for approval. " + Describe(promo) + ".");
        return Results.Ok(ToDto(promo));
    }

    private static async Task<IResult> ApprovePromotion(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        IStripeGateway stripe, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var promo = await db.Set<Promotion>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (promo is null) return Problem(StatusCodes.Status404NotFound, "That promotion wasn't found.");
        if (promo.Status is not (PromotionStatuses.Draft or PromotionStatuses.PendingApproval))
            return Problem(StatusCodes.Status409Conflict, "Only a draft or a promotion waiting for approval can go live.");
        var now = clock.GetUtcNow().UtcDateTime;
        if (promo.EndsUtc is not null && promo.EndsUtc <= now)
            return Problem(StatusCodes.Status409Conflict, "This promotion's end date has passed. Change it first.");
        if (!stripe.IsConfigured) return NotConnected();
        return await GoLive(promo, user, db, stripe, audit, now, ct);
    }

    /// <summary>Creates the Stripe coupon and promotion code, then marks the promotion live. Saves and audits.</summary>
    private static async Task<IResult> GoLive(Promotion promo, ClaimsPrincipal user, BackOfficeDbContext db,
        IStripeGateway stripe, AuditLog audit, DateTime now, CancellationToken ct)
    {
        List<string>? products = null;
        if (promo.AppliesTo is PromotionTargets.Plans or PromotionTargets.Yearly)
        {
            var codes = Codes(promo);
            var plans = await db.Plans.AsNoTracking()
                .Where(p => promo.AppliesTo == PromotionTargets.Yearly || codes.Contains(p.Code)).ToListAsync(ct);
            if (plans.Any(p => p.StripeProductId is null))
                return Problem(StatusCodes.Status409Conflict,
                    "Some plans aren't in Stripe yet. Use Sync plans to Stripe first, then make the promotion live.");
            products = plans.Select(p => p.StripeProductId!).ToList();
        }
        else if (promo.AppliesTo == PromotionTargets.AddOn)
        {
            var addOn = await db.Set<PricingAddOn>().AsNoTracking().FirstOrDefaultAsync(a => a.Code == promo.AppliesToCodes, ct);
            if (addOn?.StripeProductId is null)
                return Problem(StatusCodes.Status409Conflict,
                    "That add-on isn't in Stripe yet. Sync add-ons to Stripe first, then make the promotion live.");
            products = [addOn.StripeProductId];
        }

        var metadata = new Dictionary<string, string>
        {
            ["promotion_id"] = promo.Id.ToString(),
            ["applies_to"] = promo.AppliesTo,
            ["audience"] = promo.Audience,
            ["one_per_customer"] = promo.OnePerCustomer ? "true" : "false",
        };
        if (promo.AppliesTo == PromotionTargets.Yearly) metadata["interval"] = BillingIntervals.Year;
        if (promo.StartsUtc is { } starts) metadata["starts"] = starts.ToString("yyyy-MM-dd");

        // Free months and free credits: the whole price, for the months (or once).
        decimal? percent = promo.Kind switch
        {
            PromotionKinds.Percent => promo.Value,
            PromotionKinds.Amount => null,
            _ => 100m,
        };
        long? amount = promo.Kind == PromotionKinds.Amount ? (long)promo.Value : null;

        try
        {
            promo.StripeCouponId ??= await stripe.CreatePromotionCouponAsync(new StripePromotionCouponRequest(
                $"Promotion {promo.Code}", percent, amount, promo.Duration, promo.DurationMonths, products, metadata), ct);
            await db.SaveChangesAsync(ct);
            promo.StripePromotionCodeId = await stripe.CreatePromotionCodeAsync(new StripePromotionCodeRequest(
                promo.StripeCouponId, promo.Code, promo.Audience == PromotionAudiences.New, promo.MaxRedemptions,
                promo.EndsUtc, metadata), ct);
        }
        catch (StripeGatewayException e)
        {
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, PricingAuditActions.PromotionLive, promo.Code, AuditStatus.Failure, e.Message);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }

        promo.Status = PromotionStatuses.Live;
        promo.ApprovedBy = StaffName(user);
        promo.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.PromotionLive, promo.Code, AuditStatus.Success,
            "Made live in Stripe (coupon and promotion code). " + Describe(promo) + ".");
        return Results.Ok(ToDto(promo));
    }

    private static async Task<IResult> EndPromotion(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        IStripeGateway stripe, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var promo = await db.Set<Promotion>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (promo is null) return Problem(StatusCodes.Status404NotFound, "That promotion wasn't found.");
        if (promo.Status == PromotionStatuses.Ended) return Problem(StatusCodes.Status409Conflict, "This promotion has already ended.");

        if (promo.StripePromotionCodeId is not null)
        {
            if (!stripe.IsConfigured) return NotConnected();
            try
            {
                await stripe.DeactivatePromotionCodeAsync(promo.StripePromotionCodeId, ct);
            }
            catch (StripeGatewayException e)
            {
                await audit.WriteStaffAsync(user, PricingAuditActions.PromotionEnd, promo.Code, AuditStatus.Failure, e.Message);
                return Problem(StatusCodes.Status502BadGateway, e.Message);
            }
        }

        var was = promo.Status;
        promo.Status = PromotionStatuses.Ended;
        promo.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PricingAuditActions.PromotionEnd, promo.Code, AuditStatus.Success,
            was == PromotionStatuses.Live
                ? "Ended. The code no longer works for new customers; customers already on it keep it."
                : $"Ended while {was}; it never went live.");
        return Results.Ok(ToDto(promo));
    }

    // ---------- One-off customer discount ----------

    private static CustomerDiscountDto ToDto(CustomerDiscount d) => new(d.Id, d.PercentOff, d.Months, d.Reason,
        d.AppliedToSubscription, d.CreatedBy, d.CreatedUtc);

    private static async Task<IResult> ListDiscounts(Guid accountId, BackOfficeDbContext db, CancellationToken ct)
    {
        var rows = await db.Set<CustomerDiscount>().AsNoTracking().Where(d => d.BillingAccountId == accountId)
            .ToListAsync(ct);
        return Results.Ok(rows.OrderByDescending(d => d.CreatedUtc).Select(ToDto).ToList());
    }

    /// <summary>
    /// The newest discount waiting for a Checkout (no live subscription when it was given), for BillingService to add
    /// to the next Checkout the way it adds a legacy-price coupon.
    /// </summary>
    public static async Task<string?> PendingDiscountCouponAsync(BackOfficeDbContext db, Guid billingAccountId,
        CancellationToken ct) =>
        (await db.Set<CustomerDiscount>().AsNoTracking()
            .Where(d => d.BillingAccountId == billingAccountId && !d.AppliedToSubscription)
            .ToListAsync(ct))
        .OrderByDescending(d => d.CreatedUtc).FirstOrDefault()?.StripeCouponId;

    private static async Task<IResult> GiveDiscount(Guid accountId, DiscountRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IStripeGateway stripe, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == accountId, ct);
        if (a is null) return Problem(StatusCodes.Status404NotFound, "That billing account wasn't found.");

        var reason = (request?.Reason ?? "").Trim();
        if (reason.Length == 0) return Problem(StatusCodes.Status400BadRequest, "Enter the reason for the discount.");
        if (reason.Length > 500) return Problem(StatusCodes.Status400BadRequest, "Keep the reason under 500 characters.");
        if (request?.PercentOff is not { } percent || percent <= 0 || percent > 100)
            return Problem(StatusCodes.Status400BadRequest, "The percentage off must be more than 0 and at most 100.");
        if (decimal.Round(percent, 2) != percent)
            return Problem(StatusCodes.Status400BadRequest, "Use at most two decimal places for the percentage.");
        if (request.Months is not (>= 1 and <= 36) || request.Months is not { } months)
            return Problem(StatusCodes.Status400BadRequest, "Choose how many months, from 1 to 36.");
        if (percent > BillingDiscountLimit && !IsOwner(user))
            return Problem(StatusCodes.Status403Forbidden,
                $"Discounts over {BillingDiscountLimit:0}% need a Platform Owner. Ask one to give this discount.");
        if (!stripe.IsConfigured) return NotConnected();

        var now = clock.GetUtcNow().UtcDateTime;
        var target = $"{a.PracticeName} ({a.PracticeId})";
        var describe = $"{percent:0.##}% off for {months} month{(months == 1 ? "" : "s")} (before GST)";
        try
        {
            var couponId = await stripe.CreateCouponAsync(
                new StripeCouponRequest($"Discount {a.PracticeName}", null, percent, months), ct);
            var appliedNow = a.StripeSubscriptionId is not null && a.Status != BillingStatuses.Cancelled;
            if (appliedNow) await stripe.ApplyCouponAsync(a.StripeSubscriptionId!, couponId, ct);

            var discount = new CustomerDiscount
            {
                BillingAccountId = a.Id,
                PercentOff = percent,
                Months = months,
                Reason = reason,
                StripeCouponId = couponId,
                AppliedToSubscription = appliedNow,
                CreatedBy = StaffName(user),
                CreatedUtc = now,
            };
            db.Set<CustomerDiscount>().Add(discount);
            a.UpdatedUtc = now;
            await db.SaveChangesAsync(ct);

            var where = appliedNow ? "Applied to the Stripe subscription." : "Will apply when they subscribe.";
            await audit.WriteStaffAsync(user, PricingAuditActions.Discount, target, AuditStatus.Success,
                $"Discount: {describe}. {where} Reason: {reason}");
            return Results.Ok(new DiscountResultDto(ToDto(discount), $"Discount given: {describe}. {where}"));
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteStaffAsync(user, PricingAuditActions.Discount, target, AuditStatus.Failure, e.Message);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }
}
