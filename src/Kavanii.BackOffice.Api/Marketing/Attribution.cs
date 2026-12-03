using System.Security.Claims;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// The website's lead form. Anonymous, so it's protected: rate limited per IP, a hidden "leave empty" field and a
/// minimum fill time catch bots (they get the same thank-you, and nothing is saved), and the answer never says whether
/// the practice was already known.
/// </summary>
public sealed record PublicLeadRequest(string? PracticeName, string? ContactName, string? ContactEmail, string? ContactPhone,
    string? Website, string? Specialty, string? Suburb, string? State, string? Postcode, string? CurrentSoftware,
    string? Message, bool? DemoRequest, bool? EmailConsent, string? LandingPage, string? Referrer, string? UtmSource,
    string? UtmMedium, string? UtmCampaign, string? UtmTerm, string? UtmContent,
    /// <summary>The hidden field. People never see it, so anything in it means a bot.</summary>
    string? Company,
    /// <summary>How long the form was open, in milliseconds (bots post instantly).</summary>
    long? ElapsedMs);

public sealed record AttributionRow(string Key, string Label, Guid? CampaignId, int Leads, int Trials, int Customers,
    long MrrCents, decimal AdSpend, decimal? CacDollars, decimal? RoiPercent);

public sealed record AttributionTotals(int Customers, long MrrCents, decimal AdSpend, decimal? CacDollars,
    decimal? RoiPercent, int UnattributedCustomers, long UnattributedMrrCents, decimal UnspentAdSpend);

public sealed record AttributionReport(DateOnly From, DateOnly To, string Model, AttributionTotals Totals,
    List<AttributionRow> Channels, List<AttributionRow> Campaigns, string[] Notes);

public static partial class AttributionRules
{
    /// <summary>Forms sent faster than this are treated as bots.</summary>
    public const long MinFillMs = 2500;

    public const string Unattributed = "unattributed";
    public const string FirstTouch = "first";
    public const string LastTouch = "last";

    [GeneratedRegex(@"-([0-9a-f]{8})$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugId();

    /// <summary>The campaign id prefix in a Studio utm_campaign (its slug ends with the first 8 hex digits of the id).</summary>
    public static string? CampaignPrefix(string? utmCampaign) =>
        utmCampaign is null ? null : SlugId().Match(utmCampaign.Trim().ToLowerInvariant()) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>Customer acquisition cost in dollars, or null without spend or customers.</summary>
    public static decimal? Cac(decimal spend, int customers) => spend <= 0 || customers == 0 ? null : Math.Round(spend / customers, 2);

    /// <summary>First-year return: (12 x MRR won - spend) / spend, as a percentage. Null without spend.</summary>
    public static decimal? Roi(long mrrCents, decimal spend) =>
        spend <= 0 ? null : Math.Round((mrrCents * 12m / 100m - spend) / spend * 100m, 0);
}

public static partial class MarketingEndpoints
{
    public const string PublicLeadPath = "/api/public/leads";

    private static void MapAttributionEndpoints(IEndpointRouteBuilder app, RouteGroupBuilder view)
    {
        app.MapPost(PublicLeadPath, PublicLead).AllowAnonymous().DisableAntiforgery()
            .RequireRateLimiting(EngageSetup.PublicPolicy).RequireCors("public-chat")
            .WithTags("Marketing: public links");
        view.MapGet("/results/revenue", RevenueAttribution);
    }

    private static readonly ClaimsPrincipal WebsiteForm =
        new(new ClaimsIdentity([new Claim(StaffClaims.Name, "Website form")], "website-form"));

    private static async Task<IResult> PublicLead(PublicLeadRequest? r, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, ILoggerFactory logs, CancellationToken ct)
    {
        var thanks = Results.Ok(new { ok = true, message = "Thanks. We'll be in touch soon." });
        if (r is null) return Bad("Enter your details.");
        // Bots: same answer, nothing saved.
        if (!string.IsNullOrWhiteSpace(r.Company) || r.ElapsedMs is null or < AttributionRules.MinFillMs)
        {
            logs.CreateLogger("Kavanii.PublicLeads").LogInformation("Website form ignored as likely spam.");
            return thanks;
        }
        if (Clean(r.PracticeName, 200) is null) return Bad("Enter your practice name.");
        if (Clean(r.ContactEmail, 254) is null && Clean(r.ContactPhone, 40) is null)
            return Bad("Enter an email address or phone number so we can reply.");

        var now = Now(clock);
        var lead = new Lead { CreatedUtc = now, UpdatedUtc = now, Source = LeadSources.Website };
        var basics = new LeadRequest(LeadSources.Website, r.PracticeName, r.ContactName, r.ContactEmail, r.ContactPhone,
            r.Website, r.Specialty, r.Suburb, r.State, r.Postcode, null, Clean(r.Message, 2000));
        if (ApplyLead(lead, basics) is { } error) return Bad(error);
        lead.CurrentSoftware = Clean(r.CurrentSoftware, 100);
        if (r.EmailConsent == true && lead.ContactEmail is not null)
        {
            lead.EmailConsent = true;
            lead.EmailConsentUtc = now;
            lead.EmailConsentSource = "website form";
        }
        // Existing customers aren't leads; say thanks without saying why.
        var index = await MarketingRules.CustomerIndexAsync(db, ct);
        if (index.Match(lead.PracticeName, lead.ContactPhone, lead.Website, lead.ContactEmail) is not null) return thanks;

        var (saved, _) = await SaveOrMergeLeadAsync(db, lead, WebsiteForm, "the website form", audit, now, ct);
        var touch = new LeadTouchRequest(r.LandingPage, r.Referrer, r.UtmSource, r.UtmMedium, r.UtmCampaign, r.UtmTerm,
            r.UtmContent, null);
        RecordTouch(db, saved, touch, "Website form", now);
        RecordSignal(db, saved, r.DemoRequest == true ? IntentSignals.DemoRequest : IntentSignals.WebsiteForm, null,
            "Website form", now);
        if (saved.CampaignId is null && AttributionRules.CampaignPrefix(r.UtmCampaign) is { } prefix)
        {
            var ids = await db.Set<MarketingProgram>().AsNoTracking().Select(p => p.Id).ToListAsync(ct);
            saved.CampaignId = ids.FirstOrDefault(id => id.ToString("N").StartsWith(prefix, StringComparison.Ordinal)) is { } id && id != Guid.Empty ? id : null;
        }
        saved.UpdatedUtc = now;
        await RescoreAsync(db, saved, ct);
        await db.SaveChangesAsync(ct);
        return thanks;
    }

    /// <summary>
    /// Revenue by channel and campaign: new paying customers in the period, the MRR they bring, ad spend, CAC and
    /// first-year ROI. First touch uses the lead's first recorded visit; last touch the latest visit before they became
    /// a customer. Customers with no lead, or a lead with no recorded visit or campaign, are "Unattributed".
    /// </summary>
    private static async Task<IResult> RevenueAttribution(DateOnly? from, DateOnly? to, string? model,
        BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var (start, end) = Period(from, to, clock);
        return Results.Ok(await BuildAttributionAsync(start, end, model, db, Now(clock), ct));
    }

    /// <summary>The revenue attribution report, for the endpoint and the strategy planner.</summary>
    internal static async Task<AttributionReport> BuildAttributionAsync(DateOnly start, DateOnly end, string? model,
        BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var startUtc = start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var endUtc = end.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var touchModel = model == AttributionRules.LastTouch ? AttributionRules.LastTouch : AttributionRules.FirstTouch;

        var accounts = await db.BillingAccounts.AsNoTracking().ToListAsync(ct);
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);
        var leads = await db.Set<Lead>().AsNoTracking().Where(l => l.LinkedAccountId != null || l.CreatedUtc >= startUtc)
            .ToListAsync(ct);
        var leadByAccount = leads.Where(l => l.LinkedAccountId != null)
            .GroupBy(l => l.LinkedAccountId!.Value).ToDictionary(g => g.Key, g => g.OrderBy(l => l.CreatedUtc).First());

        // A customer in the period: became paying in it (or, before that was recorded, a won lead's sign-up in it).
        DateTime? CustomerSince(BillingAccount a) =>
            a.FirstPaidUtc ?? (a.Status is BillingStatuses.Active or BillingStatuses.PastDue && leadByAccount.TryGetValue(a.Id, out var l)
                ? l.WonUtc ?? a.TrialEndsUtc ?? a.CreatedUtc : null);
        var customers = accounts.Where(a => CustomerSince(a) is { } d && d >= startUtc && d < endUtc).ToList();
        long Mrr(BillingAccount a) => a.Status is BillingStatuses.Active or BillingStatuses.PastDue
            ? BillingMath.RoundCents(BillingMath.MrrCents(a, a.PlanCode is { } c && plans.TryGetValue(c, out var p) ? p : null, now))
            : 0;
        var trials = accounts.Where(a => a.TrialStartedUtc >= startUtc && a.TrialStartedUtc < endUtc).Select(a => a.Id).ToHashSet();

        // Touches for last-touch.
        var leadIds = leads.Select(l => l.Id).ToList();
        var touches = await db.Set<LeadEvent>().AsNoTracking()
            .Where(e => e.Kind == LeadEventKinds.Touch && leadIds.Contains(e.LeadId))
            .Select(e => new { e.LeadId, e.Code, e.UtmCampaign, e.OccurredUtc }).ToListAsync(ct);
        var touchesByLead = touches.GroupBy(t => t.LeadId).ToDictionary(g => g.Key, g => g.OrderBy(t => t.OccurredUtc).ToList());

        var programs = await db.Set<MarketingProgram>().AsNoTracking().Select(p => new { p.Id, p.Name }).ToListAsync(ct);
        (Guid? Id, string? Name) Program(string? utmCampaign)
        {
            if (AttributionRules.CampaignPrefix(utmCampaign) is not { } prefix) return (null, null);
            var p = programs.FirstOrDefault(x => x.Id.ToString("N").StartsWith(prefix, StringComparison.Ordinal));
            return p is null ? (null, null) : (p.Id, p.Name);
        }

        // Each lead's channel and campaign under the chosen model.
        (string Channel, string CampaignKey, string CampaignLabel, Guid? CampaignId) Credit(Lead l, DateTime? before)
        {
            string? channel = l.Channel;
            string? utm = l.UtmCampaign;
            if (touchModel == AttributionRules.LastTouch && touchesByLead.TryGetValue(l.Id, out var ts))
            {
                var last = ts.LastOrDefault(t => before is null || t.OccurredUtc <= before) ?? ts[^1];
                channel = last.Code ?? channel;
                utm = last.UtmCampaign ?? utm;
            }
            var (pid, pname) = Program(utm);
            if (touchModel == AttributionRules.FirstTouch && l.CampaignId is { } cid)
            {
                pid = cid;
                pname = programs.FirstOrDefault(p => p.Id == cid)?.Name ?? pname;
            }
            var key = pid is { } g ? g.ToString() : utm is { Length: > 0 } ? "utm:" + utm.ToLowerInvariant() : AttributionRules.Unattributed;
            var label = pname ?? (utm is { Length: > 0 } ? $"utm_campaign “{utm}”" : "No campaign");
            return (channel ?? AttributionRules.Unattributed, key, label, pid);
        }

        var byChannel = new Dictionary<string, (int Leads, int Trials, int Customers, long Mrr)>();
        var byCampaign = new Dictionary<string, (string Label, Guid? Id, int Leads, int Trials, int Customers, long Mrr)>();
        void Add(string channel, string key, string label, Guid? id, int lead, int trial, int customer, long mrr)
        {
            var c = byChannel.GetValueOrDefault(channel);
            byChannel[channel] = (c.Leads + lead, c.Trials + trial, c.Customers + customer, c.Mrr + mrr);
            var k = byCampaign.TryGetValue(key, out var v) ? v : (Label: label, Id: id, Leads: 0, Trials: 0, Customers: 0, Mrr: 0L);
            byCampaign[key] = (k.Label, k.Id, k.Leads + lead, k.Trials + trial, k.Customers + customer, k.Mrr + mrr);
        }

        foreach (var l in leads.Where(l => l.CreatedUtc >= startUtc && l.CreatedUtc < endUtc))
        {
            var (ch, key, label, id) = Credit(l, null);
            Add(ch, key, label, id, 1, l.LinkedAccountId is { } a && trials.Contains(a) ? 1 : 0, 0, 0);
        }
        var unattributedCustomers = 0;
        long unattributedMrr = 0;
        foreach (var a in customers)
        {
            if (leadByAccount.TryGetValue(a.Id, out var l))
            {
                var (ch, key, label, id) = Credit(l, CustomerSince(a));
                Add(ch, key, label, id, 0, 0, 1, Mrr(a));
                if (ch == AttributionRules.Unattributed) { unattributedCustomers++; unattributedMrr += Mrr(a); }
            }
            else
            {
                Add(AttributionRules.Unattributed, AttributionRules.Unattributed, "No campaign", null, 0, 0, 1, Mrr(a));
                unattributedCustomers++;
                unattributedMrr += Mrr(a);
            }
        }

        // Ad spend: all of it is the paid channel; by campaign through the ad-campaign links.
        var spend = await db.Set<AdSpendDay>().AsNoTracking().Where(s => s.Date >= start && s.Date <= end)
            .Select(s => new { s.Platform, s.AdCampaign, s.Spend }).ToListAsync(ct);
        var links = await db.Set<AdCampaignLink>().AsNoTracking().ToListAsync(ct);
        var spendByCampaign = spend
            .GroupBy(s => links.FirstOrDefault(l => l.Platform == s.Platform &&
                string.Equals(l.AdCampaign, s.AdCampaign, StringComparison.OrdinalIgnoreCase))?.CampaignId)
            .ToDictionary(g => g.Key?.ToString() ?? "", g => g.Sum(x => x.Spend));
        var totalSpend = spend.Sum(s => s.Spend);
        foreach (var (key, _) in spendByCampaign.Where(kv => kv.Key != "" && !byCampaign.ContainsKey(kv.Key)))
        {
            var id = Guid.Parse(key);
            byCampaign[key] = (programs.FirstOrDefault(p => p.Id == id)?.Name ?? $"Campaign {key[..8]}", id, 0, 0, 0, 0);
        }
        if (totalSpend > 0 && !byChannel.ContainsKey(AttributionChannels.Paid)) byChannel[AttributionChannels.Paid] = (0, 0, 0, 0);

        var channels = byChannel.Select(kv =>
            {
                var s = kv.Key == AttributionChannels.Paid ? totalSpend : 0m;
                return new AttributionRow(kv.Key, ChannelLabel(kv.Key), null, kv.Value.Leads, kv.Value.Trials,
                    kv.Value.Customers, kv.Value.Mrr, s, AttributionRules.Cac(s, kv.Value.Customers), AttributionRules.Roi(kv.Value.Mrr, s));
            })
            .OrderBy(r => r.Key == AttributionRules.Unattributed).ThenByDescending(r => r.MrrCents).ThenByDescending(r => r.Leads)
            .ToList();
        var campaigns = byCampaign.Select(kv =>
            {
                var s = spendByCampaign.GetValueOrDefault(kv.Key);
                return new AttributionRow(kv.Key, kv.Value.Label, kv.Value.Id, kv.Value.Leads, kv.Value.Trials, kv.Value.Customers,
                    kv.Value.Mrr, s, AttributionRules.Cac(s, kv.Value.Customers), AttributionRules.Roi(kv.Value.Mrr, s));
            })
            .OrderBy(r => r.Key == AttributionRules.Unattributed).ThenByDescending(r => r.MrrCents).ThenByDescending(r => r.Leads)
            .ToList();

        var totalMrr = customers.Sum(Mrr);
        return new AttributionReport(start, end, touchModel,
            new AttributionTotals(customers.Count, totalMrr, totalSpend, AttributionRules.Cac(totalSpend, customers.Count),
                AttributionRules.Roi(totalMrr, totalSpend), unattributedCustomers, unattributedMrr,
                spendByCampaign.GetValueOrDefault("")),
            channels, campaigns,
            [
                "Customers are trials that became paying in the period (and won leads that signed up before that was recorded).",
                "MRR is what those customers pay today, excluding GST. ROI is first-year: (12 × MRR − ad spend) ÷ ad spend.",
                "Ad spend comes from imported or hand-entered ad costs; all of it counts towards the Paid channel. Spend on ad " +
                "campaigns not linked to a campaign isn't in any campaign row.",
                "Unattributed: customers with no lead, or whose lead has no recorded visit or campaign. Website form leads " +
                "carry their UTM tags automatically.",
            ]);
    }

    internal static string ChannelLabel(string channel) => channel switch
    {
        AttributionChannels.Organic => "Organic search",
        AttributionChannels.Paid => "Paid ads",
        AttributionChannels.Email => "Email",
        AttributionChannels.Social => "Social",
        AttributionChannels.Referral => "Referral",
        AttributionChannels.Direct => "Direct",
        AttributionChannels.Research => "Sales research",
        AttributionRules.Unattributed => "Unattributed",
        _ => channel,
    };
}
