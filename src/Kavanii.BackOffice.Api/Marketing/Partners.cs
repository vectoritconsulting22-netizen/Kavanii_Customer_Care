using System.Security.Claims;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Analytics;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Pricing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// Partner and association tracking: a partner record (APA, OTA, ESSA, consultants, accountants), its promotion codes and
// tracked-link code, and a report of the leads, trials, paying practices, MRR and payouts it brought.

public sealed class MarketingPartner
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>One of <see cref="PartnerKinds"/>.</summary>
    public string Kind { get; set; } = PartnerKinds.Association;

    /// <summary>One of <see cref="PartnerStatuses"/>.</summary>
    public string Status { get; set; } = PartnerStatuses.Prospect;

    /// <summary>Lower case, unique: the utm_source on the partner's tracked links (e.g. "apa").</summary>
    public string Code { get; set; } = "";

    public string? ContactName { get; set; }
    public string? ContactEmail { get; set; }

    /// <summary>What the partner gets, in words (e.g. "15% off the first year for members; co-hosted webinar each quarter").</summary>
    public string? Terms { get; set; }

    /// <summary>A fixed payout per practice that becomes paying, in cents ex GST, if the agreement has one.</summary>
    public long? PayoutCentsPerCustomer { get; set; }

    public DateOnly? AgreementStart { get; set; }
    public DateOnly? AgreementEnd { get; set; }
    public string? Notes { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class PartnerKinds
{
    public const string Association = "association";
    public const string Consultant = "consultant";
    public const string Accountant = "accountant";
    public const string Other = "other";
    public static readonly string[] All = [Association, Consultant, Accountant, Other];
}

public static class PartnerStatuses
{
    public const string Prospect = "prospect";
    public const string Active = "active";
    public const string Paused = "paused";
    public const string Ended = "ended";
    public static readonly string[] All = [Prospect, Active, Paused, Ended];
}

public sealed class MarketingPartnerConfiguration : IEntityTypeConfiguration<MarketingPartner>
{
    public void Configure(EntityTypeBuilder<MarketingPartner> e)
    {
        e.ToTable("MarketingPartners");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(200);
        e.Property(x => x.Kind).HasMaxLength(20);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.Code).HasMaxLength(40);
        e.HasIndex(x => x.Code).IsUnique();
        e.Property(x => x.ContactName).HasMaxLength(200);
        e.Property(x => x.ContactEmail).HasMaxLength(320);
        e.Property(x => x.Terms).HasMaxLength(1000);
        e.Property(x => x.Notes).HasMaxLength(2000);
        e.Property(x => x.CreatedBy).HasMaxLength(200);
    }
}

public sealed record PartnerRequest(string? Name, string? Kind, string? Status, string? Code, string? ContactName, string? ContactEmail,
    string? Terms, decimal? PayoutPerCustomer, DateOnly? AgreementStart, DateOnly? AgreementEnd, string? Notes, List<Guid>? PromotionIds);

/// <summary>A partner's results for a period.</summary>
public sealed record PartnerResult(int Leads, int Trials, int Redemptions, int NewPaying, int PayingNow, long MrrCents, long PayoutCents);

public sealed record PartnerRow(Guid Id, string Name, string Kind, string Status, string Code, string? ContactName, string? ContactEmail,
    string? Terms, decimal? PayoutPerCustomer, DateOnly? AgreementStart, DateOnly? AgreementEnd, string? Notes,
    IReadOnlyList<PartnerPromotion> Promotions, PartnerResult Result, string TrackedLinkExample);

public sealed record PartnerPromotion(Guid Id, string Code, string Status, string Audience);

public static partial class PartnerRules
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,39}$")]
    private static partial Regex CodePattern();

    public static bool ValidCode(string code) => CodePattern().IsMatch(code);

    /// <summary>Paying practices in the period that used one of a partner's promotion codes (for the channel plan).</summary>
    public static async Task<int> CustomersInAsync(BackOfficeDbContext db, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        var promotionIds = await db.Set<Promotion>().AsNoTracking().Where(p => p.PartnerId != null).Select(p => p.Id).ToListAsync(ct);
        if (promotionIds.Count == 0) return 0;
        var accountIds = await db.Set<PromotionRedemption>().AsNoTracking().Where(r => promotionIds.Contains(r.PromotionId))
            .Select(r => r.AccountId).Distinct().ToListAsync(ct);
        return await db.BillingAccounts.AsNoTracking()
            .CountAsync(a => accountIds.Contains(a.Id) && a.FirstPaidUtc >= fromUtc && a.FirstPaidUtc < toUtc, ct);
    }

    /// <summary>Every partner's results for a period, worked out together.</summary>
    public static async Task<Dictionary<Guid, PartnerResult>> ResultsAsync(BackOfficeDbContext db, IReadOnlyList<MarketingPartner> partners,
        DateTime fromUtc, DateTime toUtc, DateTime now, CancellationToken ct)
    {
        var result = new Dictionary<Guid, PartnerResult>();
        if (partners.Count == 0) return result;
        var ids = partners.Select(p => p.Id).ToList();
        var promotions = await db.Set<Promotion>().AsNoTracking().Where(p => p.PartnerId != null && ids.Contains(p.PartnerId.Value))
            .Select(p => new { p.Id, PartnerId = p.PartnerId!.Value }).ToListAsync(ct);
        var promotionIds = promotions.Select(p => p.Id).ToList();
        var redemptions = await db.Set<PromotionRedemption>().AsNoTracking().Where(r => promotionIds.Contains(r.PromotionId))
            .Select(r => new { r.PromotionId, r.AccountId, r.CreatedUtc }).ToListAsync(ct);
        var codes = partners.Select(p => p.Code).ToList();
        var leads = await db.Set<Lead>().AsNoTracking()
            .Where(l => l.UtmSource != null && codes.Contains(l.UtmSource.ToLower()) && l.CreatedUtc >= fromUtc && l.CreatedUtc < toUtc)
            .Select(l => new { Source = l.UtmSource!.ToLower(), l.LinkedAccountId }).ToListAsync(ct);
        var accountIds = redemptions.Select(r => r.AccountId).Concat(leads.Where(l => l.LinkedAccountId != null).Select(l => l.LinkedAccountId!.Value))
            .Distinct().ToList();
        var accounts = await db.BillingAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id))
            .Select(a => new { a.Id, a.Status, a.TrialStartedUtc, a.FirstPaidUtc }).ToDictionaryAsync(a => a.Id, ct);
        var month = RevenueMonths.Of(now);
        var mrr = await db.Set<MrrSnapshot>().AsNoTracking().Where(s => s.Month == month && accountIds.Contains(s.AccountId))
            .Select(s => new { s.AccountId, s.MrrCents }).ToListAsync(ct);
        var mrrBy = mrr.GroupBy(s => s.AccountId).ToDictionary(g => g.Key, g => g.First().MrrCents);
        foreach (var p in partners)
        {
            var mine = promotions.Where(x => x.PartnerId == p.Id).Select(x => x.Id).ToHashSet();
            var myRedemptions = redemptions.Where(r => mine.Contains(r.PromotionId)).ToList();
            var myLeads = leads.Where(l => l.Source == p.Code).ToList();
            var myAccounts = myRedemptions.Select(r => r.AccountId)
                .Concat(myLeads.Where(l => l.LinkedAccountId != null).Select(l => l.LinkedAccountId!.Value))
                .Distinct().Where(accounts.ContainsKey).Select(id => accounts[id]).ToList();
            var newPaying = myAccounts.Count(a => a.FirstPaidUtc >= fromUtc && a.FirstPaidUtc < toUtc);
            var payingNow = myAccounts.Where(a => BillingStatuses.PayingStatuses.Contains(a.Status)).ToList();
            result[p.Id] = new PartnerResult(myLeads.Count, myAccounts.Count(a => a.TrialStartedUtc >= fromUtc && a.TrialStartedUtc < toUtc),
                myRedemptions.Count(r => r.CreatedUtc >= fromUtc && r.CreatedUtc < toUtc), newPaying, payingNow.Count,
                payingNow.Sum(a => mrrBy.GetValueOrDefault(a.Id)), newPaying * (p.PayoutCentsPerCustomer ?? 0));
        }
        return result;
    }
}

public static partial class MarketingEndpoints
{
    public const string PartnerAuditAction = "marketing.partner";

    private static void MapPartnerEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/partners", ListPartners);
        manage.MapPost("/partners", CreatePartner);
        manage.MapPut("/partners/{id:guid}", UpdatePartner);
        manage.MapDelete("/partners/{id:guid}", DeletePartner);
    }

    private static async Task<IResult> ListPartners(DateOnly? from, DateOnly? to, ClaimsPrincipal user, BackOfficeDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var end = to ?? DateOnly.FromDateTime(now);
        var start = from ?? end.AddDays(-89);
        if (start > end) (start, end) = (end, start);
        var partners = await db.Set<MarketingPartner>().AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var results = await PartnerRules.ResultsAsync(db, partners, start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            end.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), now, ct);
        var promotions = await db.Set<Promotion>().AsNoTracking()
            .Select(p => new { p.Id, p.Code, p.Status, p.Audience, p.PartnerId }).ToListAsync(ct);
        var empty = new PartnerResult(0, 0, 0, 0, 0, 0, 0);
        var rows = partners.Select(p => new PartnerRow(p.Id, p.Name, p.Kind, p.Status, p.Code, p.ContactName, p.ContactEmail, p.Terms,
            p.PayoutCentsPerCustomer / 100m, p.AgreementStart, p.AgreementEnd, p.Notes,
            promotions.Where(x => x.PartnerId == p.Id).Select(x => new PartnerPromotion(x.Id, x.Code, x.Status, x.Audience)).ToList(),
            results.GetValueOrDefault(p.Id) ?? empty,
            $"https://kavanii.com.au/?utm_source={p.Code}&utm_medium=partner&utm_campaign=member-offer")).ToList();
        return Results.Ok(new
        {
            from = start, to = end, partners = rows,
            totals = new
            {
                leads = rows.Sum(r => r.Result.Leads), trials = rows.Sum(r => r.Result.Trials), newPaying = rows.Sum(r => r.Result.NewPaying),
                payingNow = rows.Sum(r => r.Result.PayingNow), mrrCents = rows.Sum(r => r.Result.MrrCents),
                payoutCents = rows.Sum(r => r.Result.PayoutCents),
            },
            availablePromotions = promotions.Select(x => new { x.Id, x.Code, x.Status, x.Audience, x.PartnerId }),
            canEdit = Perms.Can(user, ManagePermsFor("partners")),
            notes = new[]
            {
                "A partner's practices: those that used one of its promotion codes, and leads whose tracked link carried its code as utm_source.",
                "MRR is what those practices pay now. Payouts are the agreed amount for each practice that became paying in the period.",
            },
        });
    }

    private static async Task<(MarketingPartner? Partner, IResult? Problem)> ApplyPartnerAsync(MarketingPartner p, PartnerRequest r, bool creating,
        BackOfficeDbContext db, CancellationToken ct)
    {
        var name = r.Name?.Trim();
        if (creating && string.IsNullOrWhiteSpace(name)) return (null, Bad("Enter the partner's name."));
        if (name is { Length: > 200 }) return (null, Bad("Keep the name to 200 characters."));
        if (r.Kind is not null && !PartnerKinds.All.Contains(r.Kind)) return (null, Bad("Choose the kind of partner."));
        if (r.Status is not null && !PartnerStatuses.All.Contains(r.Status)) return (null, Bad("Choose a status."));
        var code = r.Code?.Trim().ToLowerInvariant();
        if (creating && string.IsNullOrWhiteSpace(code)) code = Slug(name ?? "");
        if (code is not null)
        {
            if (!PartnerRules.ValidCode(code))
                return (null, Bad("The tracking code is 2 to 40 lower-case letters, numbers or dashes (it goes in utm_source)."));
            if (await db.Set<MarketingPartner>().AnyAsync(x => x.Code == code && x.Id != p.Id, ct))
                return (null, Bad("Another partner already uses that tracking code."));
        }
        if (r.ContactEmail is { } email && !string.IsNullOrWhiteSpace(email) && (!email.Contains('@') || email.Length > 320))
            return (null, Bad("Enter a valid contact email."));
        if (r.PayoutPerCustomer is < 0 or > 100_000) return (null, Bad("Enter a payout of 0 or more."));
        if (r.AgreementStart is { } s && r.AgreementEnd is { } e && e < s) return (null, Bad("The agreement can't end before it starts."));
        if (r.Terms is { Length: > 1000 } || r.Notes is { Length: > 2000 }) return (null, Bad("Keep terms to 1,000 and notes to 2,000 characters."));

        if (name is not null) p.Name = name;
        if (r.Kind is not null) p.Kind = r.Kind;
        if (r.Status is not null) p.Status = r.Status;
        if (code is not null) p.Code = code;
        if (r.ContactName is not null) p.ContactName = Blank(r.ContactName);
        if (r.ContactEmail is not null) p.ContactEmail = Blank(r.ContactEmail);
        if (r.Terms is not null) p.Terms = Blank(r.Terms);
        if (r.PayoutPerCustomer is not null) p.PayoutCentsPerCustomer = r.PayoutPerCustomer == 0 ? null : (long)Math.Round(r.PayoutPerCustomer.Value * 100);
        if (r.AgreementStart is not null) p.AgreementStart = r.AgreementStart;
        if (r.AgreementEnd is not null) p.AgreementEnd = r.AgreementEnd;
        if (r.Notes is not null) p.Notes = Blank(r.Notes);
        if (r.PromotionIds is { } promotionIds)
        {
            var linked = await db.Set<Promotion>().Where(x => x.PartnerId == p.Id || promotionIds.Contains(x.Id)).ToListAsync(ct);
            foreach (var promo in linked)
            {
                if (promotionIds.Contains(promo.Id))
                {
                    if (promo.PartnerId is { } other && other != p.Id)
                        return (null, Bad($"The code {promo.Code} already belongs to another partner."));
                    promo.PartnerId = p.Id;
                }
                else promo.PartnerId = null;
            }
        }
        return (p, null);
    }

    private static async Task<IResult> CreatePartner(PartnerRequest? r, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Enter the partner.");
        var now = Now(clock);
        var partner = new MarketingPartner { CreatedBy = Clip(StaffName(user), 200), CreatedUtc = now, UpdatedUtc = now };
        db.Set<MarketingPartner>().Add(partner);
        var (_, problem) = await ApplyPartnerAsync(partner, r, true, db, ct);
        if (problem is not null) return problem;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PartnerAuditAction, partner.Id.ToString(), AuditStatus.Success,
            $"partner added: {partner.Name} ({partner.Kind}, code {partner.Code})");
        return Results.Ok(new { id = partner.Id });
    }

    private static async Task<IResult> UpdatePartner(Guid id, PartnerRequest? r, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Enter the change.");
        var partner = await db.Set<MarketingPartner>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (partner is null) return Problem(StatusCodes.Status404NotFound, "That partner isn't there any more.");
        var (_, problem) = await ApplyPartnerAsync(partner, r, false, db, ct);
        if (problem is not null) return problem;
        partner.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PartnerAuditAction, id.ToString(), AuditStatus.Success,
            $"partner changed: {partner.Name} ({partner.Status})");
        return Results.Ok(new { saved = true });
    }

    private static async Task<IResult> DeletePartner(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit, CancellationToken ct)
    {
        var partner = await db.Set<MarketingPartner>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (partner is null) return Problem(StatusCodes.Status404NotFound, "That partner isn't there any more.");
        foreach (var promo in await db.Set<Promotion>().Where(x => x.PartnerId == id).ToListAsync(ct)) promo.PartnerId = null;
        db.Set<MarketingPartner>().Remove(partner);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PartnerAuditAction, id.ToString(), AuditStatus.Success, $"partner deleted: {partner.Name}");
        return Results.Ok(new { deleted = true });
    }
}
