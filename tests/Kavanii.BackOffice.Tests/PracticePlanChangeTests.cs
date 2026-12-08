using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Billing & subscription (2026-12-08, RD 6.4-6.5): upgrade now and pay the difference; downgrade at the next billing date.</summary>
public sealed class PracticePlanChangeTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<(BackOfficeFactory F, BillingAccount Account, HttpClient Client)> PaidAsync(string plan = "KAV102")
    {
        var f = new BackOfficeFactory();
        await f.SeedPlanPrices();
        var periodEnd = DateTime.UtcNow.Date.AddDays(17);
        var account = await f.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.PlanCode = plan;
            a.Interval = BillingIntervals.Month;
            a.StripeCustomerId = "cus_chg";
            a.StripeSubscriptionId = "sub_chg";
            a.CurrentPeriodEndUtc = periodEnd;
            a.PaymentMethodLabel = "Visa ending 4242";
        });
        f.Stripe.Subscriptions["sub_chg"] = new StripeSubscriptionInfo("sub_chg", "cus_chg", "active", $"price_{plan}_month", null, "month",
            periodEnd, null, false, "pm_a", account.PracticeId);
        return (f, account, await f.BillingServiceClient());
    }

    [Fact]
    public async Task A_bigger_plan_is_an_upgrade_now_and_a_smaller_one_waits_for_the_next_billing_date()
    {
        var (f, account, client) = await PaidAsync();
        using var _ = f;
        var up = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/plan-change/preview",
            new PlanChangeRequest("KAV105", "month")));
        Assert.Equal("up", up.GetProperty("direction").GetString());
        Assert.Equal("now", up.GetProperty("effective").GetString());

        var down = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/plan-change/preview",
            new PlanChangeRequest("KAV101", "month")));
        Assert.Equal("down", down.GetProperty("direction").GetString());
        Assert.Equal("period_end", down.GetProperty("effective").GetString());
        Assert.Equal(0, down.GetProperty("dueNowIncGst").GetInt64());
        Assert.Equal(account.CurrentPeriodEndUtc!.Value, down.GetProperty("effectiveAt").GetDateTime().ToUniversalTime(), TimeSpan.FromSeconds(1));

        var same = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/plan-change/preview", new PlanChangeRequest("KAV102", "month"));
        Assert.Equal(HttpStatusCode.Conflict, same.StatusCode);
    }

    [Fact]
    public async Task An_upgrade_changes_the_plan_only_once_the_payment_goes_through()
    {
        var (f, account, client) = await PaidAsync();
        using var _ = f;

        f.Stripe.NextUpgradePayment = "failed";
        var failed = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/plan-change", new PlanChangeRequest("KAV105", "month")));
        Assert.Equal("failed", failed.GetProperty("payment").GetString());
        Assert.Equal("KAV102", (await f.Account(account.PracticeId)).PlanCode);

        f.Stripe.NextUpgradePayment = "requires_action";
        var waiting = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/plan-change", new PlanChangeRequest("KAV105", "month")));
        Assert.Equal("requires_action", waiting.GetProperty("payment").GetString());
        Assert.Equal("pi_secret_up", waiting.GetProperty("clientSecret").GetString());
        Assert.Equal("KAV102", (await f.Account(account.PracticeId)).PlanCode);

        f.Stripe.NextUpgradePayment = "paid";
        var paid = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/plan-change", new PlanChangeRequest("KAV105", "month")));
        Assert.Equal("paid", paid.GetProperty("payment").GetString());
        var saved = await f.Account(account.PracticeId);
        Assert.Equal("KAV105", saved.PlanCode);
        Assert.Equal(BillingStatuses.Active, saved.Status);
        Assert.Equal(3, f.Stripe.Upgrades.Count);
    }

    [Fact]
    public async Task A_downgrade_is_scheduled_can_be_cancelled_and_is_shown_in_the_history()
    {
        var (f, account, client) = await PaidAsync();
        using var _ = f;

        var r = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/plan-change", new PlanChangeRequest("KAV101", "month")));
        Assert.Equal("scheduled", r.GetProperty("payment").GetString());
        var saved = await f.Account(account.PracticeId);
        Assert.Equal("KAV102", saved.PlanCode); // nothing changes until the next billing date
        Assert.Equal("KAV101", saved.ScheduledPlanCode);
        Assert.Equal("sub_sched_sub_chg", saved.StripeScheduleId);

        var read = await f.ReadOnlyServiceClient();
        var sub = await Json(await read.GetAsync($"/api/v1/practices/{account.PracticeId}/subscription"));
        Assert.Equal("KAV101", sub.GetProperty("scheduledChange").GetProperty("planCode").GetString());

        // An upgrade waits until the scheduled change is cancelled.
        var refused = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/plan-change", new PlanChangeRequest("KAV105", "month"));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("change_scheduled", (await Json(refused)).GetProperty("error").GetString());

        var history = (await Json(await read.GetAsync($"/api/v1/practices/{account.PracticeId}/history"))).GetProperty("items").EnumerateArray().ToList();
        var row = history.First(h => h.GetProperty("event").GetString() == "Downgrade scheduled");
        Assert.Equal("pending", row.GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync($"/api/v1/practices/{account.PracticeId}/plan-change")).StatusCode);
        Assert.Contains("sub_sched_sub_chg", f.Stripe.ReleasedSchedules);
        Assert.Null((await f.Account(account.PracticeId)).ScheduledPlanCode);

        history = (await Json(await read.GetAsync($"/api/v1/practices/{account.PracticeId}/history"))).GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(history, h => h.GetProperty("event").GetString() == "Scheduled downgrade cancelled");
        Assert.Equal("cancelled", history.First(h => h.GetProperty("event").GetString() == "Downgrade scheduled").GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/v1/practices/{account.PracticeId}/plan-change")).StatusCode);
    }

    [Fact]
    public async Task When_stripe_moves_the_price_at_renewal_the_scheduled_change_is_cleared()
    {
        var (f, account, client) = await PaidAsync();
        using var _ = f;
        await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/plan-change", new PlanChangeRequest("KAV101", "month"));

        await using (var scope = f.Services.CreateAsyncScope())
        {
            var billing = scope.ServiceProvider.GetRequiredService<BillingService>();
            var db = scope.ServiceProvider.GetRequiredService<Kavanii.BackOffice.Api.Data.BackOfficeDbContext>();
            var a = await db.BillingAccounts.SingleAsync(x => x.PracticeId == account.PracticeId);
            await billing.ApplySubscriptionAsync(a, f.Stripe.Subscriptions["sub_chg"] with { PriceId = "price_KAV101_month" }, CancellationToken.None);
            await db.SaveChangesAsync();
        }
        var saved = await f.Account(account.PracticeId);
        Assert.Equal("KAV101", saved.PlanCode);
        Assert.Null(saved.ScheduledPlanCode);
        Assert.Null(saved.StripeScheduleId);
    }
}
