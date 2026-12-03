using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>The executive marketing dashboard: the period funnel against the one before, costs, sourced MRR and drill-down.</summary>
public sealed class MarketingDashboardTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static DateTime At(int month, int day) => new(2024, month, day, 3, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Rules()
    {
        Assert.Equal((new DateOnly(2024, 1, 3), new DateOnly(2024, 1, 31)),
            DashboardRules.PreviousPeriod(new DateOnly(2024, 2, 1), new DateOnly(2024, 2, 29)));
        Assert.Equal((new DateOnly(2024, 1, 31), new DateOnly(2024, 1, 31)),
            DashboardRules.PreviousPeriod(new DateOnly(2024, 2, 1), new DateOnly(2024, 2, 1)));
        Assert.Equal(33.3m, DashboardRules.Percent(1, 3));
        Assert.Null(DashboardRules.Percent(1, 0));
        Assert.Equal(200m, DashboardRules.Per(600, 3));
        Assert.Null(DashboardRules.Per(0, 3));
        Assert.Null(DashboardRules.Per(600, 0));
    }

    [Fact]
    public async Task The_period_funnel_costs_and_sourced_mrr_add_up_and_drill_down_to_the_records()
    {
        var plan = await factory.WithDb(db => db.Plans.AsNoTracking().OrderBy(p => p.MonthlyExGstCents).FirstAsync(p => p.MonthlyExGstCents > 0));
        Lead L(string name, string? channel, DateTime created) => new()
        {
            PracticeName = name + " " + Guid.NewGuid().ToString("N")[..4], Channel = channel, CreatedUtc = created, UpdatedUtc = created,
        };
        var paidA = L("Paid Physio", AttributionChannels.Paid, At(2, 5));
        var paidB = L("Paid Chiro", AttributionChannels.Paid, At(2, 10));
        var organic = L("Organic Podiatry", AttributionChannels.Organic, At(2, 12));
        var earlier = L("January Dental", null, At(1, 20));
        paidA.MqlUtc = At(2, 6);
        var trial = new BillingAccount
        {
            PracticeId = Guid.NewGuid(), PracticeName = "Walk-in Trial", Status = BillingStatuses.Trial, PlanCode = plan.Code,
            TrialStartedUtc = At(2, 15), CreatedUtc = At(2, 15), UpdatedUtc = At(2, 15),
        };
        var paying = new BillingAccount
        {
            PracticeId = Guid.NewGuid(), PracticeName = paidA.PracticeName, Status = BillingStatuses.Active, PlanCode = plan.Code,
            TrialStartedUtc = At(1, 25), FirstPaidUtc = At(2, 20), CreatedUtc = At(1, 25), UpdatedUtc = At(2, 20),
        };
        await factory.WithDb(async db =>
        {
            db.BillingAccounts.AddRange(trial, paying);
            await db.SaveChangesAsync();
            paidA.LinkedAccountId = paying.Id;
            paidA.Status = LeadStatuses.Won;
            db.Set<Lead>().AddRange(paidA, paidB, organic, earlier);
            db.Set<LeadEvent>().Add(new LeadEvent
            {
                LeadId = paidA.Id, Kind = LeadEventKinds.Status, Code = LeadStatuses.DemoBooked, CreatedBy = "test", OccurredUtc = At(2, 8),
            });
            db.Set<AdSpendDay>().Add(new AdSpendDay
            {
                Platform = AdPlatforms.GoogleAds, Date = new DateOnly(2024, 2, 3), AdCampaign = "Feb search", Spend = 600m, Source = "manual",
                CreatedBy = "test", CreatedUtc = At(2, 3),
            });
            return await db.SaveChangesAsync();
        });

        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var d = await Json(await marketing.GetAsync("/api/marketing/dashboard?from=2024-02-01&to=2024-02-29"));
        Assert.Equal("2024-01-03", d.GetProperty("previousFrom").GetString());
        var funnel = d.GetProperty("funnel").EnumerateArray().ToDictionary(s => s.GetProperty("key").GetString()!);
        Assert.Equal(3, funnel["leads"].GetProperty("count").GetInt32());
        Assert.Equal(1, funnel["leads"].GetProperty("previous").GetInt32());
        Assert.Equal(1, funnel["mqls"].GetProperty("count").GetInt32());
        Assert.Equal(33.3m, funnel["mqls"].GetProperty("fromPrevious").GetDecimal());
        Assert.Equal(1, funnel["demos"].GetProperty("count").GetInt32());
        Assert.Equal(1, funnel["trials"].GetProperty("count").GetInt32());
        Assert.Equal(1, funnel["trials"].GetProperty("previous").GetInt32());
        Assert.Equal(1, funnel["customers"].GetProperty("count").GetInt32());

        var money = d.GetProperty("money");
        Assert.Equal(600m, money.GetProperty("adSpend").GetDecimal());
        Assert.Equal(200m, money.GetProperty("costPerLead").GetDecimal());
        Assert.Equal(600m, money.GetProperty("costPerCustomer").GetDecimal());
        Assert.Equal(1, money.GetProperty("marketingSourcedCustomers").GetInt32());
        Assert.Equal(plan.MonthlyExGstCents, money.GetProperty("marketingSourcedMrrCents").GetInt64());

        var paid = d.GetProperty("channels").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "paid");
        Assert.Equal(2, paid.GetProperty("leads").GetInt32());
        Assert.Equal(1, paid.GetProperty("customers").GetInt32());
        Assert.True(d.GetProperty("progress").GetProperty("targetCustomers").GetInt32() > 0);

        var leads = await Json(await marketing.GetAsync("/api/marketing/dashboard/drill?stage=leads&channel=paid&from=2024-02-01&to=2024-02-29"));
        Assert.Equal(2, leads.GetProperty("items").GetArrayLength());
        Assert.All(leads.GetProperty("items").EnumerateArray(), i => Assert.Equal("lead", i.GetProperty("kind").GetString()));
        var customers = await Json(await marketing.GetAsync("/api/marketing/dashboard/drill?stage=customers&from=2024-02-01&to=2024-02-29"));
        var row = Assert.Single(customers.GetProperty("items").EnumerateArray());
        Assert.Equal(paying.Id, row.GetProperty("id").GetGuid());
        Assert.Equal(paidA.Id, row.GetProperty("leadId").GetGuid());
        Assert.Equal("paid", row.GetProperty("channel").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.GetAsync("/api/marketing/dashboard/drill?stage=everything")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await factory.SignedInClient(StaffRole.Support)).GetAsync("/api/marketing/dashboard")).StatusCode);
    }
}
