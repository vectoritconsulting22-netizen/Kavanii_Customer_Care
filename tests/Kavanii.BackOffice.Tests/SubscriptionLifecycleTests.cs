using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Pricing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Contract 7 (v4): the 11 statuses and their rules, with no database or network.</summary>
public sealed class SubscriptionLifecycleRuleTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);

    private static BillingAccount Account(string status, Action<BillingAccount>? change = null)
    {
        var a = new BillingAccount
        {
            PracticeName = "Rule Physio", Status = status, StatusChangedUtc = Now.AddDays(-1), UpdatedUtc = Now.AddDays(-1),
            CreatedUtc = Now.AddDays(-60),
        };
        change?.Invoke(a);
        return a;
    }

    [Fact]
    public void There_are_eleven_statuses_each_with_a_plain_label()
    {
        Assert.Equal(11, BillingStatuses.All.Length);
        foreach (var s in BillingStatuses.All)
        {
            var label = BillingStatuses.Label(s);
            Assert.False(string.IsNullOrWhiteSpace(label));
            Assert.DoesNotContain("_", label);
        }
        Assert.Equal("Last days to pay", BillingStatuses.Label(BillingStatuses.GracePeriod));
    }

    [Theory]
    [InlineData("live", "active")]
    [InlineData("Active", "active")]
    [InlineData("canceled", "cancelled")]
    [InlineData("expired", "cancelled")]
    [InlineData("non_renewing", "cancellation_scheduled")]
    [InlineData("in_trial", "trial")]
    [InlineData("dunning", "past_due")]
    [InlineData("unpaid", "grace_period")]
    [InlineData("trial_extended", "trial_extended")]
    [InlineData("pending_activation", "pending_activation")]
    [InlineData("reactivated", "reactivated")]
    [InlineData("suspended", "suspended")]
    [InlineData("something new", "trial")]
    public void Old_and_new_words_map_to_the_eleven(string word, string expected) =>
        Assert.Equal(expected, BillingStatuses.FromKavanii(word));

    [Theory]
    [InlineData("trialing", "trial", false, "trial")]
    [InlineData("trialing", "trial_extended", false, "trial_extended")]
    [InlineData("active", "trial", false, "active")]
    [InlineData("active", "active", true, "cancellation_scheduled")]
    [InlineData("active", "suspended", false, "reactivated")]
    [InlineData("active", "cancelled", false, "reactivated")]
    [InlineData("active", "reactivated", false, "reactivated")]
    [InlineData("active", "past_due", false, "active")]
    [InlineData("past_due", "active", false, "past_due")]
    [InlineData("past_due", "grace_period", false, "grace_period")]
    [InlineData("past_due", "suspended", false, "suspended")]
    [InlineData("unpaid", "past_due", false, "grace_period")]
    [InlineData("unpaid", "suspended", false, "suspended")]
    [InlineData("canceled", "active", false, "cancelled")]
    [InlineData("incomplete", "trial", false, null)]
    public void Stripe_status_maps_without_going_backwards(string stripe, string current, bool cancelAtEnd, string? expected) =>
        Assert.Equal(expected, BillingStatuses.FromStripe(stripe, current, cancelAtEnd));

    [Fact]
    public void A_trial_past_its_end_with_no_plan_expires()
    {
        foreach (var status in BillingStatuses.TrialStatuses)
        {
            var a = Account(status, x => x.TrialEndsUtc = Now.AddHours(-1));
            Assert.Equal(BillingStatuses.TrialExpired, SubscriptionLifecycleJob.Next(a, Now, 7, 14)?.Status);
        }
        // Still running, or already on a Stripe subscription (Stripe ends that trial itself).
        Assert.Null(SubscriptionLifecycleJob.Next(Account(BillingStatuses.Trial, x => x.TrialEndsUtc = Now.AddDays(1)), Now, 7, 14));
        Assert.Null(SubscriptionLifecycleJob.Next(Account(BillingStatuses.Trial, x =>
        {
            x.TrialEndsUtc = Now.AddDays(-1);
            x.StripeSubscriptionId = "sub_1";
        }), Now, 7, 14));
    }

    [Fact]
    public void Past_due_moves_to_grace_only_after_the_retry_days()
    {
        Assert.Null(SubscriptionLifecycleJob.Next(Account(BillingStatuses.PastDue, x => x.StatusChangedUtc = Now.AddDays(-13)), Now, 7, 14));
        var next = SubscriptionLifecycleJob.Next(Account(BillingStatuses.PastDue, x => x.StatusChangedUtc = Now.AddDays(-14)), Now, 7, 14);
        Assert.Equal(BillingStatuses.GracePeriod, next?.Status);
        Assert.Contains("7 days", next?.Reason);
    }

    [Fact]
    public void Grace_ends_in_suspension_and_cancellation_at_period_end_ends_in_cancelled()
    {
        Assert.Null(SubscriptionLifecycleJob.Next(Account(BillingStatuses.GracePeriod, x => x.GraceEndsUtc = Now.AddDays(1)), Now, 7, 14));
        Assert.Equal(BillingStatuses.Suspended,
            SubscriptionLifecycleJob.Next(Account(BillingStatuses.GracePeriod, x => x.GraceEndsUtc = Now.AddMinutes(-1)), Now, 7, 14)?.Status);
        // No end date kept: counted from when grace began.
        Assert.Equal(BillingStatuses.Suspended,
            SubscriptionLifecycleJob.Next(Account(BillingStatuses.GracePeriod, x => x.StatusChangedUtc = Now.AddDays(-8)), Now, 7, 14)?.Status);

        Assert.Null(SubscriptionLifecycleJob.Next(Account(BillingStatuses.CancellationScheduled, x => x.CurrentPeriodEndUtc = Now.AddDays(3)), Now, 7, 14));
        Assert.Equal(BillingStatuses.Cancelled, SubscriptionLifecycleJob.Next(
            Account(BillingStatuses.CancellationScheduled, x => x.CurrentPeriodEndUtc = Now.AddMinutes(-1)), Now, 7, 14)?.Status);
    }

    [Fact]
    public void Reactivated_becomes_active_after_thirty_days()
    {
        Assert.Null(SubscriptionLifecycleJob.Next(Account(BillingStatuses.Reactivated, x => x.StatusChangedUtc = Now.AddDays(-29)), Now, 7, 14));
        Assert.Equal(BillingStatuses.Active,
            SubscriptionLifecycleJob.Next(Account(BillingStatuses.Reactivated, x => x.StatusChangedUtc = Now.AddDays(-30)), Now, 7, 14)?.Status);
        Assert.Equal(BillingStatuses.CancellationScheduled, SubscriptionLifecycleJob.Next(Account(BillingStatuses.Reactivated, x =>
        {
            x.StatusChangedUtc = Now.AddDays(-31);
            x.CancelAtPeriodEnd = true;
        }), Now, 7, 14)?.Status);
        Assert.Null(SubscriptionLifecycleJob.Next(Account(BillingStatuses.Active), Now, 7, 14));
        Assert.Null(SubscriptionLifecycleJob.Next(Account(BillingStatuses.Suspended), Now, 7, 14));
    }

    [Theory]
    [InlineData(14, 7, 1000, 30, null)]
    [InlineData(1, 0, 0, 7, null)]
    [InlineData(90, 60, 100000, 365, null)]
    [InlineData(0, null, null, null, "Trial length")]
    [InlineData(91, null, null, null, "Trial length")]
    [InlineData(null, -1, null, null, "grace")]
    [InlineData(null, 61, null, null, "grace")]
    [InlineData(null, null, -1, null, "AI credits")]
    [InlineData(null, null, 100001, null, "AI credits")]
    [InlineData(null, null, null, 6, "Unused trials")]
    [InlineData(null, null, null, 366, "Unused trials")]
    public void Policy_ranges_follow_the_contract(int? trial, int? grace, int? credits, int? retention, string? error)
    {
        var message = SubscriptionPolicyService.Check(trial, grace, credits, retention);
        if (error is null) Assert.Null(message);
        else Assert.Contains(error, message);
    }

    [Fact]
    public void Policy_defaults_are_the_platform_owner_decisions()
    {
        var d = PricingPolicies.Defaults;
        Assert.Equal(14, d.TrialDays);
        Assert.Equal(7, d.GraceDays);
        Assert.Equal(1000, d.TrialAiCredits);
        Assert.Equal(30, d.UnusedTrialRetentionDays);
    }

    [Theory]
    [InlineData("51 824 753 556", "", "", "51824753556", null)]
    [InlineData("51824753557", "", "", null, "ABN")]
    [InlineData("1234", "", "", null, "ABN")]
    [InlineData("", "  1 Main St \r\n\r\n Sydney NSW 2000 ", "accounts@clinic.example.com", null, null)]
    [InlineData("", "", "not an email", null, "email")]
    [InlineData("", "", "a@b", null, "email")]
    public void Billing_details_are_checked(string abn, string address, string email, string? cleanAbn, string? error)
    {
        var (savedAbn, savedAddress, savedEmail, message) =
            LifecycleStaffEndpoints.CheckBillingDetails(new BillingDetailsRequest(abn, address, email));
        if (error is not null)
        {
            Assert.Contains(error, message);
            return;
        }
        Assert.Null(message);
        Assert.Equal(cleanAbn, savedAbn);
        if (address.Trim().Length > 0) Assert.Equal("1 Main St\nSydney NSW 2000", savedAddress);
        if (email.Length > 0) Assert.Equal(email, savedEmail);
    }

    [Fact]
    public void Reconciliation_compares_status_plan_and_period_end()
    {
        // Copies: Plan.Seed is what every new database is seeded with, so it must not be changed.
        var plans = Plan.Seed.Select(p => new Plan
        {
            Code = p.Code, Name = p.Name, Practitioners = p.Practitioners, MonthlyExGstCents = p.MonthlyExGstCents,
            AnnualExGstCents = p.AnnualExGstCents, StripeMonthlyPriceId = $"price_{p.Code}_month", StripeAnnualPriceId = $"price_{p.Code}_year",
        }).ToList();
        var end = new DateTime(2027, 1, 14, 0, 0, 0, DateTimeKind.Utc);
        var a = Account(BillingStatuses.Active, x =>
        {
            x.PlanCode = "KAV102";
            x.Interval = BillingIntervals.Month;
            x.CurrentPeriodEndUtc = end;
            x.StripeSubscriptionId = "sub_abcdefgh1234";
        });
        StripeSubscriptionInfo Sub(string status = "active", string price = "price_KAV102_month", DateTime? periodEnd = null, bool cancel = false) =>
            new("sub_abcdefgh1234", "cus_1", status, price, null, null, periodEnd ?? end.AddMinutes(30), null, cancel, null, null);

        Assert.Empty(StripeReconciliation.Compare(a, Sub(), plans));

        var found = StripeReconciliation.Compare(a, Sub("past_due", "price_KAV105_year", end.AddDays(30)), plans);
        Assert.Equal([StripeMismatchFields.Status, StripeMismatchFields.Plan, StripeMismatchFields.PeriodEnd], found.Select(f => f.Field));
        Assert.Equal("Paying", found[0].Ours);
        Assert.Contains("Payment overdue", found[0].Theirs);
        Assert.Equal("KAV102, monthly", found[1].Ours);
        Assert.Equal("KAV105, annual", found[1].Theirs);

        // Stripe ending at the period end while the Back Office thinks it renews.
        Assert.Equal(StripeMismatchFields.Status, Assert.Single(StripeReconciliation.Compare(a, Sub(cancel: true), plans)).Field);

        var missing = Assert.Single(StripeReconciliation.Compare(a, null, plans));
        Assert.Equal(StripeMismatchFields.Subscription, missing.Field);
        Assert.Equal("sub_…1234", missing.Ours);
    }
}

/// <summary>Contract 7 (v4) end to end: the job, the webhook, the Stripe check, the policy, trial credits and billing details.</summary>
public sealed class SubscriptionLifecycleTests
{
    private static string NewId(string prefix) => $"{prefix}_{Guid.NewGuid():N}";

    private static BackOfficeFactory Factory(StubKavanii? kavanii = null)
    {
        var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        if (kavanii is not null)
        {
            factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
            factory.Settings["Kavanii:ClientId"] = "backoffice";
            factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        }
        return factory;
    }

    private static async Task<T> InScope<T>(BackOfficeFactory factory, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private static Task<HttpResponseMessage> PostEvent(BackOfficeFactory factory, StripeWebhookEvent e)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/stripe")
        {
            Content = new StringContent(FakeStripeGateway.EventBody(e), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Stripe-Signature", "t=1,v1=fake");
        return factory.Client(withHeader: false).SendAsync(request);
    }

    private static Task<List<SubscriptionChange>> History(BackOfficeFactory factory, Guid accountId) =>
        factory.WithDb(db => db.SubscriptionChanges.Where(c => c.AccountId == accountId).OrderBy(c => c.Id).ToListAsync());

    // ---------- Lifecycle job ----------

    [Fact]
    public async Task The_job_moves_accounts_on_by_date_pushes_each_change_and_records_why()
    {
        using var factory = Factory();
        var now = DateTime.UtcNow;
        var trial = await factory.SeedAccount(a => a.TrialEndsUtc = now.AddDays(-1));
        var paidTrial = await factory.SeedAccount(a =>
        {
            a.TrialEndsUtc = now.AddDays(-1);
            a.StripeSubscriptionId = NewId("sub");
        });
        var pastDue = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.PastDue;
            a.StatusChangedUtc = now.AddDays(-15);
            a.StripeCustomerId = "cus_pastdue";
        });
        var grace = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.GracePeriod;
            a.GraceEndsUtc = now.AddHours(-1);
        });
        var cancelling = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.CancellationScheduled;
            a.CancelAtPeriodEnd = true;
            a.CurrentPeriodEndUtc = now.AddHours(-2);
        });
        var back = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Reactivated;
            a.StatusChangedUtc = now.AddDays(-31);
        });
        var fine = await factory.SeedAccount(a => a.Status = BillingStatuses.Active);

        var result = await InScope(factory, sp => sp.GetRequiredService<SubscriptionLifecycleJob>().RunAsync(CancellationToken.None));
        Assert.Equal(5, result.Changes.Count);

        Assert.Equal(BillingStatuses.TrialExpired, (await factory.Account(trial.PracticeId)).Status);
        Assert.Equal(BillingStatuses.Trial, (await factory.Account(paidTrial.PracticeId)).Status);
        var p = await factory.Account(pastDue.PracticeId);
        Assert.Equal(BillingStatuses.GracePeriod, p.Status);
        Assert.NotNull(p.GraceEndsUtc);
        Assert.InRange(p.GraceEndsUtc!.Value, now.AddDays(7).AddMinutes(-5), now.AddDays(7).AddMinutes(5));
        Assert.Equal(BillingStatuses.Suspended, (await factory.Account(grace.PracticeId)).Status);
        var c = await factory.Account(cancelling.PracticeId);
        Assert.Equal(BillingStatuses.Cancelled, c.Status);
        Assert.NotNull(c.CancelledUtc);
        Assert.Equal(BillingStatuses.Active, (await factory.Account(back.PracticeId)).Status);
        Assert.Equal(BillingStatuses.Active, (await factory.Account(fine.PracticeId)).Status);

        // Each change goes to Kavanii with graceEndsAt and the Stripe customer id (contract 7.2).
        var push = await factory.WithDb(db => db.KavaniiOutbox.SingleAsync(o => o.PracticeId == pastDue.PracticeId));
        var body = JsonDocument.Parse(push.PayloadJson).RootElement;
        Assert.Equal("grace_period", body.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, body.GetProperty("graceEndsAt").ValueKind);
        Assert.Equal("cus_pastdue", body.GetProperty("stripeCustomerId").GetString());
        Assert.Equal(5, await factory.WithDb(db => db.KavaniiOutbox.CountAsync()));

        // History: who and why.
        var change = (await History(factory, pastDue.Id)).Last();
        Assert.Equal(SubscriptionChangeFields.Status, change.Field);
        Assert.Equal(BillingStatuses.PastDue, change.OldValue);
        Assert.Equal(BillingStatuses.GracePeriod, change.NewValue);
        Assert.Equal(SubscriptionChangeActors.Job, change.ChangedBy);
        Assert.Contains("payment retries", change.Reason);

        // A second run changes nothing.
        var again = await InScope(factory, sp => sp.GetRequiredService<SubscriptionLifecycleJob>().RunAsync(CancellationToken.None));
        Assert.Empty(again.Changes);
    }

    [Fact]
    public async Task Grace_outside_grace_period_is_not_sent_and_policy_grace_days_are_used()
    {
        using var factory = Factory();
        await factory.WithDb(async db =>
        {
            db.BillingSettings.Add(new BillingSetting { Key = PricingPolicies.GraceDays, Value = "3", UpdatedUtc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        var a = await factory.SeedAccount(x =>
        {
            x.Status = BillingStatuses.PastDue;
            x.StatusChangedUtc = DateTime.UtcNow.AddDays(-20);
        });
        await InScope(factory, sp => sp.GetRequiredService<SubscriptionLifecycleJob>().RunAsync(CancellationToken.None));
        var saved = await factory.Account(a.PracticeId);
        Assert.InRange(saved.GraceEndsUtc!.Value, DateTime.UtcNow.AddDays(3).AddMinutes(-5), DateTime.UtcNow.AddDays(3).AddMinutes(5));

        Assert.Null(BillingService.PayloadFor(new BillingAccount { Status = BillingStatuses.Active, GraceEndsUtc = DateTime.UtcNow }).GraceEndsAt);
    }

    // ---------- Webhook ----------

    [Fact]
    public async Task An_older_stripe_event_arriving_late_does_not_roll_the_status_back()
    {
        using var factory = Factory();
        var account = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.PastDue;
            a.StripeCustomerId = NewId("cus");
            a.StripeSubscriptionId = NewId("sub");
        });
        var t = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        StripeSubscriptionInfo Sub(string status) => new(account.StripeSubscriptionId!, account.StripeCustomerId!, status,
            "price_KAV102_month", "KAV102", "month", DateTime.UtcNow.AddDays(30), null, false, null, null);

        var newer = new StripeWebhookEvent(NewId("evt"), "customer.subscription.updated", account.StripeCustomerId,
            account.StripeSubscriptionId, null, Sub("active"), Created: t.AddMinutes(5));
        var older = new StripeWebhookEvent(NewId("evt"), "customer.subscription.updated", account.StripeCustomerId,
            account.StripeSubscriptionId, null, Sub("past_due"), Created: t);

        Assert.Equal(HttpStatusCode.OK, (await PostEvent(factory, newer)).StatusCode);
        Assert.Equal(BillingStatuses.Active, (await factory.Account(account.PracticeId)).Status);

        Assert.Equal(HttpStatusCode.OK, (await PostEvent(factory, older)).StatusCode);
        var saved = await factory.Account(account.PracticeId);
        Assert.Equal(BillingStatuses.Active, saved.Status);
        Assert.Equal(t.AddMinutes(5), saved.LastStripeEventUtc);
        var outcome = await factory.WithDb(db => db.StripeEvents.SingleAsync(e => e.EventId == older.Id));
        Assert.StartsWith("Ignored: this event", outcome.Outcome);

        // The same event id again is handled once.
        var replay = await (await PostEvent(factory, newer)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(replay.GetProperty("duplicate").GetBoolean());

        // A later event still applies.
        var latest = older with { Id = NewId("evt"), Created = t.AddMinutes(10) };
        await PostEvent(factory, latest);
        Assert.Equal(BillingStatuses.PastDue, (await factory.Account(account.PracticeId)).Status);

        var history = await History(factory, account.Id);
        Assert.Contains(history, h => h.ChangedBy == SubscriptionChangeActors.Stripe && h.NewValue == BillingStatuses.Active &&
                                      h.Reason!.Contains("active"));
    }

    [Fact]
    public async Task Retries_done_starts_grace_and_paying_after_suspension_is_reactivated()
    {
        using var factory = Factory();
        var account = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.PastDue;
            a.StripeCustomerId = NewId("cus");
            a.StripeSubscriptionId = NewId("sub");
        });
        var unpaid = new StripeWebhookEvent(NewId("evt"), "customer.subscription.updated", account.StripeCustomerId,
            account.StripeSubscriptionId, null, new StripeSubscriptionInfo(account.StripeSubscriptionId!, account.StripeCustomerId!,
                "unpaid", "price_KAV102_month", "KAV102", "month", DateTime.UtcNow.AddDays(30), null, false, null, null));
        await PostEvent(factory, unpaid);
        var saved = await factory.Account(account.PracticeId);
        Assert.Equal(BillingStatuses.GracePeriod, saved.Status);
        Assert.NotNull(saved.GraceEndsUtc);

        // Another failed retry doesn't move it back to past_due.
        await PostEvent(factory, new StripeWebhookEvent(NewId("evt"), "invoice.payment_failed", account.StripeCustomerId,
            account.StripeSubscriptionId, null, null));
        Assert.Equal(BillingStatuses.GracePeriod, (await factory.Account(account.PracticeId)).Status);

        await factory.WithDb(async db =>
        {
            (await db.BillingAccounts.SingleAsync(a => a.Id == account.Id)).Status = BillingStatuses.Suspended;
            return await db.SaveChangesAsync();
        });
        await PostEvent(factory, new StripeWebhookEvent(NewId("evt"), "invoice.paid", account.StripeCustomerId,
            account.StripeSubscriptionId, null, null));
        saved = await factory.Account(account.PracticeId);
        Assert.Equal(BillingStatuses.Reactivated, saved.Status);
        Assert.Null(saved.GraceEndsUtc);
        var push = await factory.WithDb(db => db.KavaniiOutbox.SingleAsync(o => o.PracticeId == account.PracticeId && o.SentUtc == null));
        Assert.Contains("\"status\":\"reactivated\"", push.PayloadJson);
    }

    // ---------- History ----------

    [Fact]
    public async Task Extend_trial_sets_trial_extended_and_the_account_page_shows_who_did_it()
    {
        using var factory = Factory();
        var account = await factory.SeedAccount();
        var billing = await factory.SignedInClient(StaffRole.Billing);

        var response = await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/extend-trial",
            new { trialEndsUtc = DateTime.UtcNow.AddDays(30) });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("trial_extended", detail.GetProperty("status").GetString());
        Assert.Equal("Trial extended", detail.GetProperty("statusLabel").GetString());

        var history = await billing.GetFromJsonAsync<JsonElement>($"/api/billing/accounts/{account.Id}/history");
        var newest = history.GetProperty("items")[0];
        Assert.Equal("status", newest.GetProperty("field").GetString());
        Assert.Equal("trial", newest.GetProperty("oldValue").GetString());
        Assert.Equal("trial_extended", newest.GetProperty("newValue").GetString());
        Assert.Equal("On trial", newest.GetProperty("oldLabel").GetString());
        Assert.Equal("Test Billing", newest.GetProperty("changedByName").GetString());
        Assert.True(Guid.TryParse(newest.GetProperty("changedBy").GetString(), out _));
        Assert.Contains("Trial extended", newest.GetProperty("reason").GetString());
        // The account's creation is the first entry.
        var first = history.GetProperty("items")[history.GetProperty("items").GetArrayLength() - 1];
        Assert.Equal(JsonValueKind.Null, first.GetProperty("oldValue").ValueKind);

        // A trial_extended trial can be extended again.
        Assert.Equal(HttpStatusCode.OK, (await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/extend-trial",
            new { trialEndsUtc = DateTime.UtcNow.AddDays(40) })).StatusCode);
    }

    [Fact]
    public async Task Plan_changes_are_recorded_in_the_history()
    {
        using var factory = Factory();
        var account = await factory.SeedAccount(a => a.Status = BillingStatuses.Active);
        await factory.WithDb(async db =>
        {
            var a = await db.BillingAccounts.SingleAsync(x => x.Id == account.Id);
            db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Stripe, null, "Test plan move.");
            a.PlanCode = "KAV106";
            return await db.SaveChangesAsync();
        });
        var plan = (await History(factory, account.Id)).Single(h => h.Field == SubscriptionChangeFields.Plan);
        Assert.Equal("KAV102", plan.OldValue);
        Assert.Equal("KAV106", plan.NewValue);
        Assert.Equal(SubscriptionChangeActors.Stripe, plan.ChangedBy);
        Assert.Equal("Test plan move.", plan.Reason);
    }

    // ---------- Stripe check ----------

    [Fact]
    public async Task The_stripe_check_records_differences_once_clears_them_and_never_changes_the_account()
    {
        using var factory = Factory();
        await factory.SeedPlanPrices();
        var end = new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var account = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.StripeCustomerId = NewId("cus");
            a.StripeSubscriptionId = NewId("sub");
            a.CurrentPeriodEndUtc = end;
            a.Interval = BillingIntervals.Month;
        });
        var gone = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.StripeSubscriptionId = NewId("sub");
        });
        var noStripe = await factory.SeedAccount(a => a.Status = BillingStatuses.Active);
        factory.Stripe.Subscriptions[account.StripeSubscriptionId!] = new StripeSubscriptionInfo(account.StripeSubscriptionId!,
            account.StripeCustomerId!, "past_due", "price_KAV102_month", "KAV102", "month", end, null, false, null, account.PracticeId);

        var billing = await factory.SignedInClient(StaffRole.Billing);
        var run = await billing.PostAsync("/api/billing/reconciliation/run", null);
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        var result = await run.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, result.GetProperty("checked").GetInt32());
        Assert.Equal(2, result.GetProperty("new").GetInt32());

        var list = await billing.GetFromJsonAsync<JsonElement>("/api/billing/reconciliation");
        var open = list.GetProperty("open").EnumerateArray().ToList();
        Assert.Equal(2, open.Count);
        var status = open.Single(m => m.GetProperty("accountId").GetGuid() == account.Id);
        Assert.Equal("status", status.GetProperty("field").GetString());
        Assert.Equal("Paying", status.GetProperty("backOfficeValue").GetString());
        Assert.Contains("Payment overdue", status.GetProperty("stripeValue").GetString());
        Assert.Equal("subscription", open.Single(m => m.GetProperty("accountId").GetGuid() == gone.Id).GetProperty("field").GetString());
        Assert.Equal(JsonValueKind.String, list.GetProperty("lastRunUtc").ValueKind);

        // Nothing changed on the account or for Kavanii.
        Assert.Equal(BillingStatuses.Active, (await factory.Account(account.PracticeId)).Status);
        Assert.Equal(0, await factory.WithDb(db => db.KavaniiOutbox.CountAsync()));

        // Running again doesn't duplicate; once they agree the difference closes itself.
        await InScope(factory, sp => sp.GetRequiredService<StripeReconciliation>().RunAsync(CancellationToken.None));
        Assert.Equal(2, await factory.WithDb(db => db.StripeMismatches.CountAsync()));
        factory.Stripe.Subscriptions[account.StripeSubscriptionId!] = factory.Stripe.Subscriptions[account.StripeSubscriptionId!] with { Status = "active" };
        var cleared = await InScope(factory, sp => sp.GetRequiredService<StripeReconciliation>().RunAsync(CancellationToken.None));
        Assert.Equal(1, cleared.Closed);
        var closed = await factory.WithDb(db => db.StripeMismatches.SingleAsync(m => m.AccountId == account.Id));
        Assert.Equal("check", closed.ResolvedBy);

        // Staff mark the other as reviewed, with a note.
        var other = await factory.WithDb(db => db.StripeMismatches.SingleAsync(m => m.AccountId == gone.Id));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await billing.PostAsJsonAsync($"/api/billing/reconciliation/{other.Id}/resolve", new { note = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await billing.PostAsJsonAsync($"/api/billing/reconciliation/{other.Id}/resolve", new { note = "Cancelled in Stripe by mistake; raised a ticket." })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await billing.PostAsJsonAsync($"/api/billing/reconciliation/{other.Id}/resolve", new { note = "again" })).StatusCode);
        list = await billing.GetFromJsonAsync<JsonElement>("/api/billing/reconciliation");
        Assert.Empty(list.GetProperty("open").EnumerateArray());
        Assert.Equal(2, list.GetProperty("recentlyResolved").GetArrayLength());
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == BillingAuditActions.MismatchResolve)));

        // Support can look, not run.
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync("/api/billing/reconciliation")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync("/api/billing/reconciliation/run", null)).StatusCode);
        Assert.Equal(0, (await billing.GetFromJsonAsync<JsonElement>("/api/billing/summary")).GetProperty("openMismatches").GetInt32());
        _ = noStripe;
    }

    [Fact]
    public async Task The_stripe_check_needs_stripe()
    {
        using var factory = Factory();
        factory.Stripe.Configured = false;
        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await billing.PostAsync("/api/billing/reconciliation/run", null)).StatusCode);
    }

    // ---------- Policy ----------

    [Fact]
    public async Task Admin_changes_the_policy_it_is_audited_and_sent_to_kavanii()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var admin = await factory.SignedInClient(StaffRole.Admin);

        var defaults = await admin.GetFromJsonAsync<JsonElement>("/api/billing/policy");
        Assert.Equal(14, defaults.GetProperty("trialDays").GetInt32());
        Assert.Equal(7, defaults.GetProperty("graceDays").GetInt32());
        Assert.Equal(1000, defaults.GetProperty("trialAiCredits").GetInt32());
        Assert.Equal(30, defaults.GetProperty("unusedTrialRetentionDays").GetInt32());

        var put = await admin.PutAsJsonAsync("/api/billing/policy",
            new { trialDays = 21, graceDays = 10, trialAiCredits = 2000, unusedTrialRetentionDays = 60 });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var saved = await put.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(21, saved.GetProperty("trialDays").GetInt32());
        Assert.False(saved.GetProperty("pushPending").GetBoolean());
        Assert.Equal("Sent to Kavanii.", saved.GetProperty("message").GetString());

        var sent = Assert.Single(kavanii.SettingsPuts);
        Assert.Equal(21, sent.GetProperty("trialDays").GetInt32());
        Assert.Equal(10, sent.GetProperty("graceDays").GetInt32());
        Assert.Equal(2000, sent.GetProperty("trialAiCredits").GetInt32());
        Assert.Equal(60, sent.GetProperty("unusedTrialRetentionDays").GetInt32());
        Assert.Equal(4, sent.EnumerateObject().Count());

        var audit = await factory.WithDb(db => db.AuditEvents.SingleAsync(e => e.Action == BillingAuditActions.Policy));
        Assert.Contains("trial 14 to 21 days", audit.Detail);
        Assert.Contains("trial AI credits 1,000 to 2,000", audit.Detail);

        // The same values again: nothing sent, nothing audited.
        await admin.PutAsJsonAsync("/api/billing/policy", new { trialDays = 21 });
        Assert.Single(kavanii.SettingsPuts);

        // Out of range: refused with a plain message.
        var bad = await admin.PutAsJsonAsync("/api/billing/policy", new { trialDays = 91 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("between 1 and 90", (await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/billing/policy", new { unusedTrialRetentionDays = 3 })).StatusCode);

        // Billing staff can see it but not change it.
        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.OK, (await billing.GetAsync("/api/billing/policy")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await billing.PutAsJsonAsync("/api/billing/policy", new { trialDays = 10 })).StatusCode);
    }

    [Fact]
    public async Task A_policy_kavanii_missed_stays_pending_and_is_sent_later_and_daily()
    {
        var kavanii = new StubKavanii();
        kavanii.SettingsResults.Enqueue(HttpStatusCode.ServiceUnavailable);
        using var factory = Factory(kavanii);
        var admin = await factory.SignedInClient(StaffRole.Admin);

        var saved = await (await admin.PutAsJsonAsync("/api/billing/policy", new { graceDays = 5 })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(saved.GetProperty("pushPending").GetBoolean());
        Assert.StartsWith("Saved. Kavanii will get it", saved.GetProperty("message").GetString());
        Assert.Equal("5", await factory.WithDb(async db => (await db.BillingSettings.SingleAsync(s => s.Key == PricingPolicies.GraceDays)).Value));

        // Before the retry time the job waits; after it, the job sends.
        Assert.False(await InScope(factory, sp => sp.GetRequiredService<SubscriptionPolicyService>().PushIfDueAsync(CancellationToken.None)));
        await factory.WithDb(async db =>
        {
            (await db.BillingSettings.SingleAsync(s => s.Key == SubscriptionPolicyService.NextAttemptKey)).Value =
                DateTime.UtcNow.AddMinutes(-1).ToString("O");
            return await db.SaveChangesAsync();
        });
        Assert.True(await InScope(factory, sp => sp.GetRequiredService<SubscriptionPolicyService>().PushIfDueAsync(CancellationToken.None)));
        Assert.Equal(2, kavanii.SettingsPuts.Count);
        Assert.Equal(5, kavanii.SettingsPuts.Last().GetProperty("graceDays").GetInt32());

        // Sent today: not again until a day has passed.
        Assert.False(await InScope(factory, sp => sp.GetRequiredService<SubscriptionPolicyService>().PushIfDueAsync(CancellationToken.None)));
        await factory.WithDb(async db =>
        {
            (await db.BillingSettings.SingleAsync(s => s.Key == SubscriptionPolicyService.LastSentKey)).Value =
                DateTime.UtcNow.AddHours(-25).ToString("O");
            return await db.SaveChangesAsync();
        });
        Assert.True(await InScope(factory, sp => sp.GetRequiredService<SubscriptionPolicyService>().PushIfDueAsync(CancellationToken.None)));
        Assert.Equal(3, kavanii.SettingsPuts.Count);
    }

    [Fact]
    public async Task The_pricing_policy_page_uses_the_contract_ranges_and_sends_kavanii_values()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync("/api/pricing/policies", new { trialDays = 120 })).StatusCode);

        // A change Kavanii doesn't use isn't sent.
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync("/api/pricing/policies", new { includedLocations = 3 })).StatusCode);
        Assert.Empty(kavanii.SettingsPuts);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync("/api/pricing/policies", new { trialAiCredits = 500 })).StatusCode);
        Assert.Equal(500, Assert.Single(kavanii.SettingsPuts).GetProperty("trialAiCredits").GetInt32());
    }

    // ---------- Trial credits ----------

    [Fact]
    public async Task Trial_credits_are_added_once_per_request_and_recorded()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var account = await factory.SeedAccount();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var requestId = Guid.NewGuid();

        var response = await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/trial-credits",
            new { credits = 500, reason = "Trial extension for onboarding", requestId });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Added 500 AI credits. Balance: 1,500.", result.GetProperty("message").GetString());

        var (path, body) = Assert.Single(kavanii.Grants);
        Assert.Equal($"/service/v1/practices/{account.PracticeId}/credits/grant", path);
        Assert.Equal(500, body.GetProperty("credits").GetInt32());
        Assert.Equal("Trial extension for onboarding", body.GetProperty("reason").GetString());
        Assert.Equal($"bo-grant-{requestId:N}", body.GetProperty("reference").GetString());

        // The same request again isn't sent twice.
        var again = await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/trial-credits",
            new { credits = 500, reason = "Trial extension for onboarding", requestId });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Single(kavanii.Grants);

        var grant = await factory.WithDb(db => db.TrialCreditGrants.SingleAsync());
        Assert.Equal(TrialCreditOutcomes.Granted, grant.Outcome);
        Assert.Equal(1500, grant.Balance);
        Assert.Equal("Test Billing", grant.StaffName);
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == BillingAuditActions.TrialCredits)));

        var list = await billing.GetFromJsonAsync<JsonElement>($"/api/billing/accounts/{account.Id}/trial-credits");
        Assert.Equal(1, list.GetProperty("items").GetArrayLength());

        // Admins can add them too.
        var admin = await factory.SignedInClient(StaffRole.Admin);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/trial-credits",
            new { credits = 10, reason = "Webinar" })).StatusCode);
        Assert.Equal(2, kavanii.Grants.Count);
    }

    [Fact]
    public async Task A_practice_not_on_trial_gets_a_plain_message_and_a_failed_send_can_be_retried()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var paying = await factory.SeedAccount(a => a.Status = BillingStatuses.Active);
        kavanii.NotOnTrial[paying.PracticeId] = true;
        var billing = await factory.SignedInClient(StaffRole.Billing);

        var refused = await billing.PostAsJsonAsync($"/api/billing/accounts/{paying.Id}/trial-credits", new { credits = 100, reason = "Goodwill" });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(TrialCreditService.NotOnTrialMessage, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        Assert.Equal(TrialCreditOutcomes.NotOnTrial, (await factory.WithDb(db => db.TrialCreditGrants.SingleAsync())).Outcome);

        // Kavanii down: the same request id is sent again with the same reference.
        var trial = await factory.SeedAccount();
        var requestId = Guid.NewGuid();
        kavanii.GrantResults.Enqueue(HttpStatusCode.ServiceUnavailable);
        var failed = await billing.PostAsJsonAsync($"/api/billing/accounts/{trial.Id}/trial-credits", new { credits = 100, reason = "Demo", requestId });
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        var retry = await billing.PostAsJsonAsync($"/api/billing/accounts/{trial.Id}/trial-credits", new { credits = 100, reason = "Demo", requestId });
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var refs = kavanii.Grants.Skip(1).Select(g => g.Body.GetProperty("reference").GetString()).ToList();
        Assert.Equal(2, refs.Count);
        Assert.Equal(refs[0], refs[1]);
        Assert.Equal(1, await factory.WithDb(db => db.TrialCreditGrants.CountAsync(g => g.AccountId == trial.Id)));
    }

    [Theory]
    [InlineData(0, "Webinar")]
    [InlineData(10001, "Webinar")]
    [InlineData(100, "")]
    [InlineData(100, "   ")]
    public async Task Trial_credits_need_an_amount_in_range_and_a_reason(int credits, string reason)
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var account = await factory.SeedAccount();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/trial-credits", new { credits, reason })).StatusCode);
        Assert.Empty(kavanii.Grants);
    }

    [Fact]
    public async Task Support_cannot_add_trial_credits()
    {
        using var factory = Factory(new StubKavanii());
        var account = await factory.SeedAccount();
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/trial-credits",
            new { credits = 100, reason = "x" })).StatusCode);
    }

    // ---------- Billing details ----------

    [Fact]
    public async Task Billing_details_are_validated_saved_and_audited()
    {
        using var factory = Factory();
        var account = await factory.SeedAccount();
        var billing = await factory.SignedInClient(StaffRole.Billing);

        var badAbn = await billing.PutAsJsonAsync($"/api/billing/accounts/{account.Id}/billing-details", new { abn = "12 345 678 901" });
        Assert.Equal(HttpStatusCode.BadRequest, badAbn.StatusCode);
        Assert.Equal("That ABN isn't valid. Check the 11 digits.", (await badAbn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await billing.PutAsJsonAsync($"/api/billing/accounts/{account.Id}/billing-details", new { billingEmail = "nope" })).StatusCode);

        var ok = await billing.PutAsJsonAsync($"/api/billing/accounts/{account.Id}/billing-details",
            new { abn = "51 824 753 556", billingAddress = "1 Main St\nSydney NSW 2000", billingEmail = "accounts@clinic.example.com" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var detail = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("51824753556", detail.GetProperty("abn").GetString());
        Assert.Equal("accounts@clinic.example.com", detail.GetProperty("billingEmail").GetString());
        var saved = await factory.Account(account.PracticeId);
        Assert.Equal("1 Main St\nSydney NSW 2000", saved.BillingAddress);
        var audit = await factory.WithDb(db => db.AuditEvents.SingleAsync(e => e.Action == BillingAuditActions.BillingDetails));
        Assert.Contains("ABN none to 51824753556", audit.Detail);

        // Blank clears.
        await billing.PutAsJsonAsync($"/api/billing/accounts/{account.Id}/billing-details",
            new { abn = "51824753556", billingAddress = "1 Main St\nSydney NSW 2000", billingEmail = "" });
        Assert.Null((await factory.Account(account.PracticeId)).BillingEmail);

        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await support.PutAsJsonAsync($"/api/billing/accounts/{account.Id}/billing-details", new { abn = "" })).StatusCode);
    }

    // ---------- Pending activation ----------

    [Fact]
    public async Task A_sign_up_waits_for_email_confirmation_then_becomes_a_trial()
    {
        var kavanii = new StubKavanii();
        var practice = Guid.NewGuid();
        kavanii.Practices.Add(new StubKavanii.Practice(practice, "New Physio", "trial", DateTime.UtcNow.AddDays(14)));
        kavanii.OwnerActivated[practice] = false;
        using var factory = Factory(kavanii);
        var billing = await factory.SignedInClient(StaffRole.Billing);

        Assert.Equal(HttpStatusCode.OK, (await billing.PostAsync("/api/billing/sync-kavanii", null)).StatusCode);
        var account = await factory.Account(practice);
        Assert.Equal(BillingStatuses.PendingActivation, account.Status);
        Assert.Equal(SubscriptionChangeActors.Kavanii, Assert.Single(await History(factory, account.Id)).ChangedBy);

        kavanii.OwnerActivated[practice] = true;
        await InScope(factory, sp => sp.GetRequiredService<Kavanii.BackOffice.Api.Trials.TrialActivitySync>().RunAsync(CancellationToken.None));
        account = await factory.Account(practice);
        Assert.Equal(BillingStatuses.Trial, account.Status);
        var push = await factory.WithDb(db => db.KavaniiOutbox.SingleAsync(o => o.PracticeId == practice));
        Assert.Contains("\"status\":\"trial\"", push.PayloadJson);
        Assert.Equal("The owner confirmed their email.", (await History(factory, account.Id)).Last().Reason);
    }

    [Fact]
    public async Task The_trial_still_starts_when_Kavanii_refuses_the_owners_call_for_a_missing_scope()
    {
        var kavanii = new StubKavanii { OwnersForbidden = true };
        var practice = Guid.NewGuid();
        kavanii.Practices.Add(new StubKavanii.Practice(practice, "Scope Physio", "trial", DateTime.UtcNow.AddDays(14)));
        kavanii.OwnerActivated[practice] = false;
        using var factory = Factory(kavanii);
        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.OK, (await billing.PostAsync("/api/billing/sync-kavanii", null)).StatusCode);
        Assert.Equal(BillingStatuses.PendingActivation, (await factory.Account(practice)).Status);

        kavanii.OwnerActivated[practice] = true;
        var result = await InScope(factory, sp => sp.GetRequiredService<Kavanii.BackOffice.Api.Trials.TrialActivitySync>().RunAsync(CancellationToken.None));
        Assert.Equal(0, result.Failed);
        var account = await factory.Account(practice);
        Assert.Equal(BillingStatuses.Trial, account.Status);
        Assert.NotNull(account.ActivitySyncedUtc);
    }

    [Fact]
    public void A_plan_with_no_practitioner_limit_is_sent_to_Kavanii_as_zero_places()
    {
        Assert.Equal(0, BillingService.PayloadFor(new BillingAccount { Status = BillingStatuses.Active, Places = 0 }).Places);
        Assert.Equal(5, BillingService.PayloadFor(new BillingAccount { Status = BillingStatuses.Active, Places = 5 }).Places);
        var json = JsonSerializer.Serialize(BillingService.PayloadFor(new BillingAccount { Status = BillingStatuses.Active, Places = 0 }), BillingService.PayloadJson);
        Assert.Contains("\"places\":0", json);
    }

    [Fact]
    public async Task Staff_cancel_at_period_end_sets_cancellation_scheduled_and_resume_sets_active()
    {
        using var factory = Factory();
        await factory.SeedPlanPrices();
        var account = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.StripeCustomerId = NewId("cus");
            a.StripeSubscriptionId = NewId("sub");
            a.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(10);
        });
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var cancel = await billing.PostAsync($"/api/billing/accounts/{account.Id}/cancel-at-period-end", null);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal(BillingStatuses.CancellationScheduled, (await factory.Account(account.PracticeId)).Status);

        Assert.Equal(HttpStatusCode.OK, (await billing.PostAsync($"/api/billing/accounts/{account.Id}/resume", null)).StatusCode);
        Assert.Equal(BillingStatuses.Active, (await factory.Account(account.PracticeId)).Status);
        var staffRows = (await History(factory, account.Id)).Where(h => h.ChangedByName == "Test Billing").ToList();
        Assert.Equal(2, staffRows.Count);
    }
}
