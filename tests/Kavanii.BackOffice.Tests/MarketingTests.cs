using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Answers Google calls from canned JSON by URL, and records what was asked. Nothing reaches the network.</summary>
public sealed class FakeGoogle : HttpMessageHandler
{
    public List<(HttpMethod Method, string Url, Dictionary<string, string> Headers, string Body)> Requests { get; } = [];

    public Func<string, string, (HttpStatusCode, string)> Respond { get; set; } = (_, _) => (HttpStatusCode.NotFound, "{}");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var url = request.RequestUri!.AbsoluteUri;
        lock (Requests)
            Requests.Add((request.Method, url,
                request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase), body));
        if (url.StartsWith(GoogleAuth.TokenUrl))
            return Json(HttpStatusCode.OK, """{"access_token":"fake-token","expires_in":3600}""");
        var (status, json) = Respond(url, body);
        return Json(status, json);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

public sealed class FakeAi : IAiClient
{
    public List<AiRequest> Requests { get; } = [];
    public string Answer { get; set; } = "# Brief\n\nA short summary.";
    public bool IsConfigured => true;

    public Task<AiResult> CompleteAsync(AiRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        return Task.FromResult(new AiResult(true, Answer, null, "fake"));
    }
}

/// <summary>Phase 4 marketing: research, leads, consent, Spam Act checks, content approval, roles, not-connected states.</summary>
public sealed class MarketingTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static readonly string PlacesJson = """
    {
      "places": [
        {
          "id": "ChIJ-customer",
          "displayName": { "text": "Harbour Physio", "languageCode": "en" },
          "formattedAddress": "1 George St, Sydney NSW 2000, Australia",
          "addressComponents": [
            { "longText": "Sydney", "shortText": "Sydney", "types": ["locality", "political"] },
            { "longText": "New South Wales", "shortText": "NSW", "types": ["administrative_area_level_1", "political"] },
            { "longText": "2000", "shortText": "2000", "types": ["postal_code"] }
          ],
          "location": { "latitude": -33.86, "longitude": 151.2 },
          "nationalPhoneNumber": "(02) 9555 0101",
          "websiteUri": "https://harbourphysio.example.au/",
          "rating": 4.8,
          "userRatingCount": 120,
          "types": ["physiotherapist", "health"]
        },
        {
          "id": "ChIJ-prospect",
          "displayName": { "text": "Bondi Podiatry" },
          "formattedAddress": "5 Campbell Pde, Bondi Beach NSW 2026, Australia",
          "addressComponents": [
            { "longText": "Bondi Beach", "shortText": "Bondi Beach", "types": ["locality"] },
            { "longText": "New South Wales", "shortText": "NSW", "types": ["administrative_area_level_1"] },
            { "longText": "2026", "shortText": "2026", "types": ["postal_code"] }
          ],
          "location": { "latitude": -33.89, "longitude": 151.27 },
          "nationalPhoneNumber": "(02) 9555 0202",
          "rating": 4.6,
          "userRatingCount": 30,
          "types": ["health"]
        }
      ],
      "nextPageToken": "page-2"
    }
    """;

    // ---------- A factory variant with fake Google, fake AI and extra settings ----------

    private sealed record Connected(WebApplicationFactory<Program> App, FakeGoogle Google, FakeAi Ai);

    private Connected Connect(Dictionary<string, string?> settings)
    {
        var google = new FakeGoogle();
        var ai = new FakeAi();
        var app = factory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings));
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton<IAiClient>(ai);
                s.AddHttpClient(MarketingSetup.GoogleHttpClient).ConfigurePrimaryHttpMessageHandler(() => new KeepAlive(google));
            });
        });
        return new Connected(app, google, ai);
    }

    private sealed class KeepAlive(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    /// <summary>Signs in a new staff member of <paramref name="role"/> against any app variant.</summary>
    private static async Task<(HttpClient Client, Guid Id)> SignIn(WebApplicationFactory<Program> app, StaffRole role)
    {
        Guid id;
        string email;
        byte[] secret;
        const string password = "correct-horse-battery-1";
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<StaffUser>>();
            var protector = scope.ServiceProvider.GetRequiredService<MfaSecretProtector>();
            secret = Totp.NewSecret();
            var user = new StaffUser
            {
                Email = $"mkt-{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@kavanii.test", Name = $"Test {role}",
                Role = role, CreatedUtc = DateTime.UtcNow, MfaEnabled = true,
                MfaSecret = protector.Protect(Base32.Encode(secret)),
            };
            user.PasswordHash = hasher.HashPassword(user, password);
            db.StaffUsers.Add(user);
            await db.SaveChangesAsync();
            id = user.Id;
            email = user.Email;
        }
        var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false,
        });
        client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email, password });
        step.EnsureSuccessStatusCode();
        var token = (await Json(step)).GetProperty("mfaToken").GetString();
        (await client.PostAsJsonAsync("/api/auth/mfa",
            new { mfaToken = token, code = Totp.ComputeAt(secret, DateTimeOffset.UtcNow) })).EnsureSuccessStatusCode();
        return (client, id);
    }

    private static async Task<T> Db<T>(WebApplicationFactory<Program> app, Func<BackOfficeDbContext, Task<T>> action)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>());
    }

    private static async Task<Guid> SeedCustomer(WebApplicationFactory<Program> app, string name, string? phone = null,
        string? email = null) => await Db(app, async db =>
    {
        var now = DateTime.UtcNow;
        var account = new BillingAccount
        {
            PracticeId = Guid.NewGuid(), PracticeName = name, Status = BillingStatuses.Active, PlanCode = "KAV102",
            CreatedUtc = now, UpdatedUtc = now,
        };
        db.BillingAccounts.Add(account);
        if (phone is not null || email is not null)
            db.Set<CustomerContact>().Add(new CustomerContact
            {
                AccountId = account.Id, Name = "Owner " + name, Phone = phone, PhoneDigits = PhoneNumbers.Normalise(phone),
                Email = email, CreatedUtc = now, UpdatedUtc = now,
            });
        await db.SaveChangesAsync();
        return account.Id;
    });

    private static async Task<Guid> CreateLead(HttpClient client, object body)
    {
        var r = await client.PostAsJsonAsync("/api/marketing/leads", body);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await Json(r)).GetProperty("id").GetGuid();
    }

    // ---------- Places ----------

    [Fact]
    public void Places_search_response_is_parsed()
    {
        var result = PlacesClient.ParseSearch(PlacesJson);
        Assert.Equal("page-2", result.NextPageToken);
        Assert.Equal(2, result.Places.Count);
        var p = result.Places[0];
        Assert.Equal("ChIJ-customer", p.PlaceId);
        Assert.Equal("Harbour Physio", p.Name);
        Assert.Equal("Sydney", p.Suburb);
        Assert.Equal("NSW", p.State);
        Assert.Equal("2000", p.Postcode);
        Assert.Equal(-33.86, p.Latitude);
        Assert.Equal(120, p.ReviewCount);
        Assert.Equal("physiotherapy", MarketingRules.GuessSpecialty(p.Name, p.Types));
        Assert.Equal("podiatry", MarketingRules.GuessSpecialty("Bondi Podiatry", ["health"]));
        Assert.Contains("places.nationalPhoneNumber", PlacesClient.SearchFieldMask);
        Assert.DoesNotContain(" ", PlacesClient.SearchFieldMask);
    }

    [Fact]
    public async Task Places_search_stores_places_and_flags_existing_customers()
    {
        var c = Connect(new() { ["Google:PlacesApiKey"] = "test-places-key" });
        c.Google.Respond = (url, _) => url == PlacesClient.SearchUrl ? (HttpStatusCode.OK, PlacesJson) : (HttpStatusCode.NotFound, "{}");
        await SeedCustomer(c.App, "Some Other Name Pty Ltd", phone: "+61 2 9555 0101");
        var (sales, _) = await SignIn(c.App, StaffRole.Sales);

        var r = await sales.PostAsJsonAsync("/api/marketing/research/search",
            new { specialty = "physiotherapy", area = "Sydney NSW 2000" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        Assert.Equal("page-2", body.GetProperty("nextPageToken").GetString());
        var items = body.GetProperty("items").EnumerateArray().ToList();
        var customer = items.Single(i => i.GetProperty("placeId").GetString() == "ChIJ-customer");
        var prospect = items.Single(i => i.GetProperty("placeId").GetString() == "ChIJ-prospect");
        Assert.True(customer.GetProperty("alreadyCustomer").GetBoolean());
        Assert.Equal("phone", customer.GetProperty("matchedBy").GetString());
        Assert.False(prospect.GetProperty("alreadyCustomer").GetBoolean());

        // The key travels in the header, never the URL; a field mask is always sent.
        var call = c.Google.Requests.Single(x => x.Url == PlacesClient.SearchUrl);
        Assert.Equal("test-places-key", call.Headers["X-Goog-Api-Key"]);
        Assert.Contains("places.id", call.Headers["X-Goog-FieldMask"]);
        Assert.DoesNotContain("test-places-key", call.Url);
        Assert.Contains("\"regionCode\":\"AU\"", call.Body);

        // Our own customer can't become a lead; the prospect can.
        var refused = await sales.PostAsync($"/api/marketing/research/places/{customer.GetProperty("id").GetGuid()}/lead", null);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var added = await sales.PostAsync($"/api/marketing/research/places/{prospect.GetProperty("id").GetGuid()}/lead", null);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var lead = await Json(added);
        Assert.Equal("places", lead.GetProperty("source").GetString());
        Assert.Equal("podiatry", lead.GetProperty("specialty").GetString());
        Assert.True(lead.GetProperty("score").GetInt32() > 0);

        // Searching again updates the same rows (Place ID is unique).
        Assert.Equal(HttpStatusCode.OK, (await sales.PostAsJsonAsync("/api/marketing/research/search",
            new { specialty = "physiotherapy", area = "Sydney NSW 2000" })).StatusCode);
        Assert.Equal(1, await Db(c.App, db => db.Set<MarketPlace>().CountAsync(p => p.PlaceId == "ChIJ-prospect")));
    }

    [Fact]
    public async Task Stale_places_are_cleared_when_places_is_not_connected()
    {
        var place = new MarketPlace
        {
            PlaceId = "ChIJ-old-" + Guid.NewGuid().ToString("N"), Name = "Old Physio", Phone = "02 9000 0000",
            Latitude = -33, Longitude = 151, FirstSeenUtc = DateTime.UtcNow.AddDays(-60),
            LastRefreshedUtc = DateTime.UtcNow.AddDays(-31),
        };
        await factory.WithDb(async db => { db.Set<MarketPlace>().Add(place); return await db.SaveChangesAsync(); });
        var result = await MarketingJobs.RunDailyAsync(factory.Services, CancellationToken.None);
        Assert.True(result.PlacesCleared >= 1);
        var row = await factory.WithDb(db => db.Set<MarketPlace>().SingleAsync(p => p.Id == place.Id));
        Assert.Equal(place.PlaceId, row.PlaceId);
        Assert.Equal("", row.Name);
        Assert.Null(row.Latitude);
        Assert.Null(row.Phone);
    }

    [Fact]
    public void Customer_matching_uses_phone_website_and_name()
    {
        var index = new MarketingRules.CustomerIndex(
            new() { ["0295550101"] = Guid.Parse("00000000-0000-0000-0000-000000000001") },
            new() { ["smithphysio.com.au"] = Guid.Parse("00000000-0000-0000-0000-000000000002") },
            new(),
            new() { [MarketingRules.NormaliseName("The Kew Chiro Clinic Pty Ltd")] = Guid.Parse("00000000-0000-0000-0000-000000000003") });
        Assert.Equal("phone", index.Match("X", "+61 2 9555 0101", null)!.Value.By);
        Assert.Equal("website", index.Match("Y", null, "https://www.SmithPhysio.com.au/team")!.Value.By);
        Assert.Equal("name", index.Match("Kew Chiro", null, null)!.Value.By);
        Assert.Null(index.Match("Brand New Physio", "0400 000 000", "https://gmail.com"));
        Assert.Null(MarketingRules.Domain("someone@gmail.com"));
    }

    // ---------- Scoring and shortlist ----------

    [Fact]
    public void Lead_score_rewards_fit_and_shortlist_takes_the_best_per_area()
    {
        var strong = new Lead
        {
            PracticeName = "A", Specialty = "physiotherapy", SizeEstimate = LeadSizes.Medium, ReviewCount = 80,
            Rating = 4.7, Website = "https://a.example", Latitude = -33.87, Longitude = 151.21, Suburb = "Sydney",
            State = "NSW", Status = LeadStatuses.DemoBooked, EmailConsent = true,
        };
        var weak = new Lead { PracticeName = "B", Specialty = "florist", Suburb = "Sydney", State = "NSW" };
        var customers = new List<(double, double)> { (-33.86, 151.2) };
        var s1 = MarketingRules.Score(strong, customers);
        var s2 = MarketingRules.Score(weak, customers);
        Assert.Equal(100, s1.Score); // 25+20+10+5+10+10+15+5 = 100, capped
        Assert.Contains(s1.Reasons, r => r.Label.StartsWith("Customer within"));
        Assert.True(s2.Score < 20);
        Assert.Equal(0, MarketingRules.Score(new Lead { Status = LeadStatuses.DoNotContact, Specialty = "physiotherapy" }, customers).Score);

        var leads = Enumerable.Range(1, 8).Select(i => new Lead
        {
            PracticeName = $"P{i}", Score = i * 10, Suburb = i % 2 == 0 ? "Parramatta" : "Penrith", State = "NSW",
        }).Append(new Lead { PracticeName = "Lost", Score = 99, Suburb = "Penrith", State = "NSW", Status = LeadStatuses.Lost })
          .Append(new Lead { PracticeName = "Linked", Score = 98, Suburb = "Penrith", State = "NSW", LinkedAccountId = Guid.NewGuid() })
          .ToList();
        var shortlist = MarketingRules.Shortlist(leads, 2);
        Assert.Equal(4, shortlist.Count);
        Assert.Equal(new[] { "P8", "P6" }, shortlist.Where(l => l.Suburb == "Parramatta").Select(l => l.PracticeName));
        Assert.Equal(new[] { "P7", "P5" }, shortlist.Where(l => l.Suburb == "Penrith").Select(l => l.PracticeName));
    }

    // ---------- Consent, do not contact, calls ----------

    [Fact]
    public async Task Do_not_call_and_do_not_contact_block_calls()
    {
        var sales = await factory.SignedInClient(StaffRole.Sales);
        var id = await CreateLead(sales, new { practiceName = "Callable Chiro " + Guid.NewGuid().ToString("N")[..6], contactPhone = "0412 345 678" });

        var ok = await Json(await sales.GetAsync($"/api/marketing/leads/{id}/call"));
        Assert.True(ok.GetProperty("allowed").GetBoolean());
        Assert.Equal($"#/calls?dial=0412%20345%20678&relatedType=lead&relatedId={id}", ok.GetProperty("link").GetString());

        Assert.Equal(HttpStatusCode.OK, (await sales.PostAsJsonAsync($"/api/marketing/leads/{id}/do-not-call", new { doNotCall = true })).StatusCode);
        var blocked = await Json(await sales.GetAsync($"/api/marketing/leads/{id}/call"));
        Assert.False(blocked.GetProperty("allowed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, blocked.GetProperty("link").ValueKind);

        var id2 = await CreateLead(sales, new { practiceName = "DNC Dental " + Guid.NewGuid().ToString("N")[..6], contactPhone = "0413 000 111", contactEmail = "hello@dncdental.example" });
        Assert.Equal(HttpStatusCode.OK, (await sales.PostAsJsonAsync($"/api/marketing/leads/{id2}/status", new { status = "do-not-contact" })).StatusCode);
        Assert.False((await Json(await sales.GetAsync($"/api/marketing/leads/{id2}/call"))).GetProperty("allowed").GetBoolean());
        // Consent can't be recorded on a do-not-contact lead.
        var consent = await sales.PostAsJsonAsync($"/api/marketing/leads/{id2}/consent", new { channel = "email", given = true, source = "web form" });
        Assert.Equal(HttpStatusCode.Conflict, consent.StatusCode);
        Assert.True(await factory.WithDb(db => db.Set<MarketingSuppression>().AnyAsync(s => s.Value == "hello@dncdental.example")));
    }

    [Fact]
    public async Task Campaign_audience_respects_consent_do_not_contact_and_unsubscribes()
    {
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var suburb = "Testville" + tag;
        async Task<Guid> Lead(string name, string email) =>
            await CreateLead(marketing, new { practiceName = $"{name} {tag}", contactEmail = email, suburb, state = "VIC" });

        var consented = await Lead("Consented Physio", $"yes-{tag}@consented.example");
        var noConsent = await Lead("Quiet Physio", $"no-{tag}@quiet.example");
        var dnc = await Lead("Never Physio", $"never-{tag}@never.example");
        var unsub = await Lead("Gone Physio", $"gone-{tag}@gone.example");
        foreach (var id in new[] { consented, dnc, unsub })
            Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsJsonAsync($"/api/marketing/leads/{id}/consent",
                new { channel = "email", given = true, source = "Expo sign-up sheet" })).StatusCode);
        // Consent needs a source.
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PostAsJsonAsync($"/api/marketing/leads/{noConsent}/consent",
            new { channel = "email", given = true })).StatusCode);
        await marketing.PostAsJsonAsync($"/api/marketing/leads/{dnc}/status", new { status = "do-not-contact" });
        Assert.Equal(HttpStatusCode.NoContent, (await marketing.PostAsJsonAsync("/api/marketing/suppressions",
            new { kind = "email", value = $"GONE-{tag}@gone.example" })).StatusCode);

        // do-not-contact can't be chosen as an audience status.
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PostAsJsonAsync("/api/marketing/campaigns",
            new { name = "Spring " + tag, channel = "email", audienceKind = "leads", suburb, leadStatuses = "new,do-not-contact" })).StatusCode);
        var ok = await marketing.PostAsJsonAsync("/api/marketing/campaigns",
            new { name = "Spring " + tag, channel = "email", audienceKind = "leads", suburb });
        var campaignId = (await Json(ok)).GetProperty("campaign").GetProperty("id").GetGuid();

        var preview = await Json(await marketing.GetAsync($"/api/marketing/campaigns/{campaignId}/preview"));
        var included = preview.GetProperty("recipients").EnumerateArray().Select(r => r.GetProperty("address").GetString()).ToList();
        Assert.Equal(new[] { $"yes-{tag}@consented.example" }, included);
        var reasons = preview.GetProperty("exclusions").EnumerateArray()
            .ToDictionary(e => e.GetProperty("address").GetString()!, e => e.GetProperty("reason").GetString());
        Assert.Equal("No consent", reasons[$"no-{tag}@quiet.example"]);
        Assert.Equal("Unsubscribed", reasons[$"gone-{tag}@gone.example"]);
        Assert.DoesNotContain($"never-{tag}@never.example", included);
    }

    // ---------- Spam Act ----------

    [Fact]
    public void Spam_act_checks_need_approved_content_identification_and_unsubscribe()
    {
        var campaign = new MarketingCampaign { Channel = CampaignChannels.Email };
        var draft = new ContentDraft { Title = "Hello", Status = ContentStatuses.Draft };
        var none = MarketingRules.CampaignChecks(campaign, draft, new MarketingSettings());
        Assert.False(none.Single(c => c.Id == "content").Passed);
        Assert.False(none.Single(c => c.Id == "identify").Passed);
        Assert.False(none.Single(c => c.Id == "unsubscribe").Passed);

        draft.Status = ContentStatuses.Approved;
        var all = MarketingRules.CampaignChecks(campaign, draft, new MarketingSettings
        {
            SenderName = "Kavanii Pty Ltd", SenderContact = "ABN 00 000 000 000, hello@kavanii.com.au",
            PublicBaseUrl = "https://backoffice.kavanii.test",
        });
        Assert.All(all, c => Assert.True(c.Passed));
        Assert.Contains("Unsubscribe: https://x/u", MarketingRules.Footer(new MarketingSettings
        {
            SenderName = "Kavanii", SenderContact = "hello@kavanii.com.au",
        }, "https://x/u"));
        // Ads don't go to individuals, so only the content check applies.
        Assert.Single(MarketingRules.CampaignChecks(new MarketingCampaign { Channel = CampaignChannels.Ads }, draft, new MarketingSettings()));
    }

    [Fact]
    public async Task Sending_is_blocked_until_spam_act_settings_exist_and_then_only_recorded()
    {
        // Without sender settings: blocked.
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var approver = await factory.SignedInClient(StaffRole.Admin);
        async Task<Guid> ApprovedDraft(HttpClient author, HttpClient other)
        {
            var d = await Json(await author.PostAsJsonAsync("/api/marketing/content",
                new { type = "email", title = "Autumn offer", body = "Hello from Kavanii." }));
            var id = d.GetProperty("draft").GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/marketing/content/{id}/submit", null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await other.PostAsync($"/api/marketing/content/{id}/approve", null)).StatusCode);
            return id;
        }
        var tag = Guid.NewGuid().ToString("N")[..6];
        var leadId = await CreateLead(marketing, new { practiceName = "Send Physio " + tag, contactEmail = $"send-{tag}@example.au", suburb = "Sendtown" + tag });
        await marketing.PostAsJsonAsync($"/api/marketing/leads/{leadId}/consent", new { channel = "email", given = true, source = "web form" });
        var draftId = await ApprovedDraft(marketing, approver);
        var created = await Json(await marketing.PostAsJsonAsync("/api/marketing/campaigns",
            new { name = "Blocked " + tag, channel = "email", suburb = "Sendtown" + tag, contentDraftId = draftId }));
        var campaignId = created.GetProperty("campaign").GetProperty("id").GetGuid();
        var blocked = await marketing.PostAsync($"/api/marketing/campaigns/{campaignId}/send", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("checks_failed", (await Json(blocked)).GetProperty("code").GetString());

        // With identification and an unsubscribe address: recorded, never sent.
        var c = Connect(new()
        {
            ["Marketing:SenderName"] = "Kavanii Pty Ltd",
            ["Marketing:SenderContact"] = "hello@kavanii.com.au",
            ["Marketing:PublicBaseUrl"] = "https://backoffice.kavanii.test",
        });
        var (m2, _) = await SignIn(c.App, StaffRole.Marketing);
        var sent = await m2.PostAsync($"/api/marketing/campaigns/{campaignId}/send", null);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        var result = await Json(sent);
        Assert.Equal(0, result.GetProperty("sent").GetInt32());
        Assert.Equal(1, result.GetProperty("recorded").GetInt32());
        var sends = await Db(c.App, db => db.Set<CampaignSend>().Where(s => s.CampaignId == campaignId).ToListAsync());
        Assert.Equal("not-sent", Assert.Single(sends).Status);
        Assert.Equal(CampaignStatuses.Recorded,
            await Db(c.App, db => db.Set<MarketingCampaign>().Where(x => x.Id == campaignId).Select(x => x.Status).SingleAsync()));
    }

    [Fact]
    public async Task Unsubscribe_link_suppresses_the_address_and_withdraws_consent()
    {
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var email = $"unsub-{Guid.NewGuid():N}@example.au";
        var id = await CreateLead(marketing, new { practiceName = "Unsub Osteo " + email[6..12], contactEmail = email });
        await marketing.PostAsJsonAsync($"/api/marketing/leads/{id}/consent", new { channel = "email", given = true, source = "web form" });
        var token = factory.Services.GetRequiredService<UnsubscribeTokens>().Create("email", email);

        var anonymous = factory.Client(withHeader: false);
        // Opening the link only shows the button (mail scanners open every link).
        var page = await anonymous.GetAsync("/api/marketing/unsubscribe?t=" + Uri.EscapeDataString(token));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("<form method=\"post\"", await page.Content.ReadAsStringAsync());
        Assert.False(await factory.WithDb(db => db.Set<MarketingSuppression>().AnyAsync(s => s.Kind == "email" && s.Value == email)));
        var r = await anonymous.PostAsync("/m/unsubscribe", new FormUrlEncodedContent(new Dictionary<string, string> { ["t"] = token }));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("unsubscribed", await r.Content.ReadAsStringAsync());
        Assert.True(await factory.WithDb(db => db.Set<MarketingSuppression>().AnyAsync(s => s.Kind == "email" && s.Value == email)));
        Assert.False((await Json(await marketing.GetAsync($"/api/marketing/leads/{id}"))).GetProperty("email").GetProperty("given").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.GetAsync("/api/marketing/unsubscribe?t=forged")).StatusCode);
    }

    // ---------- Content approval ----------

    [Fact]
    public async Task Content_needs_a_second_person_to_approve_unless_platform_owner()
    {
        var author = await factory.SignedInClient(StaffRole.Marketing);
        var other = await factory.SignedInClient(StaffRole.Marketing);
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);

        var d = await Json(await author.PostAsJsonAsync("/api/marketing/content",
            new { type = "blog", title = "Five ways to cut no-shows", body = "Draft body" }));
        var id = d.GetProperty("draft").GetProperty("id").GetGuid();
        // Can't approve a draft that isn't in review.
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsync($"/api/marketing/content/{id}/approve", null)).StatusCode);
        await author.PostAsync($"/api/marketing/content/{id}/submit", null);
        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsync($"/api/marketing/content/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsync($"/api/marketing/content/{id}/approve", null)).StatusCode);

        // Editing approved content sends it back to draft with a new version.
        var edited = await Json(await author.PutAsJsonAsync($"/api/marketing/content/{id}",
            new { title = "Five ways to cut no-shows", body = "Changed body" }));
        Assert.Equal("draft", edited.GetProperty("draft").GetProperty("status").GetString());
        Assert.Equal(2, edited.GetProperty("draft").GetProperty("version").GetInt32());
        Assert.Equal(2, edited.GetProperty("versions").GetArrayLength());

        // Publishing needs approval and records the address (no CMS).
        await author.PostAsync($"/api/marketing/content/{id}/submit", null);
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsync($"/api/marketing/content/{id}/approve", null)).StatusCode);
        var published = await Json(await author.PostAsJsonAsync($"/api/marketing/content/{id}/publish", new { url = "https://kavanii.com.au/blog/no-shows" }));
        Assert.Equal("published", published.GetProperty("draft").GetProperty("status").GetString());

        // A Platform Owner may approve their own.
        var own = await Json(await owner.PostAsJsonAsync("/api/marketing/content", new { type = "social", title = "Post", body = "Hi" }));
        var ownId = own.GetProperty("draft").GetProperty("id").GetGuid();
        await owner.PostAsync($"/api/marketing/content/{ownId}/submit", null);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"/api/marketing/content/{ownId}/approve", null)).StatusCode);

        // Audit rows never carry the body.
        var details = await factory.WithDb(db => db.AuditEvents.Where(a => a.Action == MarketingAuditActions.Content)
            .Select(a => a.Detail ?? "").ToListAsync());
        Assert.DoesNotContain(details, x => x.Contains("Changed body") || x.Contains("Draft body"));
    }

    // ---------- AI ----------

    [Fact]
    public async Task Competitor_brief_and_content_draft_use_the_ai_client_with_the_right_purpose()
    {
        var c = Connect(new());
        var (marketing, _) = await SignIn(c.App, StaffRole.Marketing);
        var comp = await Json(await marketing.PostAsJsonAsync("/api/marketing/competitors",
            new { name = "Rival PMS " + Guid.NewGuid().ToString("N")[..4], website = "https://rival.example" }));
        var id = comp.GetProperty("id").GetGuid();
        var brief = await marketing.PostAsJsonAsync($"/api/marketing/competitors/{id}/brief", new { text = "Pricing: $99 a month per practitioner." });
        Assert.Equal(HttpStatusCode.OK, brief.StatusCode);
        Assert.False(string.IsNullOrEmpty((await Json(brief)).GetProperty("researchBrief").GetString()));
        var request = c.Ai.Requests.Single(r => r.Purpose == "competitor-brief");
        Assert.False(request.CustomerSensitive);
        Assert.Contains("$99", request.Messages[0].Text);

        c.Ai.Answer = "# Cutting no-shows\n\nBody text.";
        var draft = await Json(await marketing.PostAsJsonAsync("/api/marketing/content/ai-draft",
            new { type = "blog", brief = "No-show reminders for physios", targetKeyword = "physio no-shows" }));
        Assert.Equal("Cutting no-shows", draft.GetProperty("draft").GetProperty("title").GetString());
        Assert.True(draft.GetProperty("draft").GetProperty("aiDrafted").GetBoolean());
        Assert.Equal("draft", draft.GetProperty("draft").GetProperty("status").GetString());
        Assert.Contains(c.Ai.Requests, r => r.Purpose == "content-draft");

        // Without AI configured: 503, nothing created.
        var plain = await factory.SignedInClient(StaffRole.Marketing);
        var r2 = await plain.PostAsJsonAsync($"/api/marketing/competitors/{id}/brief", new { text = "x" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r2.StatusCode);
    }

    // ---------- Leads: convert and link ----------

    [Fact]
    public async Task Converting_a_lead_makes_a_sales_task_and_links_when_the_practice_signs_up()
    {
        var sales = await factory.SignedInClient(StaffRole.Sales);
        var name = "Brand New Psychology " + Guid.NewGuid().ToString("N")[..6];
        var id = await CreateLead(sales, new { practiceName = name, contactEmail = "owner@brandnewpsych.example" });
        var converted = await Json(await sales.PostAsync($"/api/marketing/leads/{id}/convert", null));
        Assert.Equal("won", converted.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, converted.GetProperty("linkedAccountId").ValueKind);
        Assert.True(await factory.WithDb(db => db.Set<SalesTask>().AnyAsync(t => t.AccountId == id && t.Kind == "lead-signup")));

        // A customer with the same name arrives from Kavanii; linking finds it.
        var account = await factory.SeedAccount(a => a.PracticeName = name + " Pty Ltd");
        var linked = await factory.WithDb(db => MarketingRules.LinkWonLeadsAsync(db, DateTime.UtcNow, CancellationToken.None));
        Assert.True(linked >= 1);
        var lead = await Json(await sales.GetAsync($"/api/marketing/leads/{id}"));
        Assert.Equal(account.Id, lead.GetProperty("linkedAccountId").GetGuid());

        // A new lead for an existing customer is refused.
        var again = await sales.PostAsJsonAsync("/api/marketing/leads", new { practiceName = name });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    // ---------- Roles ----------

    [Theory]
    [InlineData(StaffRole.Support)]
    [InlineData(StaffRole.Billing)]
    [InlineData(StaffRole.Technical)]
    public async Task Other_roles_get_403(StaffRole role)
    {
        var client = await factory.SignedInClient(role);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/marketing/leads")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/marketing/connections")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/marketing/leads", new { practiceName = "X" })).StatusCode);
    }

    [Fact]
    public async Task Sales_work_leads_but_cannot_change_campaigns_content_or_seo()
    {
        var sales = await factory.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/marketing/leads")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/marketing/campaigns")).StatusCode);
        await CreateLead(sales, new { practiceName = "Sales Lead " + Guid.NewGuid().ToString("N")[..6] });
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/marketing/campaigns", new { name = "X", channel = "email" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/marketing/content", new { type = "blog", title = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/marketing/seo/keywords", new { keyword = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/marketing/competitors", new { name = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.Client().GetAsync("/api/marketing/leads")).StatusCode);
    }

    // ---------- Not connected / connected ----------

    [Fact]
    public async Task Google_features_say_which_settings_are_missing()
    {
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var connections = await Json(await marketing.GetAsync("/api/marketing/connections"));
        foreach (var name in new[] { "places", "searchConsole", "analytics", "ads" })
            Assert.False(connections.GetProperty(name).GetProperty("connected").GetBoolean());
        Assert.Contains("Google:PlacesApiKey", connections.GetProperty("places").GetProperty("missingSettings").EnumerateArray().Select(x => x.GetString()));

        async Task Expect503(HttpResponseMessage r, string setting)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            var body = await Json(r);
            Assert.Equal("not_connected", body.GetProperty("code").GetString());
            Assert.Contains(body.GetProperty("missingSettings").EnumerateArray(), x => x.GetString()!.Contains(setting));
        }
        await Expect503(await marketing.PostAsJsonAsync("/api/marketing/research/search", new { specialty = "physio", area = "Perth" }), "Google:PlacesApiKey");
        await Expect503(await marketing.GetAsync("/api/marketing/seo/search-console"), "Google:ServiceAccountJson");
        await Expect503(await marketing.GetAsync("/api/marketing/analytics"), "Google:Ga4PropertyId");
        await Expect503(await marketing.GetAsync("/api/marketing/ads/campaigns"), "GoogleAds:DeveloperToken");

        // Manual parts still work.
        Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsJsonAsync("/api/marketing/seo/keywords",
            new { keyword = "physio software " + Guid.NewGuid().ToString("N")[..4], targetPage = "/physio" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await marketing.GetAsync("/api/marketing/seo/keywords")).StatusCode);
        var prompt = await Json(await marketing.PostAsJsonAsync("/api/marketing/visibility/prompts",
            new { text = "best practice management software for physios in Australia" }));
        var check = await Json(await marketing.PostAsJsonAsync($"/api/marketing/visibility/prompts/{prompt.GetProperty("id").GetGuid()}/checks",
            new { engine = "ChatGPT", resultText = "Popular options include Kavanii and others." }));
        Assert.True(check.GetProperty("kavaniiMentioned").GetBoolean());
    }

    [Fact]
    public async Task Search_console_ads_and_keyword_snapshots_read_from_google_when_connected()
    {
        var c = Connect(new()
        {
            ["Google:OAuthClientId"] = "cid", ["Google:OAuthClientSecret"] = "csecret", ["Google:OAuthRefreshToken"] = "rt",
            ["GoogleAds:DeveloperToken"] = "devtoken", ["GoogleAds:CustomerId"] = "123-456-7890",
            ["GoogleAds:LoginCustomerId"] = "111-222-3333", ["GoogleAds:RefreshToken"] = "ads-rt",
        });
        c.Google.Respond = (url, _) =>
            url.Contains("searchAnalytics/query")
                ? (HttpStatusCode.OK, """{"rows":[{"keys":["physio software"],"clicks":12,"impressions":340,"ctr":0.035,"position":6.4}]}""")
                : url.Contains("googleAds:search")
                    ? (HttpStatusCode.OK, """{"results":[{"campaign":{"resourceName":"customers/1/campaigns/9","id":"9","name":"Physio AU","status":"ENABLED"},"metrics":{"costMicros":"125500000","clicks":"40","impressions":"900","conversions":5.0}}]}""")
                    : (HttpStatusCode.NotFound, "{}");
        var (marketing, _) = await SignIn(c.App, StaffRole.Marketing);

        var sc = await marketing.GetAsync("/api/marketing/seo/search-console?days=28");
        Assert.Equal(HttpStatusCode.OK, sc.StatusCode);
        var scBody = await Json(sc);
        Assert.Equal(12, scBody.GetProperty("totals").GetProperty("clicks").GetDouble());
        Assert.Contains(c.Google.Requests, r => r.Url.Contains("sc-domain%3Akavanii.com.au") && r.Headers["Authorization"] == "Bearer fake-token");

        var ads = await Json(await marketing.GetAsync("/api/marketing/ads/campaigns?days=30"));
        var row = ads.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(125.5m, row.GetProperty("cost").GetDecimal());
        Assert.Equal(25.1m, row.GetProperty("costPerConversion").GetDecimal());
        var adsCall = c.Google.Requests.Single(r => r.Url.Contains("googleAds:search"));
        Assert.Contains("/customers/1234567890/", adsCall.Url);
        Assert.Equal("devtoken", adsCall.Headers["developer-token"]);
        Assert.Equal("1112223333", adsCall.Headers["login-customer-id"]);
        Assert.StartsWith("SELECT", JsonDocument.Parse(adsCall.Body).RootElement.GetProperty("query").GetString());

        // Daily job stores a keyword snapshot from Search Console.
        Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsJsonAsync("/api/marketing/seo/keywords", new { keyword = "physio software" })).StatusCode);
        var daily = await MarketingJobs.RunDailyAsync(c.App.Services, CancellationToken.None);
        Assert.True(daily.KeywordsSnapshotted >= 1);
        var keyword = await Db(c.App, db => db.Set<KeywordTrack>().SingleAsync(k => k.Keyword == "physio software"));
        Assert.Equal(6.4, keyword.CurrentPosition);
        // Secrets never reach the audit log.
        var audit = await Db(c.App, db => db.AuditEvents.Select(a => (a.Detail ?? "") + (a.Target ?? "")).ToListAsync());
        Assert.DoesNotContain(audit, a => a.Contains("devtoken") || a.Contains("csecret") || a.Contains("fake-token"));
    }
}
