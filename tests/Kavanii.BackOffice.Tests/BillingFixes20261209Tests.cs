using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// Tester findings 2026-12-09 on Billing & subscription: the history doubled "Plan chosen", an upgrade during a trial failed,
/// and the billing profile ignored the practice's own details.
/// </summary>
public sealed class BillingFixes20261209Tests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static readonly DateTime T = new(2026, 12, 7, 13, 6, 0, DateTimeKind.Utc);

    private static BillingAccount Account(string? plan = "KAV101") => new()
    {
        Id = Guid.NewGuid(), PracticeId = Guid.NewGuid(), PracticeName = "Wellbeing", Status = BillingStatuses.Trial, PlanCode = plan,
        TrialStartedUtc = T.AddDays(-1),
    };

    private static Dictionary<string, Plan> Plans() => new()
    {
        ["KAV101"] = new Plan { Code = "KAV101", Name = "1 practitioner", Practitioners = 1 },
        ["KAV105"] = new Plan { Code = "KAV105", Name = "Up to 5 practitioners", Practitioners = 5 },
    };

    [Fact]
    public void A_plan_matched_to_the_practitioner_count_is_not_shown_and_a_repeat_shows_once()
    {
        var a = Account();
        var changes = new List<SubscriptionChange>
        {
            // Two syncs at once matched the trial to the 1-practitioner plan: neither is something the practice did.
            new() { AccountId = a.Id, Field = "plan", NewValue = "KAV101", ChangedBy = "kavanii", ChangedUtc = T,
                Reason = "Plan matched to 1 practitioner in Kavanii." },
            new() { AccountId = a.Id, Field = "plan", NewValue = "KAV101", ChangedBy = "kavanii", ChangedUtc = T,
                Reason = "Plan matched to 1 practitioner in Kavanii." },
            // The same status written twice a moment apart.
            new() { AccountId = a.Id, Field = "status", OldValue = "trial", NewValue = "past_due", ChangedBy = "stripe", ChangedUtc = T.AddDays(1) },
            new() { AccountId = a.Id, Field = "status", OldValue = "trial", NewValue = "past_due", ChangedBy = "stripe", ChangedUtc = T.AddDays(1).AddSeconds(20) },
        };

        var items = PracticeBillingEndpoints.Build(a, Plans(), changes, []);

        Assert.DoesNotContain(items, i => i.Event == "Plan chosen");
        Assert.Single(items, i => i.Event == "Payment failure");
        Assert.Single(items, i => i.Event == "Trial started");
    }

    [Fact]
    public void Choosing_a_plan_during_the_trial_shows_once_as_pending_until_the_trial_ends()
    {
        var a = Account("KAV105");
        var ends = T.AddDays(10);
        var changes = new List<SubscriptionChange>
        {
            new() { AccountId = a.Id, Field = SubscriptionChangeFields.Subscribed, NewValue = $"KAV105|month|{ends:yyyy-MM-ddTHH:mm:ssZ}",
                ChangedBy = "kavanii", ChangedUtc = T },
            // The plan moved from the matched one to the chosen one in the same save.
            new() { AccountId = a.Id, Field = "plan", OldValue = "KAV101", NewValue = "KAV105", ChangedBy = "kavanii", ChangedUtc = T },
        };

        var items = PracticeBillingEndpoints.Build(a, Plans(), changes, []);

        var chosen = Assert.Single(items, i => i.Event == "Plan chosen");
        Assert.DoesNotContain(items, i => i.Event == "Upgrade");
        Assert.Equal("Up to 5 practitioners", chosen.NewPlan);
        Assert.Equal("pending", chosen.Status);
        Assert.Equal(ends, chosen.Effective);
        Assert.Equal("Your practice", chosen.By);
        Assert.Contains("Starts when the trial ends", chosen.Details);
    }

    [Fact]
    public async Task Changing_a_plan_already_set_up_needs_no_return_address()
    {
        using var f = new BackOfficeFactory();
        await f.SeedPlanPrices();
        var account = await f.SeedAccount(a =>
        {
            a.StripeCustomerId = "cus_change";
            a.StripeSubscriptionId = "sub_change";
            a.TrialEndsUtc = DateTime.UtcNow.AddDays(9);
        });
        var client = await f.BillingServiceClient();

        // Kavanii's site address isn't on the Back Office's list (dev, 2026-12-09): the change still goes through.
        var r = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout",
            new { planCode = "KAV105", interval = "month", returnUrl = "https://dev-pms.example/#/settings/subscription" });

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True((await Json(r)).GetProperty("changed").GetBoolean());
        Assert.Contains("ChangeSubscriptionPrice", f.Stripe.Calls);
    }

    [Fact]
    public async Task A_new_checkout_with_a_return_address_not_on_the_list_says_why()
    {
        using var f = new BackOfficeFactory();
        var account = await f.SeedAccount();
        var client = await f.BillingServiceClient();

        var r = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout",
            new { planCode = "KAV105", interval = "month", returnUrl = "https://elsewhere.example/" });

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var body = await Json(r);
        Assert.Equal("invalid_return_url", body.GetProperty("error").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
    }

    [Fact]
    public async Task The_practice_details_fill_the_billing_profile_and_the_stripe_customer_but_staff_values_win()
    {
        using var f = new BackOfficeFactory();
        var account = await f.SeedAccount(a =>
        {
            a.StripeCustomerId = "cus_profile";
            a.BillingEmail = "accounts@staff.example";
        });
        var client = await f.BillingServiceClient();

        var r = await client.PutAsJsonAsync($"/api/v1/practices/{account.PracticeId}/practice-details", new
        {
            abn = "51 824 753 556", email = "hello@practice.example", line1 = "12 Main St", line2 = "", city = "Parramatta",
            state = "NSW", postcode = "2150", country = "Australia",
        });

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var profile = await Json(r);
        Assert.Equal("51824753556", profile.GetProperty("abn").GetString());
        Assert.Equal("12 Main St\nParramatta NSW 2150\nAustralia", profile.GetProperty("address").GetString());
        // Staff typed a billing email: it stays.
        Assert.Equal("accounts@staff.example", profile.GetProperty("email").GetString());

        var update = Assert.Single(f.Stripe.CustomerUpdates);
        Assert.Equal("cus_profile", update.CustomerId);
        Assert.Equal("accounts@staff.example", update.Email);
        Assert.Equal(new StripeCustomerAddress("12 Main St", null, "Parramatta", "NSW", "2150", "AU"), update.Address);

        // The subscription and tax invoice use the same profile.
        var read = await f.ReadOnlyServiceClient();
        var sub = await Json(await read.GetAsync($"/api/v1/practices/{account.PracticeId}/subscription"));
        Assert.Equal("51824753556", sub.GetProperty("billingProfile").GetProperty("abn").GetString());

        // Sending the same details again changes nothing and doesn't call Stripe.
        await client.PutAsJsonAsync($"/api/v1/practices/{account.PracticeId}/practice-details", new
        {
            abn = "51824753556", email = "hello@practice.example", line1 = "12 Main St", city = "Parramatta", state = "NSW",
            postcode = "2150", country = "Australia",
        });
        Assert.Single(f.Stripe.CustomerUpdates);
    }

    [Fact]
    public void A_bad_abn_or_email_from_kavanii_is_left_off_not_refused()
    {
        var (abn, email, address, stripe) = PracticeBillingEndpoints.Clean(
            new PracticeDetailsRequest("123", "not an email", null, null, null, null, null, null));
        Assert.Null(abn);
        Assert.Null(email);
        Assert.Null(address);
        Assert.Null(stripe);
    }

    [Fact]
    public async Task Practice_details_need_a_write_token()
    {
        using var f = new BackOfficeFactory();
        var account = await f.SeedAccount();
        var read = await f.ReadOnlyServiceClient();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await read.PutAsJsonAsync($"/api/v1/practices/{account.PracticeId}/practice-details", new { abn = "51824753556" })).StatusCode);
    }
}
