using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// Contract 11: a free trial started on the public website reaches the Back Office (account, contact, pipeline lead) and
/// Kavanii (the practice, made with the Back Office's id), and unconfirmed owners are reminded on day 2 and day 5.
/// Synthetic practices and people only.
/// </summary>
public class WebsiteSignupTests
{
    private static BackOfficeFactory Factory(StubKavanii kavanii)
    {
        var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        return factory;
    }

    private static string NewEmail() => $"o-{Guid.NewGuid().ToString("N")[..12]}@example.test";

    private static object Body(string email, string? plan = "KAV102", string practice = "Synthetic Allied Health") => new
    {
        firstName = "Synthetic", lastName = "Owner", practiceName = practice, email, planCode = plan, emailConsent = true,
        attribution = new { landingPage = "https://kavanii.test/pricing", utmSource = "google", utmMedium = "cpc", utmCampaign = "trial-test" },
    };

    private static async Task<HttpResponseMessage> Start(HttpClient website, object body, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/trials") { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString("N"));
        return await website.SendAsync(request);
    }

    private static async Task<WebsiteSignupResult> RunSender(BackOfficeFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<WebsiteSignupSender>().RunAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_website_reads_plans_and_the_trial_length_without_signing_in()
    {
        using var factory = Factory(new StubKavanii());
        var response = await factory.Client(withHeader: false).GetAsync("/api/v1/public/plans");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("plans").GetArrayLength() > 0);
        Assert.Equal(14, body.GetProperty("trialDays").GetInt32());
    }

    [Fact]
    public async Task A_website_sign_up_makes_the_account_contact_lead_and_kavanii_practice_once()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var website = await factory.WebsiteServiceClient();
        var email = NewEmail();
        var key = Guid.NewGuid().ToString("N");

        var response = await Start(website, Body(email.ToUpperInvariant()), key);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("created", answer.GetProperty("status").GetString());
        Assert.Equal(email, answer.GetProperty("email").GetString());
        var signupId = answer.GetProperty("signupId").GetGuid();

        var signup = await factory.WithDb(db => db.Set<WebsiteSignup>().AsNoTracking().SingleAsync(s => s.Id == signupId));
        var account = await factory.Account(signup.PracticeId);
        Assert.Equal(BillingStatuses.PendingActivation, account.Status);
        Assert.Equal("KAV102", account.InterestedPlanCode);
        Assert.Equal("Synthetic Allied Health", account.PracticeName);
        Assert.True(Math.Abs((account.TrialEndsUtc!.Value - DateTime.UtcNow.AddDays(14)).TotalMinutes) < 5);

        var contact = await factory.WithDb(db => db.Set<CustomerContact>().AsNoTracking().SingleAsync(c => c.AccountId == account.Id));
        Assert.Equal(email, contact.Email);
        Assert.Equal(ContactRoles.Owner, contact.Role);
        Assert.True(contact.IsPrimary);

        var lead = await factory.WithDb(db => db.Set<Lead>().AsNoTracking().SingleAsync(l => l.Id == signup.LeadId));
        Assert.Equal(LeadSources.Website, lead.Source);
        Assert.Equal(LeadStatuses.Trial, lead.Status);
        Assert.Equal(account.Id, lead.LinkedAccountId);
        Assert.Equal("trial-test", lead.UtmCampaign);

        // Kavanii was asked once, with the Back Office's id and the trial end.
        var call = Assert.Single(kavanii.CreatePracticeCalls);
        Assert.Equal(account.PracticeId, call.GetProperty("practiceId").GetGuid());
        Assert.Equal(email, call.GetProperty("email").GetString());
        Assert.Equal("Synthetic", call.GetProperty("firstName").GetString());

        // The same key again: the same sign-up, nothing new.
        var again = await Start(website, Body(email), key);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        Assert.Equal(signupId, (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("signupId").GetGuid());
        Assert.Equal(1, await factory.WithDb(db => db.BillingAccounts.CountAsync(a => a.PracticeName == "Synthetic Allied Health")));

        // A new key for the same email: already started.
        var twice = await Start(website, Body(email));
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        Assert.Equal("already_started", (await twice.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        // Kavanii's plan page gets the plan chosen on the website.
        var billing = await factory.BillingServiceClient();
        var sub = await billing.GetFromJsonAsync<JsonElement>($"/api/v1/practices/{account.PracticeId}/subscription");
        Assert.Equal("KAV102", sub.GetProperty("interestedPlanCode").GetString());
    }

    [Fact]
    public async Task The_email_check_and_sign_up_refuse_an_email_kavanii_already_uses()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var website = await factory.WebsiteServiceClient();
        var taken = NewEmail();
        kavanii.RegisteredEmails[taken] = true;

        var known = await website.PostAsJsonAsync("/api/v1/trials/email-check", new { email = taken });
        Assert.True((await known.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("registered").GetBoolean());
        var free = await website.PostAsJsonAsync("/api/v1/trials/email-check", new { email = NewEmail() });
        Assert.False((await free.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("registered").GetBoolean());
        var bad = await website.PostAsJsonAsync("/api/v1/trials/email-check", new { email = "not-an-email" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var refused = await Start(website, Body(taken, practice: "Taken Email Physio"));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("email_registered", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        Assert.False(await factory.WithDb(db => db.BillingAccounts.AnyAsync(a => a.PracticeName == "Taken Email Physio")));
        Assert.Empty(kavanii.CreatePracticeCalls);
    }

    [Fact]
    public async Task Only_the_website_client_with_a_key_and_a_short_enough_email_can_start_a_trial()
    {
        using var factory = Factory(new StubKavanii());
        var billing = await factory.BillingServiceClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await Start(billing, Body(NewEmail()))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Start(factory.Client(withHeader: false), Body(NewEmail()))).StatusCode);

        var website = await factory.WebsiteServiceClient();
        var noKey = await website.PostAsJsonAsync("/api/v1/trials", Body(NewEmail()));
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        var tooLong = await Start(website, Body(new string('a', 40) + "@example.test"));
        Assert.Equal("email_too_long", (await tooLong.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        var noName = await Start(website, new { firstName = "", lastName = "Owner", practiceName = "P", email = NewEmail() });
        Assert.Equal(HttpStatusCode.BadRequest, noName.StatusCode);
    }

    [Fact]
    public async Task When_kavanii_is_down_the_sign_up_waits_and_the_job_makes_it_later()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        kavanii.CreatePracticeResults.Enqueue(HttpStatusCode.ServiceUnavailable);
        var website = await factory.WebsiteServiceClient();

        var response = await Start(website, Body(NewEmail(), plan: "NOT-A-PLAN"));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("signupId").GetGuid();
        var waiting = await factory.WithDb(db => db.Set<WebsiteSignup>().AsNoTracking().SingleAsync(s => s.Id == id));
        Assert.Equal(WebsiteSignupStatuses.Queued, waiting.Status);
        Assert.Equal(1, waiting.Attempts);
        Assert.NotNull(waiting.LastError);
        Assert.True(waiting.NextAttemptUtc > DateTime.UtcNow);
        Assert.Null(waiting.PlanCode); // an unknown plan is ignored

        // Not due yet: nothing happens.
        await RunSender(factory);
        Assert.Single(kavanii.CreatePracticeCalls);

        await factory.WithDb(async db =>
        {
            var s = await db.Set<WebsiteSignup>().SingleAsync(x => x.Id == id);
            s.NextAttemptUtc = DateTime.UtcNow.AddMinutes(-1);
            return await db.SaveChangesAsync();
        });
        var result = await RunSender(factory);
        Assert.Equal(1, result.Created);
        var made = await factory.WithDb(db => db.Set<WebsiteSignup>().AsNoTracking().SingleAsync(s => s.Id == id));
        Assert.Equal(WebsiteSignupStatuses.Created, made.Status);
        Assert.Null(made.LastError);
        Assert.NotNull(made.CreatedInKavaniiUtc);
    }

    [Fact]
    public async Task Unconfirmed_owners_are_reminded_on_day_2_and_day_5_and_not_after_confirming()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var website = await factory.WebsiteServiceClient();
        var response = await Start(website, Body(NewEmail()));
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("signupId").GetGuid();
        var practiceId = (await factory.WithDb(db => db.Set<WebsiteSignup>().AsNoTracking().SingleAsync(s => s.Id == id))).PracticeId;

        Task MadeAgo(TimeSpan ago) => factory.WithDb(async db =>
        {
            var s = await db.Set<WebsiteSignup>().SingleAsync(x => x.Id == id);
            s.CreatedInKavaniiUtc = DateTime.UtcNow - ago;
            return await db.SaveChangesAsync();
        });

        // Day 1: nothing.
        await MadeAgo(TimeSpan.FromDays(1));
        await RunSender(factory);
        Assert.Empty(kavanii.OwnerInvites);

        // Day 2: the first reminder, once.
        await MadeAgo(TimeSpan.FromDays(2.1));
        Assert.Equal(1, (await RunSender(factory)).Reminded);
        await RunSender(factory);
        Assert.Equal(practiceId, Assert.Single(kavanii.OwnerInvites));

        // Day 5: the second, once.
        await MadeAgo(TimeSpan.FromDays(5.1));
        Assert.Equal(1, (await RunSender(factory)).Reminded);
        await RunSender(factory);
        Assert.Equal(2, kavanii.OwnerInvites.Count);
        var reminded = await factory.WithDb(db => db.Set<WebsiteSignup>().AsNoTracking().SingleAsync(s => s.Id == id));
        Assert.NotNull(reminded.FirstReminderUtc);
        Assert.NotNull(reminded.SecondReminderUtc);
    }

    [Fact]
    public async Task An_owner_who_confirms_gets_no_reminder_and_shows_as_confirmed()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var website = await factory.WebsiteServiceClient();
        var response = await Start(website, Body(NewEmail()));
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("signupId").GetGuid();
        await factory.WithDb(async db =>
        {
            var s = await db.Set<WebsiteSignup>().SingleAsync(x => x.Id == id);
            s.CreatedInKavaniiUtc = DateTime.UtcNow.AddDays(-3);
            var a = await db.BillingAccounts.SingleAsync(x => x.Id == s.AccountId);
            a.Status = BillingStatuses.Trial; // what the trial sync does once Kavanii reports ownerActivated
            return await db.SaveChangesAsync();
        });

        await RunSender(factory);

        Assert.Empty(kavanii.OwnerInvites);
        var row = await factory.WithDb(db => db.Set<WebsiteSignup>().AsNoTracking().SingleAsync(s => s.Id == id));
        Assert.Equal(WebsiteSignupStatuses.Activated, row.Status);
        Assert.NotNull(row.ActivatedUtc);
    }

    [Fact]
    public async Task Staff_see_new_sign_ups_and_can_try_a_failed_one_again()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        kavanii.CreatePracticeResults.Enqueue(HttpStatusCode.BadRequest);
        var website = await factory.WebsiteServiceClient();
        var email = NewEmail();
        var response = await Start(website, Body(email, practice: "Retry Physio"));
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("signupId").GetGuid();

        var staff = await factory.SignedInClient(StaffRole.Admin);
        var list = await staff.GetFromJsonAsync<JsonElement>("/api/trials/signups");
        var row = list.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == id);
        Assert.Equal(WebsiteSignupStatuses.Failed, row.GetProperty("status").GetString());
        Assert.Equal("Couldn't set up in Kavanii", row.GetProperty("statusLabel").GetString());
        Assert.Equal(email, row.GetProperty("email").GetString());
        Assert.Equal("Retry Physio", row.GetProperty("practiceName").GetString());

        var retry = await staff.PostAsync($"/api/trials/signups/{id}/retry", null);
        Assert.True(retry.StatusCode == HttpStatusCode.OK, await retry.Content.ReadAsStringAsync());
        Assert.Equal(WebsiteSignupStatuses.Created, (await retry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        var again = await staff.PostAsync($"/api/trials/signups/{id}/retry", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }
}
