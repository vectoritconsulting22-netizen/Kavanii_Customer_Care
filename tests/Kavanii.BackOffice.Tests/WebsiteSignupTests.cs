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

    /// <summary>A sign-up body with a mobile already verified in Kavanii (contract 11.3).</summary>
    private static object Body(StubKavanii kavanii, string email, string? plan = "KAV102", string practice = "Synthetic Allied Health",
        string mobile = "+61412345678") => new
    {
        firstName = "Synthetic", lastName = "Owner", practiceName = practice, email, planCode = plan, emailConsent = true,
        mobileNumber = mobile, mobileVerificationId = kavanii.VerifiedMobile(mobile),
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

        var response = await Start(website, Body(kavanii, email.ToUpperInvariant()), key);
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
        var again = await Start(website, Body(kavanii, email), key);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        Assert.Equal(signupId, (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("signupId").GetGuid());
        Assert.Equal(1, await factory.WithDb(db => db.BillingAccounts.CountAsync(a => a.PracticeName == "Synthetic Allied Health")));

        // A new key for the same email: already started.
        var twice = await Start(website, Body(kavanii, email));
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

        var refused = await Start(website, Body(kavanii, taken, practice: "Taken Email Physio"));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("email_registered", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        Assert.False(await factory.WithDb(db => db.BillingAccounts.AnyAsync(a => a.PracticeName == "Taken Email Physio")));
        Assert.Empty(kavanii.CreatePracticeCalls);
    }

    [Fact]
    public async Task Only_the_website_client_with_a_key_and_a_short_enough_email_can_start_a_trial()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var billing = await factory.BillingServiceClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await Start(billing, Body(kavanii, NewEmail()))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Start(factory.Client(withHeader: false), Body(kavanii, NewEmail()))).StatusCode);

        var website = await factory.WebsiteServiceClient();
        var noKey = await website.PostAsJsonAsync("/api/v1/trials", Body(kavanii, NewEmail()));
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        var tooLong = await Start(website, Body(kavanii, new string('a', 40) + "@example.test"));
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

        var response = await Start(website, Body(kavanii, NewEmail(), plan: "NOT-A-PLAN"));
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
        var response = await Start(website, Body(kavanii, NewEmail()));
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
        var response = await Start(website, Body(kavanii, NewEmail()));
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
        var response = await Start(website, Body(kavanii, email, practice: "Retry Physio"));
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

    [Fact]
    public async Task The_website_verifies_a_mobile_through_kavanii_and_the_trial_keeps_it()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var website = await factory.WebsiteServiceClient();

        var sent = await website.PostAsJsonAsync("/api/v1/trials/mobile/send-otp", new { mobileNumber = "0412 345 678", clientIp = "203.0.113.7" });
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        var sentBody = await sent.Content.ReadFromJsonAsync<JsonElement>();
        var verificationId = sentBody.GetProperty("verificationId").GetGuid();
        Assert.Equal("+61412345678", sentBody.GetProperty("mobileNumber").GetString());
        // The visitor's address goes to Kavanii for its per-address limits.
        Assert.Equal("203.0.113.7", kavanii.OtpCalls.Single(c => c.Path.EndsWith("send-otp")).Body.GetProperty("clientIp").GetString());

        // Kavanii's refusal is passed on whole, with the attempts left.
        var wrong = await website.PostAsJsonAsync("/api/v1/trials/mobile/verify-otp", new { verificationId, mobileNumber = "0412345678", otp = "000000" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var wrongBody = await wrong.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("otp_invalid", wrongBody.GetProperty("error").GetString());
        Assert.Equal(4, wrongBody.GetProperty("attemptsLeft").GetInt32());

        var right = await website.PostAsJsonAsync("/api/v1/trials/mobile/verify-otp", new { verificationId, mobileNumber = "0412345678", otp = StubKavanii.StubOtp });
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);

        var email = NewEmail();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/trials")
        {
            Content = JsonContent.Create(new
            {
                firstName = "Synthetic", lastName = "Owner", practiceName = "Mobile Physio", email, planCode = "KAV102",
                mobileNumber = "0412 345 678", mobileVerificationId = verificationId,
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var response = await website.SendAsync(request);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var signupId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("signupId").GetGuid();

        var signup = await factory.WithDb(db => db.Set<WebsiteSignup>().AsNoTracking().SingleAsync(s => s.Id == signupId));
        Assert.Equal("+61412345678", signup.Mobile);
        Assert.Equal(verificationId, signup.MobileVerificationId);
        // The verification was used for this practice before anything was saved.
        Assert.Equal(signup.PracticeId, kavanii.MobileVerifications[verificationId].ConsumedBy);

        // Kavanii makes the practice with the same verified mobile (it becomes the practice's mobile there).
        var call = Assert.Single(kavanii.CreatePracticeCalls);
        Assert.Equal("+61412345678", call.GetProperty("mobileNumber").GetString());
        Assert.Equal(verificationId, call.GetProperty("mobileVerificationId").GetGuid());

        // Staff see it on the owner contact and in the new sign-ups list.
        var account = await factory.Account(signup.PracticeId);
        var contact = await factory.WithDb(db => db.Set<CustomerContact>().AsNoTracking().SingleAsync(c => c.AccountId == account.Id));
        Assert.Equal("+61412345678", contact.Phone);
        Assert.Equal("0412345678", contact.PhoneDigits);
        var staff = await factory.SignedInClient(StaffRole.Admin);
        var list = await staff.GetFromJsonAsync<JsonElement>("/api/trials/signups");
        var row = list.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == signupId);
        Assert.Equal("+61412345678", row.GetProperty("mobile").GetString());
    }

    [Fact]
    public async Task A_trial_needs_a_mobile_verified_for_it_and_a_verification_starts_only_one_trial()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var website = await factory.WebsiteServiceClient();

        async Task<(HttpStatusCode Status, string? Error)> Try(object body)
        {
            var r = await Start(website, body);
            var json = await r.Content.ReadFromJsonAsync<JsonElement>();
            return (r.StatusCode, json.TryGetProperty("error", out var e) ? e.GetString() : null);
        }

        // No mobile at all, or the website claiming it's verified without a verification id.
        Assert.Equal((HttpStatusCode.BadRequest, "mobile_not_verified"),
            await Try(new { firstName = "A", lastName = "B", practiceName = "No Mobile Physio", email = NewEmail() }));
        Assert.Equal((HttpStatusCode.BadRequest, "mobile_not_verified"),
            await Try(new { firstName = "A", lastName = "B", practiceName = "No Mobile Physio", email = NewEmail(), mobileNumber = "0412345678", isMobileVerified = true }));

        // A code was sent but never entered.
        var sent = await website.PostAsJsonAsync("/api/v1/trials/mobile/send-otp", new { mobileNumber = "0412345678" });
        var unverified = (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("verificationId").GetGuid();
        Assert.Equal((HttpStatusCode.BadRequest, "mobile_not_verified"),
            await Try(new { firstName = "A", lastName = "B", practiceName = "No Mobile Physio", email = NewEmail(), mobileNumber = "0412345678", mobileVerificationId = unverified }));

        // Verified for another number.
        var other = kavanii.VerifiedMobile("+61498765432");
        Assert.Equal((HttpStatusCode.BadRequest, "mobile_not_verified"),
            await Try(new { firstName = "A", lastName = "B", practiceName = "No Mobile Physio", email = NewEmail(), mobileNumber = "0412345678", mobileVerificationId = other }));
        Assert.False(await factory.WithDb(db => db.BillingAccounts.AnyAsync(a => a.PracticeName == "No Mobile Physio")));
        Assert.Empty(kavanii.CreatePracticeCalls);

        // One verification, two sign-ups: only the first starts.
        var verified = kavanii.VerifiedMobile();
        Assert.Equal(HttpStatusCode.Accepted, (await Try(new { firstName = "A", lastName = "B", practiceName = "Replay Physio", email = NewEmail(), mobileNumber = "+61412345678", mobileVerificationId = verified })).Status);
        Assert.Equal((HttpStatusCode.Conflict, "verification_used"),
            await Try(new { firstName = "A", lastName = "B", practiceName = "Replay Physio", email = NewEmail(), mobileNumber = "+61412345678", mobileVerificationId = verified }));
        Assert.Equal(1, await factory.WithDb(db => db.BillingAccounts.CountAsync(a => a.PracticeName == "Replay Physio")));
    }

    [Fact]
    public async Task Without_a_kavanii_connection_no_code_is_sent_and_no_trial_starts()
    {
        using var factory = new BackOfficeFactory();
        var website = await factory.WebsiteServiceClient();
        var sent = await website.PostAsJsonAsync("/api/v1/trials/mobile/send-otp", new { mobileNumber = "0412345678" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, sent.StatusCode);
        Assert.Equal("otp_unavailable", (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        var start = await Start(website, Body(new StubKavanii(), NewEmail(), practice: "Offline Physio"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, start.StatusCode);
        Assert.False(await factory.WithDb(db => db.BillingAccounts.AnyAsync(a => a.PracticeName == "Offline Physio")));
    }
}
