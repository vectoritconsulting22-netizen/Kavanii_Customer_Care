using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>The 100-customer growth target: the maths, the funnel, pace alerts, first-paid stamping and the endpoint.</summary>
public sealed class GrowthTargetTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    // ---------- Rules ----------

    [Fact]
    public void Months_left_count_this_month_and_the_target_month()
    {
        var now = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(13, GrowthTargetRules.MonthsLeft(now, new DateOnly(2027, 12, 31)));
        Assert.Equal(1, GrowthTargetRules.MonthsLeft(now, new DateOnly(2026, 12, 31)));
        Assert.Equal(0, GrowthTargetRules.MonthsLeft(now, new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public void Required_new_customers_reach_the_target_exactly_with_churn()
    {
        Assert.Equal(10m, GrowthTargetRules.RequiredNewPerMonth(0, 100, 10, 0));
        var p = GrowthTargetRules.RequiredNewPerMonth(20, 100, 13, 2);
        Assert.Equal(100m, Math.Round(GrowthTargetRules.After(20, 13, p, 2), 6));
        Assert.True(p > 80m / 13, "churn means more than the straight-line number");
        // Already there (and no churn): nothing more needed.
        Assert.Equal(0m, GrowthTargetRules.RequiredNewPerMonth(120, 100, 6, 0));
    }

    [Fact]
    public void The_funnel_works_back_from_customers_to_leads()
    {
        var need = GrowthTargetRules.Need(6, leadToMql: 30, mqlToDemo: 40, demoToTrial: 50, trialToPaid: 30);
        Assert.Equal(6m, need.Customers);
        Assert.Equal(20m, need.Trials);
        Assert.Equal(40m, need.Demos);
        Assert.Equal(100m, need.Mqls);
        Assert.Equal(333.3m, need.Leads);
    }

    [Fact]
    public void The_forecast_month_is_when_the_steady_pace_reaches_the_target()
    {
        Assert.Equal(8, GrowthTargetRules.MonthReached(20, 100, 10, 0));
        Assert.Equal(0, GrowthTargetRules.MonthReached(100, 100, 0, 0));
        // 1 new a month against 5% churn of 100 never grows to 120.
        Assert.Null(GrowthTargetRules.MonthReached(100, 120, 1, 5));
    }

    [Fact]
    public void Pace_alerts_flag_stages_under_80_percent_of_where_they_should_be()
    {
        var need = new GrowthNeed(Leads: 100, Mqls: 30, Demos: 12, Trials: 6, Customers: 2);
        var month = new GrowthMonth("2026-12", "Dec 2026", true, Leads: 20, Mqls: 15, Demos: 6, Trials: 3, NewCustomers: 1, Cancelled: 0, ActiveAtEnd: 10);
        var alerts = GrowthTargetRules.Alerts(month, need, monthShare: 0.5m, projected: 80, target: 100,
            forecastMonth: "Jun 2028", targetLabel: "31 Dec 2027", monthsLeft: 13);
        Assert.Contains(alerts, a => a.Stage == "overall" && a.Level == "error" && a.Message.Contains("20 short of 100") && a.Message.Contains("Jun 2028"));
        Assert.Contains(alerts, a => a.Stage == "leads" && a.Message.Contains("about 50 by now"));
        Assert.DoesNotContain(alerts, a => a.Stage is "mqls" or "demos" or "trials" or "customers");
        // Early in the month only the overall pace is checked.
        Assert.DoesNotContain(GrowthTargetRules.Alerts(month, need, 0.1m, 80, 100, null, "31 Dec 2027", 13), a => a.Stage == "leads");
        Assert.Single(GrowthTargetRules.Alerts(month, need, 0.5m, 80, 100, null, "x", 0), a => a.Stage == "target");
    }

    // ---------- Data ----------

    [Fact]
    public async Task A_trial_becoming_paying_is_stamped_but_an_imported_paying_account_is_not()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        var trial = new BillingAccount { PracticeId = Guid.NewGuid(), PracticeName = "Trial Physio", Status = BillingStatuses.Trial, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow };
        var imported = new BillingAccount { PracticeId = Guid.NewGuid(), PracticeName = "Imported Chiro", Status = BillingStatuses.Active, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow };
        db.BillingAccounts.AddRange(trial, imported);
        await db.SaveChangesAsync();
        Assert.Null(trial.FirstPaidUtc);
        Assert.Null(imported.FirstPaidUtc);

        trial.Status = BillingStatuses.Active;
        imported.Status = BillingStatuses.PastDue;
        await db.SaveChangesAsync();
        Assert.NotNull(trial.FirstPaidUtc);
        Assert.Null(imported.FirstPaidUtc);

        var stamped = trial.FirstPaidUtc;
        trial.Status = BillingStatuses.PastDue;
        await db.SaveChangesAsync();
        Assert.Equal(stamped, trial.FirstPaidUtc);
    }

    [Fact]
    public async Task Target_is_read_by_sales_saved_by_marketing_and_counts_demos_from_status_changes()
    {
        var sales = await factory.SignedInClient(StaffRole.Sales);
        var marketing = await factory.SignedInClient(StaffRole.Marketing);

        var first = await Json(await sales.GetAsync("/api/marketing/target"));
        Assert.Equal(GrowthTargetRules.DefaultCustomers, first.GetProperty("targetCustomers").GetInt32());
        Assert.Equal("2027-12-31", first.GetProperty("targetDate").GetString());
        Assert.Equal(5, first.GetProperty("rates").GetArrayLength());
        Assert.Equal(GrowthTargetService.HistoryMonths + 1, first.GetProperty("months").GetArrayLength());
        Assert.Contains(first.GetProperty("rates").EnumerateArray(), r => r.GetProperty("source").GetString() == "estimate");

        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PutAsJsonAsync("/api/marketing/target", new { targetCustomers = 50 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PutAsJsonAsync("/api/marketing/target",
            new { targetCustomers = 100, targetDate = "2020-01-01" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PutAsJsonAsync("/api/marketing/target",
            new { targetCustomers = 100, targetDate = "2027-12-31", demoToTrialPercent = 0 })).StatusCode);

        var saved = await Json(await marketing.PutAsJsonAsync("/api/marketing/target", new
        {
            targetCustomers = 120, targetDate = "2027-12-31", leadToMqlPercent = 25, mqlToDemoPercent = 50,
            demoToTrialPercent = 50, trialToPaidPercent = 40, monthlyChurnPercent = 1.5,
        }));
        Assert.Equal(120, saved.GetProperty("targetCustomers").GetInt32());
        Assert.True(saved.GetProperty("saved").GetBoolean());
        Assert.All(saved.GetProperty("rates").EnumerateArray(), r => Assert.Equal("edited", r.GetProperty("source").GetString()));
        var perMonth = saved.GetProperty("perMonth");
        // Trials = customers / 40%, demos = trials / 50%, MQLs = demos / 50%, leads = MQLs / 25% (each rounded to 0.1).
        var trials = perMonth.GetProperty("trials").GetDecimal();
        Assert.Equal(Math.Round(perMonth.GetProperty("customers").GetDecimal() / 0.4m, 1), trials, 1);
        Assert.True(perMonth.GetProperty("leads").GetDecimal() > perMonth.GetProperty("mqls").GetDecimal());

        // A demo booked this month shows in this month's actuals.
        var lead = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads", new { practiceName = "Target Podiatry " + Guid.NewGuid().ToString("N")[..6] }));
        var leadId = lead.GetProperty("id").GetGuid();
        var before = (await Json(await sales.GetAsync("/api/marketing/target"))).GetProperty("months").EnumerateArray().Last();
        Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsJsonAsync($"/api/marketing/leads/{leadId}/status", new { status = "demo-booked" })).StatusCode);
        var after = (await Json(await sales.GetAsync("/api/marketing/target"))).GetProperty("months").EnumerateArray().Last();
        Assert.True(after.GetProperty("partial").GetBoolean());
        Assert.Equal(before.GetProperty("demos").GetInt32() + 1, after.GetProperty("demos").GetInt32());

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        Assert.True(await db.AuditEvents.AnyAsync(a => a.Action == MarketingEndpoints.TargetAuditAction));
        await db.Set<GrowthTarget>().ExecuteDeleteAsync();
    }
}
