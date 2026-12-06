using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Contract 5.3: Stripe's webhook, and the push to Kavanii that follows.</summary>
public sealed class StripeWebhookTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static string NewId(string prefix) => $"{prefix}_{Guid.NewGuid():N}";

    private Task<HttpResponseMessage> Post(StripeWebhookEvent e, string signature = "t=1,v1=fake") =>
        Post(FakeStripeGateway.EventBody(e), signature);

    private Task<HttpResponseMessage> Post(string body, string signature = "t=1,v1=fake")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/stripe")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Stripe-Signature", signature);
        return factory.Client(withHeader: false).SendAsync(request);
    }

    private static StripeSubscriptionInfo Subscription(string id, string customer, string status, string plan = "KAV105",
        string interval = "year", bool cancelAtEnd = false, DateTime? periodEnd = null, DateTime? trialEnd = null,
        string? paymentMethod = null, Guid? practiceId = null) =>
        new(id, customer, status, $"price_{plan}_{interval}", plan, interval,
            periodEnd ?? new DateTime(2027, 11, 30, 0, 0, 0, DateTimeKind.Utc), trialEnd, cancelAtEnd, paymentMethod, practiceId);

    private async Task<BillingAccount> Customer(string status = BillingStatuses.Active) =>
        await factory.SeedAccount(a =>
        {
            a.Status = status;
            a.StripeCustomerId = NewId("cus");
            a.StripeSubscriptionId = NewId("sub");
            a.TrialEndsUtc = null;
            a.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(20);
        });

    [Theory]
    [InlineData("trialing", "trial")]
    [InlineData("active", "active")]
    [InlineData("past_due", "past_due")]
    [InlineData("unpaid", "grace_period")]
    [InlineData("canceled", "cancelled")]
    public async Task Each_subscription_status_maps_to_the_account(string stripeStatus, string expected)
    {
        var account = await Customer(stripeStatus == "active" ? BillingStatuses.PastDue : BillingStatuses.Active);
        var periodEnd = new DateTime(2027, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var e = new StripeWebhookEvent(NewId("evt"), "customer.subscription.updated", account.StripeCustomerId,
            account.StripeSubscriptionId, null,
            Subscription(account.StripeSubscriptionId!, account.StripeCustomerId!, stripeStatus, "KAV106", "year",
                periodEnd: periodEnd, trialEnd: stripeStatus == "trialing" ? periodEnd : null));

        var response = await Post(e);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var saved = await factory.Account(account.PracticeId);
        Assert.Equal(expected, saved.Status);
        Assert.Equal("KAV106", saved.PlanCode);
        Assert.Equal(12, saved.Places);
        Assert.Equal("year", saved.Interval);
        Assert.Equal(periodEnd, saved.CurrentPeriodEndUtc);
        if (expected == BillingStatuses.Cancelled) Assert.NotNull(saved.CancelledUtc);

        // The change is queued for Kavanii (contract 5.1 body).
        var push = await factory.WithDb(db => db.KavaniiOutbox.SingleAsync(o => o.PracticeId == account.PracticeId));
        var body = JsonDocument.Parse(push.PayloadJson).RootElement;
        Assert.Equal(expected, body.GetProperty("status").GetString());
        Assert.Equal("KAV106", body.GetProperty("planCode").GetString());
        Assert.Equal("year", body.GetProperty("interval").GetString());
        Assert.Equal(12, body.GetProperty("places").GetInt32());
        Assert.Equal("2027-06-01T00:00:00Z", body.GetProperty("currentPeriodEnd").GetString());
        Assert.False(body.GetProperty("cancelAtPeriodEnd").GetBoolean());
        Assert.Null(push.SentUtc);
    }

    [Fact]
    public async Task Incomplete_subscriptions_leave_the_status_as_it_is()
    {
        var account = await Customer(BillingStatuses.Trial);
        await Post(new StripeWebhookEvent(NewId("evt"), "customer.subscription.created", account.StripeCustomerId,
            account.StripeSubscriptionId, null,
            Subscription(account.StripeSubscriptionId!, account.StripeCustomerId!, "incomplete")));
        Assert.Equal(BillingStatuses.Trial, (await factory.Account(account.PracticeId)).Status);
    }

    [Fact]
    public async Task The_same_event_twice_is_handled_once()
    {
        var account = await Customer(BillingStatuses.Active);
        var e = new StripeWebhookEvent(NewId("evt"), "invoice.payment_failed", account.StripeCustomerId,
            account.StripeSubscriptionId, null, null);

        var first = await Post(e);
        Assert.False((await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("duplicate").GetBoolean());
        Assert.Equal(BillingStatuses.PastDue, (await factory.Account(account.PracticeId)).Status);

        // Staff (or a later event) fix the status; a replay of the old event must not undo it.
        await factory.WithDb(async db =>
        {
            var a = await db.BillingAccounts.SingleAsync(x => x.PracticeId == account.PracticeId);
            a.Status = BillingStatuses.Active;
            return await db.SaveChangesAsync();
        });

        var second = await Post(e);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.True((await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("duplicate").GetBoolean());
        Assert.Equal(BillingStatuses.Active, (await factory.Account(account.PracticeId)).Status);

        var rows = await factory.WithDb(db => db.StripeEvents.Where(x => x.EventId == e.Id).ToListAsync());
        var row = Assert.Single(rows);
        Assert.NotNull(row.ProcessedUtc);
        Assert.Equal(1, await factory.WithDb(db => db.KavaniiOutbox.CountAsync(o => o.PracticeId == account.PracticeId)));
    }

    [Fact]
    public async Task Invoice_payment_failed_is_past_due_and_invoice_paid_is_active()
    {
        var account = await Customer(BillingStatuses.Active);
        await Post(new StripeWebhookEvent(NewId("evt"), "invoice.payment_failed", account.StripeCustomerId, null, null, null));
        Assert.Equal(BillingStatuses.PastDue, (await factory.Account(account.PracticeId)).Status);

        await Post(new StripeWebhookEvent(NewId("evt"), "invoice.paid", account.StripeCustomerId, null, null, null));
        Assert.Equal(BillingStatuses.Active, (await factory.Account(account.PracticeId)).Status);
    }

    [Fact]
    public async Task The_zero_dollar_invoice_at_the_start_of_a_trial_doesnt_end_the_trial()
    {
        var account = await factory.SeedAccount(a =>
        {
            a.StripeCustomerId = NewId("cus");
            a.TrialEndsUtc = DateTime.UtcNow.AddDays(9);
        });
        await Post(new StripeWebhookEvent(NewId("evt"), "invoice.paid", account.StripeCustomerId, null, null, null));
        Assert.Equal(BillingStatuses.Trial, (await factory.Account(account.PracticeId)).Status);
    }

    [Fact]
    public async Task An_unknown_customer_is_ignored_safely()
    {
        var before = await factory.WithDb(db => db.BillingAccounts.CountAsync());
        var e = new StripeWebhookEvent(NewId("evt"), "invoice.payment_failed", NewId("cus"), NewId("sub"), null, null);
        var response = await Post(e);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var row = await factory.WithDb(db => db.StripeEvents.SingleAsync(x => x.EventId == e.Id));
        Assert.StartsWith("Ignored", row.Outcome);
        Assert.Equal(before, await factory.WithDb(db => db.BillingAccounts.CountAsync()));
    }

    [Fact]
    public async Task Checkout_completed_links_the_customer_by_practice_id_and_records_the_payment_method()
    {
        var account = await factory.SeedAccount(a => a.TrialEndsUtc = DateTime.UtcNow.AddDays(-1));
        var customer = NewId("cus");
        var subscription = NewId("sub");
        factory.Stripe.Subscriptions[subscription] = Subscription(subscription, customer, "active", "KAV102", "month",
            paymentMethod: "pm_becs_1", practiceId: account.PracticeId);
        factory.Stripe.PaymentMethods["pm_becs_1"] = new PaymentMethodInfo("au_becs_debit", "Direct debit, account ending 3456");

        var response = await Post(new StripeWebhookEvent(NewId("evt"), "checkout.session.completed", customer,
            subscription, account.PracticeId, null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var saved = await factory.Account(account.PracticeId);
        Assert.Equal(customer, saved.StripeCustomerId);
        Assert.Equal(subscription, saved.StripeSubscriptionId);
        Assert.Equal(BillingStatuses.Active, saved.Status);
        Assert.Equal("au_becs_debit", saved.PaymentMethodType);
        Assert.Equal("Direct debit, account ending 3456", saved.PaymentMethodLabel);
        Assert.True(await factory.WithDb(db => db.KavaniiOutbox.AnyAsync(o => o.PracticeId == account.PracticeId)));
    }

    [Fact]
    public async Task Practice_id_metadata_cant_move_a_practice_that_already_has_another_customer()
    {
        var account = await Customer(BillingStatuses.Active);
        await Post(new StripeWebhookEvent(NewId("evt"), "invoice.payment_failed", NewId("cus"), null,
            account.PracticeId, null));
        Assert.Equal(BillingStatuses.Active, (await factory.Account(account.PracticeId)).Status);
    }

    [Fact]
    public async Task A_bad_signature_is_400_and_audited()
    {
        var response = await Post("{}", signature: "bad");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e =>
            e.Action == BillingAuditActions.Webhook && e.Status == "failure")));
    }

    [Fact]
    public async Task Repeated_bad_signatures_from_one_address_are_audited_once()
    {
        using var isolated = new BackOfficeFactory();
        var client = isolated.Client(withHeader: false);
        for (var i = 0; i < 4; i++)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/stripe") { Content = new StringContent("{}") };
            request.Headers.Add("Stripe-Signature", "bad");
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(request)).StatusCode);
        }
        Assert.Equal(1, await isolated.WithDb(db => db.AuditEvents.CountAsync(e =>
            e.Action == BillingAuditActions.Webhook && e.Status == "failure")));
    }

    [Fact]
    public async Task A_body_over_256_kb_is_refused()
    {
        var response = await Post(new string('x', 256 * 1024 + 10));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task The_webhook_isnt_held_to_the_sign_in_limit()
    {
        using var limited = new BackOfficeFactory();
        limited.Settings["RateLimiting:AuthPermitsPerMinute"] = "1";
        var client = limited.Client(withHeader: false);
        for (var i = 0; i < 5; i++)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/stripe")
            {
                Content = new StringContent(FakeStripeGateway.EventBody(
                    new StripeWebhookEvent(NewId("evt"), "ping", null, null, null, null))),
            };
            request.Headers.Add("Stripe-Signature", "t=1,v1=fake");
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(request)).StatusCode);
        }
    }
}

public sealed class KavaniiOutboxTests
{
    private static BackOfficeFactory Factory(StubKavanii kavanii)
    {
        var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        return factory;
    }

    private static async Task<OutboxRunResult> SendDue(BackOfficeFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<KavaniiOutboxSender>().SendDueAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_failed_push_waits_and_retries_then_is_marked_sent()
    {
        var kavanii = new StubKavanii();
        kavanii.PutResults.Enqueue(HttpStatusCode.ServiceUnavailable);
        kavanii.PutResults.Enqueue(HttpStatusCode.InternalServerError);
        using var factory = Factory(kavanii);
        var account = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.CurrentPeriodEndUtc = new DateTime(2027, 1, 14, 0, 0, 0, DateTimeKind.Utc);
        });
        await factory.WithDb(async db =>
        {
            db.KavaniiOutbox.Add(new KavaniiOutbox
            {
                PracticeId = account.PracticeId,
                PayloadJson = JsonSerializer.Serialize(BillingService.PayloadFor(account), BillingService.PayloadJson),
                NextAttemptUtc = DateTime.UtcNow.AddSeconds(-1),
                CreatedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });

        // Try 1 fails: waits 30 seconds.
        Assert.Equal(new OutboxRunResult(0, 1), await SendDue(factory));
        var row = await factory.WithDb(db => db.KavaniiOutbox.SingleAsync(o => o.PracticeId == account.PracticeId));
        Assert.Equal(1, row.Attempts);
        Assert.NotNull(row.LastError);
        Assert.Null(row.SentUtc);
        Assert.InRange((row.NextAttemptUtc - row.LastAttemptUtc!.Value).TotalSeconds, 29, 31);

        // Not due yet: nothing is sent.
        Assert.Equal(new OutboxRunResult(0, 0), await SendDue(factory));

        // Try 2 fails: waits 60 seconds.
        await MakeDue(factory, row.Id);
        Assert.Equal(new OutboxRunResult(0, 1), await SendDue(factory));
        row = await factory.WithDb(db => db.KavaniiOutbox.SingleAsync(o => o.Id == row.Id));
        Assert.Equal(2, row.Attempts);
        Assert.InRange((row.NextAttemptUtc - row.LastAttemptUtc!.Value).TotalSeconds, 59, 61);

        // Try 3 works.
        await MakeDue(factory, row.Id);
        Assert.Equal(new OutboxRunResult(1, 0), await SendDue(factory));
        row = await factory.WithDb(db => db.KavaniiOutbox.SingleAsync(o => o.Id == row.Id));
        Assert.NotNull(row.SentUtc);
        Assert.Null(row.LastError);
        Assert.Equal(3, row.Attempts);

        Assert.Equal(3, kavanii.Puts.Count);
        var (path, body, bearer) = kavanii.Puts.Last();
        Assert.Equal($"/service/v1/practices/{account.PracticeId}/subscription", path);
        Assert.Equal("kavanii-token", bearer);
        Assert.Equal("active", body.GetProperty("status").GetString());
        Assert.Equal("KAV102", body.GetProperty("planCode").GetString());
        Assert.Equal(5, body.GetProperty("places").GetInt32());
        Assert.Equal("2027-01-14T00:00:00Z", body.GetProperty("currentPeriodEnd").GetString());

        // Already sent: nothing more goes.
        await SendDue(factory);
        Assert.Equal(3, kavanii.Puts.Count);

        // The account page shows when Kavanii was updated.
        var billing = await factory.SignedInClient(Kavanii.BackOffice.Api.Data.StaffRole.Billing);
        var detail = await billing.GetFromJsonAsync<JsonElement>($"/api/billing/accounts/{account.Id}");
        Assert.Equal("sent", detail.GetProperty("kavaniiPush").GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.String, detail.GetProperty("kavaniiPush").GetProperty("sentUtc").ValueKind);
    }

    [Fact]
    public async Task A_newer_state_replaces_an_undelivered_one()
    {
        using var factory = Factory(new StubKavanii());
        var account = await factory.SeedAccount();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var billing = scope.ServiceProvider.GetRequiredService<BillingService>();
            var db = scope.ServiceProvider.GetRequiredService<Kavanii.BackOffice.Api.Data.BackOfficeDbContext>();
            var tracked = await db.BillingAccounts.SingleAsync(a => a.Id == account.Id);
            await billing.EnqueuePushAsync(tracked, CancellationToken.None);
            await db.SaveChangesAsync();
            tracked.Status = BillingStatuses.Active;
            await billing.EnqueuePushAsync(tracked, CancellationToken.None);
            await db.SaveChangesAsync();
        }
        var rows = await factory.WithDb(db => db.KavaniiOutbox.Where(o => o.PracticeId == account.PracticeId).ToListAsync());
        Assert.Contains("\"status\":\"active\"", Assert.Single(rows).PayloadJson);
    }

    [Fact]
    public async Task A_failing_push_shows_the_last_error_on_the_account_page()
    {
        var kavanii = new StubKavanii();
        kavanii.PutResults.Enqueue(HttpStatusCode.NotFound);
        using var factory = Factory(kavanii);
        var account = await factory.SeedAccount();
        var billing = await factory.SignedInClient(Kavanii.BackOffice.Api.Data.StaffRole.Billing);
        await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/extend-trial",
            new { trialEndsUtc = DateTime.UtcNow.AddDays(20) });
        await SendDue(factory);

        var push = (await billing.GetFromJsonAsync<JsonElement>($"/api/billing/accounts/{account.Id}")).GetProperty("kavaniiPush");
        Assert.Equal("failing", push.GetProperty("state").GetString());
        Assert.Equal("Kavanii couldn't find that.", push.GetProperty("lastError").GetString());
    }

    private static Task MakeDue(BackOfficeFactory factory, long id) => factory.WithDb(async db =>
    {
        var row = await db.KavaniiOutbox.SingleAsync(o => o.Id == id);
        row.NextAttemptUtc = DateTime.UtcNow.AddSeconds(-1);
        return await db.SaveChangesAsync();
    });
}

public sealed class KavaniiSyncTests
{
    [Fact]
    public async Task Sync_creates_accounts_from_every_page_and_never_duplicates()
    {
        var trialEnd = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);
        var kavanii = new StubKavanii { PageSize = 2 };
        var first = Guid.NewGuid();
        kavanii.Practices.Add(new StubKavanii.Practice(first, "City Physio", "trial", trialEnd, "KAV101", 1));
        kavanii.Practices.Add(new StubKavanii.Practice(Guid.NewGuid(), "Harbour Chiro", "active", null, "KAV105", 8));
        kavanii.Practices.Add(new StubKavanii.Practice(Guid.NewGuid(), "Hills Psychology", "trial_expired"));

        using var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        var billing = await factory.SignedInClient(Kavanii.BackOffice.Api.Data.StaffRole.Billing);

        var run = await billing.PostAsync("/api/billing/sync-kavanii", null);
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        var result = await run.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, result.GetProperty("seen").GetInt32());
        Assert.Equal(3, result.GetProperty("created").GetInt32());
        Assert.Contains("GET /service/v1/practices?page=2&pageSize=100", kavanii.Requests);

        var city = await factory.Account(first);
        Assert.Equal("City Physio", city.PracticeName);
        Assert.Equal(BillingStatuses.Trial, city.Status);
        Assert.Equal(trialEnd, city.TrialEndsUtc);
        Assert.Equal("KAV101", city.PlanCode);
        Assert.NotNull(city.LastKavaniiSyncUtc);
        var all = await factory.WithDb(db => db.BillingAccounts.AsNoTracking().ToListAsync());
        Assert.Equal(BillingStatuses.Active, all.Single(a => a.PracticeName == "Harbour Chiro").Status);
        Assert.Equal(8, all.Single(a => a.PracticeName == "Harbour Chiro").Places);
        Assert.Equal(BillingStatuses.TrialExpired, all.Single(a => a.PracticeName == "Hills Psychology").Status);

        // Second run: a rename is picked up, nothing is duplicated, status isn't overwritten.
        await factory.WithDb(async db =>
        {
            (await db.BillingAccounts.SingleAsync(a => a.PracticeId == first)).Status = BillingStatuses.Active;
            return await db.SaveChangesAsync();
        });
        kavanii.Practices[0] = kavanii.Practices[0] with { Name = "City Physio & Pilates" };
        var again = await (await billing.PostAsync("/api/billing/sync-kavanii", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, again.GetProperty("created").GetInt32());
        Assert.Equal(1, again.GetProperty("renamed").GetInt32());
        Assert.Equal(3, await factory.WithDb(db => db.BillingAccounts.CountAsync()));
        city = await factory.Account(first);
        Assert.Equal("City Physio & Pilates", city.PracticeName);
        Assert.Equal(BillingStatuses.Active, city.Status);

        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == BillingAuditActions.KavaniiSync)));
    }

    [Fact]
    public async Task Sync_now_without_a_kavanii_connection_is_a_plain_503()
    {
        using var factory = new BackOfficeFactory();
        var billing = await factory.SignedInClient(Kavanii.BackOffice.Api.Data.StaffRole.Billing);
        var response = await billing.PostAsync("/api/billing/sync-kavanii", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}
