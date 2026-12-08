using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Notices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Billing & subscription (2026-12-08, RD 8.3 and 9): renewal reminders 7 and 3 days ahead; paying an unpaid invoice.</summary>
public sealed class PracticeRenewalAndRetryTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static Task<BillingAccount> Paying(BackOfficeFactory f, Action<BillingAccount>? change = null) =>
        f.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.TrialEndsUtc = null;
            a.StripeCustomerId = "cus_" + Guid.NewGuid().ToString("N")[..10];
            a.StripeSubscriptionId = "sub_" + Guid.NewGuid().ToString("N")[..10];
            a.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(20);
            a.BillingEmail = "accounts@practice.test";
            change?.Invoke(a);
        });

    private static async Task Scan(BackOfficeFactory f)
    {
        await using var scope = f.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<NoticeEngine>().ScanAsync(CancellationToken.None);
    }

    private static Task<List<NoticeSend>> Sends(BackOfficeFactory f, Guid accountId) =>
        f.WithDb(db => db.Set<NoticeSend>().AsNoTracking().Where(s => s.AccountId == accountId).ToListAsync());

    [Fact]
    public async Task Paid_plans_get_a_reminder_7_and_3_days_before_renewal_at_the_price_they_will_pay()
    {
        using var f = new BackOfficeFactory();
        var seven = await Paying(f, a => a.CurrentPeriodEndUtc = DateTime.UtcNow.Date.AddDays(7).AddHours(12));
        var three = await Paying(f, a => a.CurrentPeriodEndUtc = DateTime.UtcNow.Date.AddDays(3).AddHours(12));
        var later = await Paying(f, a => a.CurrentPeriodEndUtc = DateTime.UtcNow.Date.AddDays(12));
        var cancelling = await Paying(f, a =>
        {
            a.CurrentPeriodEndUtc = DateTime.UtcNow.Date.AddDays(3).AddHours(12);
            a.CancelAtPeriodEnd = true;
            a.Status = BillingStatuses.CancellationScheduled;
            a.StatusChangedUtc = DateTime.UtcNow.AddDays(-10);
        });
        var downgrading = await Paying(f, a =>
        {
            a.PlanCode = "KAV106";
            a.CurrentPeriodEndUtc = DateTime.UtcNow.Date.AddDays(3).AddHours(12);
            a.ScheduledPlanCode = "KAV101";
            a.ScheduledInterval = BillingIntervals.Month;
            a.ScheduledChangeUtc = a.CurrentPeriodEndUtc;
        });

        await Scan(f);
        Assert.Equal(NoticeTriggers.RenewalSoonFirst, Assert.Single(await Sends(f, seven.Id)).Trigger);
        Assert.Equal(NoticeTriggers.RenewalSoonSecond, Assert.Single(await Sends(f, three.Id)).Trigger);
        Assert.Empty(await Sends(f, later.Id));
        Assert.DoesNotContain(await Sends(f, cancelling.Id), s => s.Trigger.StartsWith("renewal_soon"));
        var down = Assert.Single(await Sends(f, downgrading.Id));
        Assert.Contains("1 practitioner", down.Message); // the plan it renews on
        Assert.Contains("$44.00", down.Message);        // KAV101 $40 + GST

        // Once per renewal.
        await Scan(f);
        Assert.Single(await Sends(f, seven.Id));
    }

    [Fact]
    public async Task An_unpaid_invoice_can_be_paid_with_another_card_and_the_plan_is_back_to_normal()
    {
        using var f = new BackOfficeFactory();
        var a = await Paying(f, x => { x.Status = BillingStatuses.GracePeriod; x.GraceEndsUtc = DateTime.UtcNow.AddDays(5); });
        f.Stripe.SavedMethods[a.StripeCustomerId!] = [new StripeSavedMethod("pm_new", "card", "Mastercard", "5454", 3, 2030)];
        f.Stripe.InvoicesById["in_owed"] = new StripeInvoiceInfo("in_owed", "INV-9", DateTime.UtcNow.AddDays(-6), 21890, "open", null, null,
            a.StripeCustomerId!, AmountPaid: 0, AmountRemaining: 21890);
        f.Stripe.InvoicesById["in_other"] = new StripeInvoiceInfo("in_other", "INV-1", DateTime.UtcNow, 100, "open", null, null, "cus_someone_else",
            AmountRemaining: 100);
        var client = await f.BillingServiceClient();

        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsJsonAsync($"/api/v1/practices/{a.PracticeId}/invoices/in_other/pay", new PayInvoiceRequest(null))).StatusCode);

        f.Stripe.NextInvoicePayment = "failed";
        var failed = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{a.PracticeId}/invoices/in_owed/pay", new PayInvoiceRequest(null)));
        Assert.Equal("failed", failed.GetProperty("payment").GetString());
        Assert.Equal(BillingStatuses.GracePeriod, (await f.Account(a.PracticeId)).Status);

        f.Stripe.NextInvoicePayment = "paid";
        var paid = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{a.PracticeId}/invoices/in_owed/pay",
            new PayInvoiceRequest("pm_new", MakeDefault: true)));
        Assert.Equal("paid", paid.GetProperty("payment").GetString());
        var saved = await f.Account(a.PracticeId);
        Assert.Equal(BillingStatuses.Active, saved.Status);
        Assert.Equal("Mastercard ending 5454", saved.PaymentMethodLabel);
        Assert.Contains(("in_owed", (string?)"pm_new"), f.Stripe.InvoicePayments);

        // Paid now: nothing left to pay.
        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PostAsJsonAsync($"/api/v1/practices/{a.PracticeId}/invoices/in_owed/pay", new PayInvoiceRequest(null))).StatusCode);
    }

    [Fact]
    public async Task The_subscription_says_what_is_owed()
    {
        using var f = new BackOfficeFactory();
        var a = await Paying(f, x => { x.Status = BillingStatuses.PastDue; });
        await f.WithDb(async db =>
        {
            db.BillingInvoices.Add(new BillingInvoice
            {
                AccountId = a.Id, StripeInvoiceId = "in_due", Number = "INV-7", Status = "open", TotalIncGstCents = 21890,
                AmountRemainingCents = 21890, InvoiceDate = DateTime.UtcNow.AddDays(-2), AttemptCount = 2,
                NextPaymentAttemptUtc = DateTime.UtcNow.AddDays(1), CreatedUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
            return 0;
        });
        var read = await f.ReadOnlyServiceClient();
        var owed = (await Json(await read.GetAsync($"/api/v1/practices/{a.PracticeId}/subscription"))).GetProperty("outstanding");
        Assert.Equal("in_due", owed.GetProperty("invoiceId").GetString());
        Assert.Equal(21890, owed.GetProperty("amountIncGst").GetInt64());
        Assert.Equal(2, owed.GetProperty("attempts").GetInt32());
    }
}
