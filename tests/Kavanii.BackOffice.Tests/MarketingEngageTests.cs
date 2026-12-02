using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.ContactCentre;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Approves only the campaigns it's told about; everything else is "paused".</summary>
public sealed class FakeCampaignGate : ICampaignGate
{
    public Dictionary<Guid, string> Approved { get; } = [];
    public List<(Guid Id, string? Channel)> Checks { get; } = [];

    public Task<CampaignGateResult> CheckAsync(Guid campaignId, string? channel, CancellationToken ct)
    {
        lock (Checks) Checks.Add((campaignId, channel));
        return Task.FromResult(Approved.TryGetValue(campaignId, out var name)
            ? CampaignGateResult.Ok(name)
            : CampaignGateResult.No(StatusCodes409, "This campaign is paused."));
    }

    private const int StatusCodes409 = 409;
}

/// <summary>Engage and Results: audience and consent, sequences, email compliance, SMS, reviews, ad spend and results.</summary>
public sealed class MarketingEngageTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private const string BaseUrl = "https://backoffice.kavanii.test";
    private const string TwilioToken = "test-only-twilio-auth-token";

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private sealed record Host(WebApplicationFactory<Program> App, FakeCampaignGate Gate, ContactCentreFakeTwilio Twilio,
        FakeGoogle Google, FakeAi Ai)
    {
        public SimulatedMarketingEmailSender Emails => App.Services.GetRequiredService<SimulatedMarketingEmailSender>();

        public async Task<T> Db<T>(Func<BackOfficeDbContext, Task<T>> action)
        {
            await using var scope = App.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>());
        }

        public HttpClient Anonymous() => App.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false,
        });
    }

    private Host Start(bool ready = true, bool twilio = false, bool places = false, bool fakeGate = true)
    {
        var gate = new FakeCampaignGate();
        var sms = new ContactCentreFakeTwilio();
        var google = new FakeGoogle();
        var ai = new FakeAi();
        var settings = new Dictionary<string, string?>();
        if (ready)
        {
            settings["Marketing:SenderName"] = "Kavanii Pty Ltd";
            settings["Marketing:SenderContact"] = "hello@kavanii.com.au";
            settings["Marketing:PostalAddress"] = "PO Box 123, Sydney NSW 2001";
            settings["Marketing:PublicBaseUrl"] = BaseUrl;
            settings["Marketing:GooglePlaceId"] = "ChIJ-kavanii";
        }
        if (places) settings["Google:PlacesApiKey"] = "test-places-key";
        if (twilio)
        {
            settings["Twilio:AccountSid"] = "ACtest00000000000000000000000000";
            settings["Twilio:AuthToken"] = TwilioToken;
            settings["Twilio:ApiKeySid"] = "SKtest00000000000000000000000000";
            settings["Twilio:ApiKeySecret"] = "test-only-twilio-api-key-secret";
            settings["Twilio:TwimlAppSid"] = "APtest00000000000000000000000000";
            settings["Twilio:SupportNumber"] = "+61290000000";
            settings["Twilio:PublicBaseUrl"] = BaseUrl;
        }
        var app = factory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings));
            b.ConfigureTestServices(s =>
            {
                if (fakeGate) s.AddScoped<ICampaignGate>(_ => gate);
                s.AddSingleton<ITwilioGateway>(sms);
                s.AddSingleton<IAiClient>(ai);
                s.AddHttpClient(MarketingSetup.GoogleHttpClient).ConfigurePrimaryHttpMessageHandler(() => new KeepAlive(google));
            });
        });
        return new Host(app, gate, sms, google, ai);
    }

    private sealed class KeepAlive(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    private static async Task<HttpClient> SignIn(Host host, StaffRole role)
    {
        string email;
        byte[] secret;
        const string password = "correct-horse-battery-1";
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<StaffUser>>();
            var protector = scope.ServiceProvider.GetRequiredService<MfaSecretProtector>();
            secret = Totp.NewSecret();
            var user = new StaffUser
            {
                Email = $"engage-{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@kavanii.test", Name = $"Test {role}",
                Role = role, CreatedUtc = DateTime.UtcNow, MfaEnabled = true, MfaSecret = protector.Protect(Base32.Encode(secret)),
            };
            user.PasswordHash = hasher.HashPassword(user, password);
            db.StaffUsers.Add(user);
            await db.SaveChangesAsync();
            email = user.Email;
        }
        var client = host.App.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false,
        });
        client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email, password });
        step.EnsureSuccessStatusCode();
        var token = (await Json(step)).GetProperty("mfaToken").GetString();
        (await client.PostAsJsonAsync("/api/auth/mfa", new { mfaToken = token, code = Totp.ComputeAt(secret, DateTimeOffset.UtcNow) }))
            .EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<Guid> ApprovedContent(HttpClient author, HttpClient approver, string type, string title, string body)
    {
        var d = await Json(await author.PostAsJsonAsync("/api/marketing/content", new { type, title, body }));
        var id = d.GetProperty("draft").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/marketing/content/{id}/submit", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await approver.PostAsync($"/api/marketing/content/{id}/approve", null)).StatusCode);
        return id;
    }

    private static async Task<Guid> AddSubscriber(HttpClient client, string? email, string? mobile, string tags,
        bool emailConsent = true, bool smsConsent = false, string? name = "Sam Taylor")
    {
        var r = await client.PostAsJsonAsync("/api/marketing/engage/subscribers", new
        {
            name, practiceName = "Taylor Physio", email, mobile, tags,
            emailConsent = new { given = emailConsent, source = "Signed up on the website" },
            smsConsent = new { given = smsConsent, source = "Ticked the SMS box at the expo" },
        });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await Json(r)).GetProperty("subscriber").GetProperty("id").GetGuid();
    }

    private static string Tag() => "t" + Guid.NewGuid().ToString("N")[..8];

    // ---------- Pure rules ----------

    [Fact]
    public void Sms_adds_the_sender_and_opt_out_and_checks_length()
    {
        var one = EngageRules.ComposeSms("Kavanii", "New: online forms for intake. See kavanii.com.au/forms");
        Assert.Null(one.Problem);
        Assert.Equal(1, one.Segments);
        Assert.StartsWith("Kavanii: ", one.Text);
        Assert.EndsWith("Reply STOP to opt out", one.Text);

        var two = EngageRules.ComposeSms("Kavanii", new string('a', 200));
        Assert.Equal(2, two.Segments);
        Assert.NotNull(two.Warning);

        var tooLong = EngageRules.ComposeSms("Kavanii", new string('a', 300));
        Assert.NotNull(tooLong.Problem);

        var emoji = EngageRules.ComposeSms("Kavanii", "Hello 👋 " + new string('a', 60));
        Assert.True(emoji.Unicode);
        Assert.Equal(2, emoji.Segments);

        Assert.True(EngageRules.IsStop(" stop "));
        Assert.True(EngageRules.IsStop("Unsubscribe."));
        Assert.False(EngageRules.IsStop("please don't stop"));
        Assert.Equal("0412345678", EngageRules.Mobile("+61 412 345 678"));
        Assert.Null(EngageRules.Mobile("02 9555 0101"));
    }

    [Fact]
    public void Email_has_sender_postal_address_unsubscribe_and_tracked_links_only()
    {
        var draft = new ContentDraft
        {
            Title = "Hi {{name}}", Body = "# Hello\n\nRead [our guide](https://kavanii.com.au/guide) or https://kavanii.com.au/demo.\n\n**Thanks**",
        };
        var s = new MarketingSubscriber { Name = "Sam Taylor", Email = "sam@example.au" };
        var r = EngageRules.RenderEmail(draft, s, "Kavanii Pty Ltd", "PO Box 1, Sydney NSW 2001", "https://x/m/unsubscribe?t=abc",
            i => $"https://x/m/c/tok/{i}", "https://x/m/o/tok");
        Assert.Equal("Hi Sam", r.Subject);
        Assert.Equal(["https://kavanii.com.au/guide", "https://kavanii.com.au/demo"], r.Links);
        Assert.Contains("https://x/m/c/tok/0", r.Html);
        Assert.Contains("https://x/m/c/tok/1", r.Html);
        Assert.DoesNotContain("href=\"https://kavanii.com.au", r.Html);
        Assert.Contains("PO Box 1, Sydney NSW 2001", r.Html);
        Assert.Contains("PO Box 1, Sydney NSW 2001", r.Text);
        Assert.Contains("Unsubscribe: https://x/m/unsubscribe?t=abc", r.Text);
        Assert.Contains("https://x/m/o/tok", r.Html);
        Assert.Contains("<strong>Thanks</strong>", r.Html);
    }

    [Fact]
    public void Subscriber_csv_reads_columns_and_flags_bad_rows()
    {
        var (rows, problem) = EngageRules.ParseSubscriberCsv(
            "﻿Email,First name,Last name,Practice,Mobile,Tags,Consent date\n" +
            "Amy@Example.au,Amy,Lee,\"Lee Physio, Pty Ltd\",0412 345 678,\"expo, physio\",2026-03-01\n" +
            "not-an-email,Bob,,,,,\n" +
            ",Cat,,,0499 000 111,,1/2/2026\n");
        Assert.Null(problem);
        Assert.Equal(3, rows.Count);
        Assert.Equal("amy@example.au", rows[0].Email);
        Assert.Equal("Amy Lee", rows[0].Name);
        Assert.Equal("Lee Physio, Pty Ltd", rows[0].Practice);
        Assert.Equal("0412345678", rows[0].Mobile);
        Assert.Equal(["expo", "physio"], rows[0].Tags);
        Assert.Equal(new DateTime(2026, 3, 1), rows[0].ConsentUtc);
        Assert.NotNull(rows[1].Problem);
        Assert.Equal(new DateTime(2026, 2, 1), rows[2].ConsentUtc); // day first
        Assert.NotNull(EngageRules.ParseSubscriberCsv("name,practice\nA,B\n").Problem);
    }

    [Fact]
    public void Ad_spend_csv_reads_google_linkedin_and_meta_exports()
    {
        var google = ResultsRules.ParseAdSpend(AdPlatforms.GoogleAds,
            "Campaign report\n\"1 November 2026 - 2 November 2026\"\n" +
            "Day,Campaign,Currency code,Cost,Impr.,Clicks\n" +
            "2026-11-01,Physio search,AUD,\"1,234.50\",\"10,000\",321\n" +
            "2026-11-02,Physio search,AUD,A$99.10,500,12\n" +
            "2026-11-02,Brand,AUD,--,0,0\n" +
            "Total: Account,,AUD,\"1,333.60\",,\n");
        Assert.Empty(google.Problems);
        Assert.Equal(3, google.Rows.Count);
        Assert.Equal(1234.50m, google.Rows[0].Spend);
        Assert.Equal(10000, google.Rows[0].Impressions);
        Assert.Equal(0m, google.Rows.Single(r => r.AdCampaign == "Brand").Spend);
        Assert.Equal(1, google.SkippedTotals);

        var linkedin = ResultsRules.ParseAdSpend(AdPlatforms.LinkedIn,
            "Campaign Performance Report (in UTC)\nReport Start: 11/1/2026\n" +
            "Start Date (in UTC),Campaign Name,Currency,Total Spent,Impressions,Clicks\n" +
            "11/3/2026,Clinic owners,AUD,250.00,4000,40\n");
        Assert.Equal(new DateOnly(2026, 11, 3), Assert.Single(linkedin.Rows).Date); // month first

        var meta = ResultsRules.ParseAdSpend(AdPlatforms.Meta,
            "Reporting starts,Reporting ends,Day,Campaign name,Amount spent (AUD),Impressions,Link clicks\n" +
            "2026-11-01,2026-11-30,2026-11-04,Retargeting,\"1,000.25\",20000,150\n");
        Assert.Equal(1000.25m, Assert.Single(meta.Rows).Spend);
        Assert.Equal(new DateOnly(2026, 11, 4), meta.Rows[0].Date);

        var usd = ResultsRules.ParseAdSpend(AdPlatforms.Meta, "Day,Campaign name,Amount spent (USD)\n2026-11-04,X,10\n");
        Assert.Empty(usd.Rows);
        Assert.Contains("A$", usd.Problems[0]);
        Assert.NotEmpty(ResultsRules.ParseAdSpend(AdPlatforms.GoogleAds, "hello,world\n1,2\n").Problems);
    }

    [Fact]
    public void Cost_per_lead_and_rates()
    {
        Assert.Equal(33.33m, ResultsRules.CostPer(100m, 3));
        Assert.Null(ResultsRules.CostPer(100m, 0));
        Assert.Null(ResultsRules.CostPer(0m, 5));
        Assert.Equal(25.0, ResultsRules.Rate(1, 4));
        Assert.Null(ResultsRules.Rate(0, 0));
    }

    [Fact]
    public void Review_requests_block_incentives_and_gating()
    {
        Assert.Empty(ReviewsRules.CheckRequestText("Thanks for using Kavanii. Would you mind leaving an honest review on Google?"));
        Assert.NotEmpty(ReviewsRules.CheckRequestText("Leave a review and get a $20 gift card!"));
        Assert.NotEmpty(ReviewsRules.CheckRequestText("Leave a review for a 10% off your next month."));
        Assert.NotEmpty(ReviewsRules.CheckRequestText("If you're happy with Kavanii, please leave us a review."));
        Assert.NotEmpty(ReviewsRules.CheckRequestText("We'd love a 5-star review!"));
        Assert.NotEmpty(ReviewsRules.CheckRequestText("Not happy? Please contact us instead of leaving a review."));
    }

    // ---------- Audience and consent ----------

    [Fact]
    public async Task Subscribers_need_recorded_consent_and_unsubscribed_people_cant_be_re_added()
    {
        var host = Start();
        var marketing = await SignIn(host, StaffRole.Marketing);
        var tag = Tag();
        var noSource = await marketing.PostAsJsonAsync("/api/marketing/engage/subscribers",
            new { email = $"a-{tag}@example.au", emailConsent = new { given = true } });
        Assert.Equal(HttpStatusCode.BadRequest, noSource.StatusCode);

        var id = await AddSubscriber(marketing, $"a-{tag}@example.au", null, tag);
        var detail = await Json(await marketing.GetAsync($"/api/marketing/engage/subscribers/{id}"));
        Assert.True(detail.GetProperty("subscriber").GetProperty("emailConsent").GetProperty("given").GetBoolean());
        Assert.Equal("Signed up on the website", detail.GetProperty("consentHistory")[0].GetProperty("source").GetString());

        // Withdrawn by staff: suppressed, and consent can't be recorded again, nor the address re-added.
        Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsJsonAsync($"/api/marketing/engage/subscribers/{id}/consent",
            new { channel = "email", given = false })).StatusCode);
        var again = await marketing.PostAsJsonAsync($"/api/marketing/engage/subscribers/{id}/consent",
            new { channel = "email", given = true, source = "they said so" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var readd = await marketing.PostAsJsonAsync("/api/marketing/engage/subscribers",
            new { email = $"A-{tag}@example.au", emailConsent = new { given = true, source = "web" } });
        Assert.Equal(HttpStatusCode.Conflict, readd.StatusCode);

        // Sales can look but not change.
        var sales = await SignIn(host, StaffRole.Sales);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/marketing/engage/subscribers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/marketing/engage/subscribers",
            new { email = $"s-{tag}@example.au" })).StatusCode);
    }

    [Fact]
    public async Task Csv_import_needs_the_importer_to_confirm_consent_and_skips_unsubscribed()
    {
        var host = Start();
        var marketing = await SignIn(host, StaffRole.Marketing);
        var tag = Tag();
        await host.Db(async db =>
        {
            db.Set<MarketingSuppression>().Add(new MarketingSuppression { Kind = "email", Value = $"gone-{tag}@example.au", CreatedUtc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        var csv = $"email,name,mobile\nnew-{tag}@example.au,New Person,0412 000 001\ngone-{tag}@example.au,Gone Person,\nbad,Bad,\n";
        HttpContent Body() => new StringContent(csv, Encoding.UTF8, "text/csv");

        var unconfirmed = await marketing.PostAsync($"/api/marketing/engage/subscribers/import?channels=email,sms&tags={tag}", Body());
        Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);

        var r = await marketing.PostAsync(
            $"/api/marketing/engage/subscribers/import?channels=email,sms&tags={tag}&confirmConsent=true&consentSource=Expo%20stand%202026", Body());
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var result = await Json(r);
        Assert.Equal(1, result.GetProperty("added").GetInt32());
        Assert.Equal(2, result.GetProperty("skippedCount").GetInt32());
        var s = await host.Db(db => db.Set<MarketingSubscriber>().SingleAsync(x => x.Email == $"new-{tag}@example.au"));
        Assert.True(s.EmailConsent && s.SmsConsent);
        Assert.Equal("Import: Expo stand 2026", s.EmailConsentSource);
        Assert.Contains("," + tag + ",", s.Tags);
        Assert.False(await host.Db(db => db.Set<MarketingSubscriber>().AnyAsync(x => x.Email == $"gone-{tag}@example.au")));
    }

    // ---------- Email: consent, never twice, unsubscribe, tracking ----------

    [Fact]
    public async Task Email_goes_only_to_consenting_people_once_with_spam_act_footer_and_one_click_unsubscribe()
    {
        var host = Start();
        var marketing = await SignIn(host, StaffRole.Marketing);
        var admin = await SignIn(host, StaffRole.Admin);
        var tag = Tag();
        var yes = $"yes-{tag}@example.au";
        await AddSubscriber(marketing, yes, null, tag);
        await AddSubscriber(marketing, $"no-{tag}@example.au", null, tag, emailConsent: false);
        var draft = await ApprovedContent(marketing, admin, "email", "Winter update", "Hello {{name}}. See [what's new](https://kavanii.com.au/new).");

        // Unapproved content can't go.
        var pending = await Json(await marketing.PostAsJsonAsync("/api/marketing/content", new { type = "email", title = "Draft", body = "x" }));
        var notApproved = await marketing.PostAsJsonAsync("/api/marketing/engage/send",
            new { channel = "email", contentDraftId = pending.GetProperty("draft").GetProperty("id").GetGuid(), tag });
        Assert.Equal(HttpStatusCode.Conflict, notApproved.StatusCode);

        var preview = await Json(await marketing.PostAsJsonAsync("/api/marketing/engage/send/preview", new { channel = "email", contentDraftId = draft, tag }));
        Assert.Equal(1, preview.GetProperty("included").GetInt32());
        Assert.Equal("No consent", preview.GetProperty("exclusions")[0].GetProperty("reason").GetString());

        var sent = await Json(await marketing.PostAsJsonAsync("/api/marketing/engage/send", new { channel = "email", contentDraftId = draft, tag }));
        Assert.Equal(1, sent.GetProperty("sent").GetInt32());
        Assert.True(sent.GetProperty("simulated").GetBoolean());
        var email = host.Emails.Sent.Last(e => e.To == yes);
        Assert.Equal("Winter update", email.Subject);
        Assert.Contains("Kavanii Pty Ltd, PO Box 123, Sydney NSW 2001", email.Text);
        Assert.Equal("List-Unsubscribe=One-Click", email.Headers["List-Unsubscribe-Post"]);
        Assert.StartsWith($"<{BaseUrl}/m/unsubscribe?t=", email.Headers["List-Unsubscribe"]);

        // The same content never goes to the same person twice.
        var again = await marketing.PostAsJsonAsync("/api/marketing/engage/send", new { channel = "email", contentDraftId = draft, tag });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(1, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.Address == yes)));

        // One-click unsubscribe from the mail app: honoured straight away.
        var url = email.Headers["List-Unsubscribe"].Trim('<', '>').Replace(BaseUrl, "");
        var anonymous = host.Anonymous();
        var one = await anonymous.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string> { ["List-Unsubscribe"] = "One-Click" }));
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        Assert.True(await host.Db(db => db.Set<MarketingSuppression>().AnyAsync(s => s.Kind == "email" && s.Value == yes)));
        Assert.False(await host.Db(db => db.Set<MarketingSubscriber>().Where(s => s.Email == yes).Select(s => s.EmailConsent).SingleAsync()));
        var draft2 = await ApprovedContent(marketing, admin, "email", "Spring update", "Hello again.");
        var after = await marketing.PostAsJsonAsync("/api/marketing/engage/send/preview", new { channel = "email", contentDraftId = draft2, tag });
        Assert.Equal(0, (await Json(after)).GetProperty("included").GetInt32());
    }

    [Fact]
    public async Task Email_needs_sender_postal_address_and_public_address()
    {
        var host = Start(ready: false);
        var marketing = await SignIn(host, StaffRole.Marketing);
        var admin = await SignIn(host, StaffRole.Admin);
        var tag = Tag();
        await AddSubscriber(marketing, $"x-{tag}@example.au", null, tag);
        var draft = await ApprovedContent(marketing, admin, "email", "Hi", "Hello.");
        var r = await marketing.PostAsJsonAsync("/api/marketing/engage/send", new { channel = "email", contentDraftId = draft, tag });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("Marketing:PostalAddress", (await Json(r)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Clicks_only_go_to_links_in_that_email_and_a_first_click_engages_the_lead()
    {
        var host = Start();
        var marketing = await SignIn(host, StaffRole.Marketing);
        var admin = await SignIn(host, StaffRole.Admin);
        var tag = Tag();
        var address = $"click-{tag}@example.au";
        var lead = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads",
            new { practiceName = "Click Physio " + tag, contactEmail = address }));
        var leadId = lead.GetProperty("id").GetGuid();
        var scoreBefore = lead.GetProperty("score").GetInt32();
        await AddSubscriber(marketing, address, null, tag);
        var draft = await ApprovedContent(marketing, admin, "email", "Try forms", "See [forms](https://kavanii.com.au/forms).");
        await marketing.PostAsJsonAsync("/api/marketing/engage/send", new { channel = "email", contentDraftId = draft, tag });
        var token = await host.Db(db => db.Set<MarketingMessage>().Where(m => m.Address == address).Select(m => m.Token).SingleAsync());

        var anonymous = host.Anonymous();
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/m/c/{token}/5")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/m/c/not-a-token/0")).StatusCode);
        var go = await anonymous.GetAsync($"/m/c/{token}/0");
        Assert.Equal(HttpStatusCode.Redirect, go.StatusCode);
        Assert.Equal("https://kavanii.com.au/forms", go.Headers.Location!.ToString());

        var pixel = await anonymous.GetAsync($"/m/o/{token}");
        Assert.Equal("image/gif", pixel.Content.Headers.ContentType!.MediaType);
        var m = await host.Db(db => db.Set<MarketingMessage>().SingleAsync(x => x.Token == token));
        Assert.Equal(1, m.Clicks);
        Assert.Equal(1, m.Opens);
        var l = await host.Db(db => db.Set<Lead>().SingleAsync(x => x.Id == leadId));
        Assert.NotNull(l.EngagedUtc);
        Assert.Contains("Try forms", l.NextAction);
        Assert.True(l.Score >= scoreBefore + MarketingRules.EngagedPoints);
    }

    // ---------- Sequences ----------

    [Fact]
    public async Task Sequences_send_each_step_once_in_order_and_stop_on_unsubscribe_or_conversion()
    {
        var host = Start();
        var marketing = await SignIn(host, StaffRole.Marketing);
        var admin = await SignIn(host, StaffRole.Admin);
        var tag = Tag();
        var a = $"a-{tag}@example.au";
        var b = $"b-{tag}@example.au";
        var c = $"c-{tag}@example.au";
        var aId = await AddSubscriber(marketing, a, null, tag);
        await AddSubscriber(marketing, b, null, tag);
        var cLead = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads", new { practiceName = "Seq Chiro " + tag, contactEmail = c }));
        await AddSubscriber(marketing, c, null, tag);
        var step1 = await ApprovedContent(marketing, admin, "email", "Welcome", "Welcome to Kavanii.");
        var step2 = await ApprovedContent(marketing, admin, "email", "Tips", "Three tips.");

        var created = await marketing.PostAsJsonAsync("/api/marketing/engage/sequences", new
        {
            name = "Welcome " + tag, enrolTag = tag,
            steps = new[] { new { contentDraftId = step1, delayDays = 0 }, new { contentDraftId = step2, delayDays = 3 } },
        });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var seqId = (await Json(created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsync($"/api/marketing/engage/sequences/{seqId}/activate", null)).StatusCode);

        var run1 = await Json(await marketing.PostAsync("/api/marketing/engage/run", null));
        Assert.True(run1.GetProperty("enrolled").GetInt32() >= 3);
        int Sent(string to) => host.Emails.Sent.Count(e => e.To == to);
        Assert.Equal(1, Sent(a));
        // Running again doesn't send step 1 again, and step 2 isn't due for 3 days.
        await marketing.PostAsync("/api/marketing/engage/run", null);
        Assert.Equal(1, Sent(a));
        Assert.Equal(1, Sent(b));

        // b unsubscribes; c's practice converts (trial); then step 2 falls due.
        var token = host.App.Services.GetRequiredService<UnsubscribeTokens>().Create("email", b);
        await host.Anonymous().PostAsync("/m/unsubscribe", new FormUrlEncodedContent(new Dictionary<string, string> { ["t"] = token }));
        await host.Db(async db =>
        {
            var lead = await db.Set<Lead>().SingleAsync(x => x.Id == cLead.GetProperty("id").GetGuid());
            lead.Status = LeadStatuses.Trial;
            foreach (var e in db.Set<NurtureEnrolment>().Where(x => x.SequenceId == seqId)) e.NextDueUtc = DateTime.UtcNow.AddMinutes(-1);
            return await db.SaveChangesAsync();
        });
        await marketing.PostAsync("/api/marketing/engage/run", null);
        Assert.Equal(2, Sent(a));
        Assert.Equal(1, Sent(b));
        Assert.Equal(1, Sent(c));
        var enrolments = await host.Db(db => db.Set<NurtureEnrolment>().Where(x => x.SequenceId == seqId).ToListAsync());
        Assert.Equal(EnrolmentStatuses.Completed, enrolments.Single(e => e.SubscriberId == aId).Status);
        Assert.Contains(enrolments, e => e.StopReason == "Unsubscribed");
        Assert.Contains(enrolments, e => e.StopReason == "Converted");

        // Done: nothing more, ever.
        await marketing.PostAsync("/api/marketing/engage/run", null);
        Assert.Equal(2, Sent(a));
        // Steps can't change once people have joined.
        var change = await marketing.PutAsJsonAsync($"/api/marketing/engage/sequences/{seqId}", new
        {
            name = "Welcome " + tag, enrolTag = tag, steps = new[] { new { contentDraftId = step2, delayDays = 0 } },
        });
        Assert.Equal(HttpStatusCode.Conflict, change.StatusCode);
    }

    [Fact]
    public async Task Sequence_steps_must_be_approved_email_and_campaign_gate_is_checked()
    {
        var host = Start();
        var marketing = await SignIn(host, StaffRole.Marketing);
        var draft = await Json(await marketing.PostAsJsonAsync("/api/marketing/content", new { type = "email", title = "Unapproved", body = "x" }));
        var created = await Json(await marketing.PostAsJsonAsync("/api/marketing/engage/sequences", new
        {
            name = "Unapproved", enrolTag = Tag(), steps = new[] { new { contentDraftId = draft.GetProperty("draft").GetProperty("id").GetGuid(), delayDays = 0 } },
        }));
        var activate = await marketing.PostAsync($"/api/marketing/engage/sequences/{created.GetProperty("id").GetGuid()}/activate", null);
        Assert.Equal(HttpStatusCode.Conflict, activate.StatusCode);

        var paused = await marketing.PostAsJsonAsync("/api/marketing/engage/sequences", new
        {
            name = "Paused campaign", enrolTag = Tag(), campaignId = Guid.NewGuid(),
            steps = new[] { new { contentDraftId = draft.GetProperty("draft").GetProperty("id").GetGuid(), delayDays = 0 } },
        });
        Assert.Equal(HttpStatusCode.Conflict, paused.StatusCode);
        Assert.Contains(host.Gate.Checks, x => x.Channel == "email");
    }

    [Fact]
    public async Task Without_campaigns_set_up_the_fallback_gate_refuses_campaign_work()
    {
        var host = Start(fakeGate: false);
        var marketing = await SignIn(host, StaffRole.Marketing);
        var r = await marketing.PostAsJsonAsync("/api/marketing/results/ad-campaigns/link",
            new { platform = "meta", adCampaign = "Retargeting", campaignId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal("Campaigns aren't set up on this server yet.", (await Json(r)).GetProperty("title").GetString());
    }

    // ---------- SMS ----------

    [Fact]
    public async Task Sms_needs_consent_and_a_mobile_adds_opt_out_and_stop_replies_suppress()
    {
        var host = Start(twilio: true);
        var marketing = await SignIn(host, StaffRole.Marketing);
        var admin = await SignIn(host, StaffRole.Admin);
        var tag = Tag();
        var mobile = "04" + Random.Shared.Next(10_000_000, 99_999_999);
        await AddSubscriber(marketing, null, mobile, tag, emailConsent: false, smsConsent: true);
        await AddSubscriber(marketing, null, "04" + Random.Shared.Next(10_000_000, 99_999_999), tag, emailConsent: false, smsConsent: false);
        var draft = await ApprovedContent(marketing, admin, "sms", "Forms SMS", "Intake forms are live in Kavanii.");

        var check = await Json(await marketing.PostAsJsonAsync("/api/marketing/engage/sms/check", new { contentDraftId = draft }));
        Assert.Equal(1, check.GetProperty("segments").GetInt32());

        var sent = await Json(await marketing.PostAsJsonAsync("/api/marketing/engage/send", new { channel = "sms", contentDraftId = draft, tag }));
        Assert.Equal(1, sent.GetProperty("sent").GetInt32());
        Assert.False(sent.GetProperty("simulated").GetBoolean());
        var (to, body) = host.Twilio.Sms.Last();
        Assert.Equal("+61" + mobile[1..], to);
        Assert.StartsWith("Kavanii Pty Ltd: ", body);
        Assert.EndsWith("Reply STOP to opt out", body);

        // STOP: signed by Twilio suppresses the number; unsigned is refused.
        var form = new Dictionary<string, string> { ["From"] = "+61" + mobile[1..], ["Body"] = "Stop", ["To"] = "+61290000000" };
        var anonymous = host.Anonymous();
        var unsigned = await anonymous.PostAsync("/webhooks/marketing/sms", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.Forbidden, unsigned.StatusCode);
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/marketing/sms") { Content = new FormUrlEncodedContent(form) };
        request.Headers.Add(TwilioSignature.Header, TwilioSignature.Compute(TwilioToken, BaseUrl + "/webhooks/marketing/sms", form));
        Assert.Equal(HttpStatusCode.OK, (await anonymous.SendAsync(request)).StatusCode);
        Assert.True(await host.Db(db => db.Set<MarketingSuppression>().AnyAsync(s => s.Kind == "phone" && s.Value == mobile)));
        Assert.False(await host.Db(db => db.Set<MarketingSubscriber>().Where(s => s.Mobile == mobile).Select(s => s.SmsConsent).SingleAsync()));
        var readd = await marketing.PostAsJsonAsync("/api/marketing/engage/subscribers", new { mobile, smsConsent = new { given = true, source = "x" } });
        Assert.Equal(HttpStatusCode.Conflict, readd.StatusCode);
    }

    [Fact]
    public async Task Sms_is_simulated_without_twilio()
    {
        var host = Start();
        var marketing = await SignIn(host, StaffRole.Marketing);
        var admin = await SignIn(host, StaffRole.Admin);
        var tag = Tag();
        await AddSubscriber(marketing, null, "04" + Random.Shared.Next(10_000_000, 99_999_999), tag, emailConsent: false, smsConsent: true);
        var draft = await ApprovedContent(marketing, admin, "sms", "Sim SMS", "Hello.");
        var before = host.Twilio.Sms.Count;
        var sent = await Json(await marketing.PostAsJsonAsync("/api/marketing/engage/send", new { channel = "sms", contentDraftId = draft, tag }));
        Assert.True(sent.GetProperty("simulated").GetBoolean());
        Assert.Equal(before, host.Twilio.Sms.Count);
    }

    // ---------- Reviews ----------

    [Fact]
    public async Task Reviews_show_a_labelled_sample_until_connected_then_the_real_rating()
    {
        var sampleHost = Start(ready: false);
        var m1 = await SignIn(sampleHost, StaffRole.Sales);
        var sample = await Json(await m1.GetAsync("/api/marketing/reviews"));
        Assert.True(sample.GetProperty("isSample").GetBoolean());
        Assert.False(sample.GetProperty("connected").GetBoolean());

        var host = Start(places: true);
        host.Google.Respond = (url, _) => url.Contains("ChIJ-kavanii")
            ? (HttpStatusCode.OK, """
               {"rating":4.6,"userRatingCount":52,"reviews":[
                 {"rating":5,"text":{"text":"Great software"},"authorAttribution":{"displayName":"Jo"},"publishTime":"2026-11-20T01:00:00Z","relativePublishTimeDescription":"a week ago"},
                 {"rating":3,"text":{"text":"OK"},"authorAttribution":{"displayName":"Lee"},"publishTime":"2026-10-01T01:00:00Z"}]}
               """)
            : (HttpStatusCode.NotFound, "{}");
        var marketing = await SignIn(host, StaffRole.Marketing);
        Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsync("/api/marketing/reviews/refresh", null)).StatusCode);
        var real = await Json(await marketing.GetAsync("/api/marketing/reviews"));
        Assert.False(real.GetProperty("isSample").GetBoolean());
        Assert.Equal(4.6, real.GetProperty("rating").GetDouble());
        Assert.Equal("Jo", real.GetProperty("reviews")[0].GetProperty("author").GetString());
        Assert.Contains(host.Google.Requests, r => r.Headers["X-Goog-FieldMask"] == ReviewsClient.FieldMask);

        // AI reply drafts are only drafts.
        host.Ai.Answer = "Thanks Jo!";
        var draft = await Json(await marketing.PostAsJsonAsync("/api/marketing/reviews/reply-draft", new { author = "Jo", rating = 5, text = "Great software" }));
        Assert.Equal("Thanks Jo!", draft.GetProperty("draft").GetString());
    }

    [Fact]
    public async Task Review_requests_refuse_gating_text_and_never_ask_anyone_twice_in_90_days()
    {
        var host = Start();
        var marketing = await SignIn(host, StaffRole.Marketing);
        var admin = await SignIn(host, StaffRole.Admin);
        var tag = Tag();
        var who = $"rev-{tag}@example.au";
        await AddSubscriber(marketing, who, null, tag);
        var gated = await ApprovedContent(marketing, admin, "email", "Happy?", "If you're happy with Kavanii, leave us a 5 star review!");
        var refused = await marketing.PostAsJsonAsync("/api/marketing/reviews/requests", new { channel = "email", contentDraftId = gated, tag });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("review_text", (await Json(refused)).GetProperty("code").GetString());

        var fair = await ApprovedContent(marketing, admin, "email", "A quick favour", "Would you leave an honest review of Kavanii on Google?");
        var sent = await Json(await marketing.PostAsJsonAsync("/api/marketing/reviews/requests", new { channel = "email", contentDraftId = fair, tag }));
        Assert.Equal(1, sent.GetProperty("sent").GetInt32());
        Assert.Contains("search.google.com/local/writereview?placeid=ChIJ-kavanii", host.Emails.Sent.Last(e => e.To == who).Text);

        var fair2 = await ApprovedContent(marketing, admin, "email", "Another favour", "Got a minute for an honest review?");
        var preview = await Json(await marketing.PostAsJsonAsync("/api/marketing/reviews/requests/preview", new { channel = "email", contentDraftId = fair2, tag }));
        Assert.Equal(0, preview.GetProperty("included").GetInt32());
        Assert.StartsWith("Asked in the last 90 days", preview.GetProperty("exclusions")[0].GetProperty("reason").GetString());

        // 91 days later they can be asked again.
        await host.Db(async db =>
        {
            foreach (var m in db.Set<MarketingMessage>().Where(x => x.Address == who && x.Kind == MessageKinds.ReviewRequest))
                m.CreatedUtc = DateTime.UtcNow.AddDays(-91);
            return await db.SaveChangesAsync();
        });
        var later = await Json(await marketing.PostAsJsonAsync("/api/marketing/reviews/requests/preview", new { channel = "email", contentDraftId = fair2, tag }));
        Assert.Equal(1, later.GetProperty("included").GetInt32());
    }

    // ---------- Results ----------

    [Fact]
    public async Task Ad_spend_import_replaces_the_period_and_results_show_cost_per_lead()
    {
        var host = Start();
        var marketing = await SignIn(host, StaffRole.Marketing);
        var campaignId = Guid.NewGuid();
        var name = "Autumn physio " + Tag();
        host.Gate.Approved[campaignId] = "Autumn physio push";
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-3);
        string Csv(string spend) =>
            $"Campaign report\n\"Some range\"\nDay,Campaign,Currency code,Cost,Impr.,Clicks\n{day:yyyy-MM-dd},{name},AUD,\"{spend}\",1000,10\n" +
            $"{day.AddDays(1):yyyy-MM-dd},{name},AUD,0.00,10,0\nTotal: Account,,AUD,1,,\n";

        var first = await marketing.PostAsync("/api/marketing/results/ad-spend/import?platform=google-ads",
            new StringContent(Csv("1,000.00"), Encoding.UTF8, "text/csv"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var second = await Json(await marketing.PostAsync("/api/marketing/results/ad-spend/import?platform=google-ads",
            new StringContent(Csv("300.00"), Encoding.UTF8, "text/csv")));
        Assert.Equal(2, second.GetProperty("replacedRows").GetInt32());
        Assert.Equal(300m, (await host.Db(db => db.Set<AdSpendDay>().Where(s => s.AdCampaign == name).ToListAsync())).Sum(s => s.Spend));

        // Unmatched until linked.
        var before = await Json(await marketing.GetAsync("/api/marketing/results"));
        Assert.Contains(before.GetProperty("unmatchedAdCampaigns").EnumerateArray(), x => x.GetProperty("adCampaign").GetString() == name);
        Assert.Equal(HttpStatusCode.NoContent, (await marketing.PostAsJsonAsync("/api/marketing/results/ad-campaigns/link",
            new { platform = "google-ads", adCampaign = name, campaignId })).StatusCode);

        // Three leads on the campaign, one of them qualified (demo booked).
        for (var i = 0; i < 3; i++)
        {
            var lead = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads", new { practiceName = $"Result Physio {i} {Guid.NewGuid():N}" }));
            var id = lead.GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.NoContent, (await marketing.PostAsJsonAsync($"/api/marketing/results/leads/{id}/campaign", new { campaignId })).StatusCode);
            if (i == 0) await marketing.PostAsJsonAsync($"/api/marketing/leads/{id}/status", new { status = "demo-booked" });
        }
        var results = await Json(await marketing.GetAsync("/api/marketing/results"));
        var row = results.GetProperty("campaigns").EnumerateArray().Single(c =>
            c.GetProperty("campaignId").ValueKind == JsonValueKind.String && c.GetProperty("campaignId").GetGuid() == campaignId);
        Assert.Equal("Autumn physio push", row.GetProperty("name").GetString());
        Assert.Equal(3, row.GetProperty("leads").GetInt32());
        Assert.Equal(1, row.GetProperty("qualified").GetInt32());
        Assert.Equal(300m, row.GetProperty("adSpend").GetDecimal());
        Assert.Equal(100m, row.GetProperty("costPerLead").GetDecimal());
        Assert.Equal(300m, row.GetProperty("costPerQualified").GetDecimal());
        Assert.Contains(results.GetProperty("spendByPlatform").EnumerateArray(), x => x.GetProperty("platform").GetString() == "google-ads");

        // Linking to a campaign that isn't approved is refused.
        var paused = await marketing.PostAsJsonAsync("/api/marketing/results/ad-campaigns/link",
            new { platform = "google-ads", adCampaign = name, campaignId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, paused.StatusCode);

        // Sales can see results but not import.
        var sales = await SignIn(host, StaffRole.Sales);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/marketing/results")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsync("/api/marketing/results/ad-spend/import?platform=meta",
            new StringContent("x", Encoding.UTF8, "text/csv"))).StatusCode);
    }

    [Fact]
    public async Task Manual_ad_spend_is_validated()
    {
        var host = Start();
        var marketing = await SignIn(host, StaffRole.Marketing);
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PostAsJsonAsync("/api/marketing/results/ad-spend",
            new { platform = "linkedin", date = "2026-11-01", adCampaign = "X", spend = -5 })).StatusCode);
        var ok = await marketing.PostAsJsonAsync("/api/marketing/results/ad-spend",
            new { platform = "linkedin", date = "2026-11-01", adCampaign = "Owners " + Tag(), spend = 120.5 });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var id = (await Json(ok)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await marketing.DeleteAsync($"/api/marketing/results/ad-spend/{id}")).StatusCode);
    }
}
