using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Closed-loop attribution: the public website form, and revenue, CAC and ROI by channel and campaign.</summary>
public sealed class AttributionTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static object Form(string practice, string email, string? utmCampaign = null, string? company = null, long elapsed = 6000) => new
    {
        practiceName = practice, contactName = "Sam Lee", contactEmail = email, emailConsent = true, demoRequest = true,
        landingPage = "https://www.kavanii.com.au/physio", utmSource = "google", utmMedium = "cpc", utmCampaign,
        company, elapsedMs = elapsed,
    };

    private Task<Lead?> LeadByEmail(string email) =>
        factory.WithDb(db => db.Set<Lead>().AsNoTracking().FirstOrDefaultAsync(l => l.ContactEmail == email));

    [Fact]
    public void Rules()
    {
        var id = Guid.Parse("1a2b3c4d-0000-4000-8000-000000000001");
        Assert.Equal("1a2b3c4d", AttributionRules.CampaignPrefix(StudioRules.CampaignSlug(new MarketingProgram { Id = id, Name = "Winter physio" })));
        Assert.Null(AttributionRules.CampaignPrefix("spring-sale"));
        Assert.Equal(250m, AttributionRules.Cac(500, 2));
        Assert.Null(AttributionRules.Cac(0, 2));
        Assert.Null(AttributionRules.Cac(500, 0));
        // 12 x $100 = $1,200 against $400: +200%.
        Assert.Equal(200m, AttributionRules.Roi(10_000, 400));
        Assert.Null(AttributionRules.Roi(10_000, 0));
    }

    [Fact]
    public async Task The_website_form_records_a_lead_with_its_tags_and_campaign_without_signing_in()
    {
        var program = new MarketingProgram
        {
            Name = "Physio winter", Channels = "ads", CreatedBy = "test", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
        };
        await factory.WithDb(async db => { db.Set<MarketingProgram>().Add(program); return await db.SaveChangesAsync(); });
        var web = factory.Client();
        var email = $"sam-{Guid.NewGuid():N}@physio.test";

        var r = await web.PostAsJsonAsync(MarketingEndpoints.PublicLeadPath, Form("Harbour Physio " + Guid.NewGuid().ToString("N")[..5], email, StudioRules.CampaignSlug(program)));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True((await Json(r)).GetProperty("ok").GetBoolean());
        var lead = await LeadByEmail(email);
        Assert.NotNull(lead);
        Assert.Equal(LeadSources.Website, lead!.Source);
        Assert.Equal(AttributionChannels.Paid, lead.Channel);
        Assert.Equal(program.Id, lead.CampaignId);
        Assert.True(lead.EmailConsent);
        Assert.Equal("website form", lead.EmailConsentSource);
        Assert.Equal(1, lead.IntentDemoRequests);

        // Sending it again merges into the same lead.
        Assert.Equal(HttpStatusCode.OK, (await web.PostAsJsonAsync(MarketingEndpoints.PublicLeadPath, Form("Harbour Physio", email))).StatusCode);
        Assert.Equal(1, await factory.WithDb(db => db.Set<Lead>().CountAsync(l => l.ContactEmail == email)));

        // Validation still applies.
        Assert.Equal(HttpStatusCode.BadRequest, (await web.PostAsJsonAsync(MarketingEndpoints.PublicLeadPath,
            new { practiceName = "No contact", elapsedMs = 6000 })).StatusCode);
        // Without the app header it's refused like every other write.
        Assert.Equal(HttpStatusCode.BadRequest, (await factory.Client(withHeader: false).PostAsJsonAsync(MarketingEndpoints.PublicLeadPath,
            Form("Header Physio", $"h-{Guid.NewGuid():N}@physio.test"))).StatusCode);
    }

    [Fact]
    public async Task Bots_get_the_same_thanks_but_nothing_is_saved()
    {
        var web = factory.Client();
        var trap = $"bot-{Guid.NewGuid():N}@spam.test";
        var fast = $"fast-{Guid.NewGuid():N}@spam.test";
        Assert.Equal(HttpStatusCode.OK, (await web.PostAsJsonAsync(MarketingEndpoints.PublicLeadPath, Form("Spam Clinic", trap, company: "Acme"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await web.PostAsJsonAsync(MarketingEndpoints.PublicLeadPath, Form("Fast Clinic", fast, elapsed: 300))).StatusCode);
        Assert.Null(await LeadByEmail(trap));
        Assert.Null(await LeadByEmail(fast));
    }

    [Fact]
    public async Task A_trial_from_a_tagged_link_shows_its_revenue_under_that_campaign_and_the_rest_is_unattributed()
    {
        var staff = await factory.SignedInClient(StaffRole.Marketing);
        var web = factory.Client();
        var now = DateTime.UtcNow;
        var program = new MarketingProgram { Name = "Podiatry ads " + Guid.NewGuid().ToString("N")[..4], Channels = "ads", CreatedBy = "test", CreatedUtc = now, UpdatedUtc = now };
        var plan = await factory.WithDb(db => db.Plans.AsNoTracking().OrderBy(p => p.MonthlyExGstCents).FirstAsync(p => p.MonthlyExGstCents > 0));
        await factory.WithDb(async db =>
        {
            db.Set<MarketingProgram>().Add(program);
            db.Set<AdCampaignLink>().Add(new AdCampaignLink { Platform = AdPlatforms.GoogleAds, AdCampaign = "Podiatry search", CampaignId = program.Id, CampaignName = program.Name, CreatedBy = "test", CreatedUtc = now });
            db.Set<AdSpendDay>().Add(new AdSpendDay { Platform = AdPlatforms.GoogleAds, Date = DateOnly.FromDateTime(now), AdCampaign = "Podiatry search", Spend = 300m, Source = "manual", CreatedBy = "test", CreatedUtc = now });
            return await db.SaveChangesAsync();
        });

        var email = $"pat-{Guid.NewGuid():N}@podiatry.test";
        await web.PostAsJsonAsync(MarketingEndpoints.PublicLeadPath, Form("Tagged Podiatry " + Guid.NewGuid().ToString("N")[..5], email, StudioRules.CampaignSlug(program)));
        var lead = await LeadByEmail(email);

        // The practice starts a trial (linked to the lead), then pays; another pays with no lead at all.
        var tagged = new BillingAccount { PracticeId = Guid.NewGuid(), PracticeName = lead!.PracticeName, Status = BillingStatuses.Trial, PlanCode = plan.Code, TrialStartedUtc = now, CreatedUtc = now, UpdatedUtc = now };
        var untracked = new BillingAccount { PracticeId = Guid.NewGuid(), PracticeName = "Walk-in Chiro", Status = BillingStatuses.Trial, PlanCode = plan.Code, TrialStartedUtc = now, CreatedUtc = now, UpdatedUtc = now };
        await factory.WithDb(async db =>
        {
            db.BillingAccounts.AddRange(tagged, untracked);
            await db.SaveChangesAsync();
            var l = await db.Set<Lead>().FirstAsync(x => x.Id == lead.Id);
            l.LinkedAccountId = tagged.Id;
            l.Status = LeadStatuses.Won;
            l.WonUtc = now;
            foreach (var a in await db.BillingAccounts.Where(a => a.Id == tagged.Id || a.Id == untracked.Id).ToListAsync()) a.Status = BillingStatuses.Active;
            return await db.SaveChangesAsync();
        });

        foreach (var model in new[] { "first", "last" })
        {
            var report = await Json(await staff.GetAsync($"/api/marketing/results/revenue?model={model}"));
            Assert.Equal(model, report.GetProperty("model").GetString());
            var row = report.GetProperty("campaigns").EnumerateArray().Single(c => c.GetProperty("campaignId").ValueKind == JsonValueKind.String && c.GetProperty("campaignId").GetGuid() == program.Id);
            Assert.Equal(1, row.GetProperty("customers").GetInt32());
            Assert.Equal(plan.MonthlyExGstCents, row.GetProperty("mrrCents").GetInt64());
            Assert.Equal(300m, row.GetProperty("adSpend").GetDecimal());
            Assert.Equal(300m, row.GetProperty("cacDollars").GetDecimal());
            Assert.Equal(1, row.GetProperty("trials").GetInt32());

            var paid = report.GetProperty("channels").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "paid");
            Assert.True(paid.GetProperty("customers").GetInt32() >= 1);
            var unattributed = report.GetProperty("channels").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "unattributed");
            Assert.True(unattributed.GetProperty("customers").GetInt32() >= 1);
            Assert.True(report.GetProperty("totals").GetProperty("unattributedCustomers").GetInt32() >= 1);
        }
    }
}
