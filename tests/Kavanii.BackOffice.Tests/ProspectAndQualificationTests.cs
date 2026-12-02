using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>A campaign gate the test controls: allowed unless the campaign is listed as refused (paused, not approved).</summary>
public sealed class FakeCampaignGate : ICampaignGate
{
    public Dictionary<Guid, CampaignGateResult> Refused { get; } = [];

    public Task<CampaignGateResult> CheckAsync(Guid campaignId, string? channel, CancellationToken ct) =>
        Task.FromResult(Refused.TryGetValue(campaignId, out var no) ? no : CampaignGateResult.Ok("Test campaign"));
}

/// <summary>Answers page fetches from a dictionary (absolute URL to status and body), records every request. No internet.</summary>
public sealed class FakeWebFetcher : IWebPageFetcher
{
    public Dictionary<string, (int Status, string Body)> Pages { get; } = [];
    public List<string> Requested { get; } = [];

    public Task<WebPage> FetchAsync(Uri url, CancellationToken ct)
    {
        lock (Requested) Requested.Add(url.AbsoluteUri);
        return Task.FromResult(Pages.TryGetValue(url.AbsoluteUri, out var page)
            ? new WebPage(url, page.Status, "text/html", page.Body)
            : new WebPage(url, 404, "text/html", ""));
    }
}

/// <summary>Prospect review, the contact finder (robots, SSRF, fill blanks only), merging, scoring and MQL, handover, attribution.</summary>
public sealed class ProspectAndQualificationTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private sealed record App(WebApplicationFactory<Program> Factory, FakeCampaignGate Gate, FakeWebFetcher Web,
        FakeGoogle Google, FakeAi? Ai);

    private App Connect(bool ai = false, Dictionary<string, string?>? settings = null)
    {
        var gate = new FakeCampaignGate();
        var web = new FakeWebFetcher();
        var google = new FakeGoogle();
        var fakeAi = ai ? new FakeAi { Answer = "## Who they are\n- AI briefing" } : null;
        var app = factory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings ?? new() { ["Google:PlacesApiKey"] = "test-key" }));
            b.ConfigureTestServices(s =>
            {
                s.AddScoped<ICampaignGate>(_ => gate);
                s.AddSingleton<IWebPageFetcher>(web);
                if (fakeAi is not null) s.AddSingleton<IAiClient>(fakeAi);
                s.AddHttpClient(MarketingSetup.GoogleHttpClient).ConfigurePrimaryHttpMessageHandler(() => new KeepAlive(google));
            });
        });
        return new App(app, gate, web, google, fakeAi);
    }

    private sealed class KeepAlive(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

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
                Email = $"pq-{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@kavanii.test", Name = $"PQ {role}",
                Role = role, CreatedUtc = DateTime.UtcNow, MfaEnabled = true, MfaSecret = protector.Protect(Base32.Encode(secret)),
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

    private static Task<Prospect> SeedProspect(WebApplicationFactory<Program> app, Guid campaignId, Action<Prospect>? change = null) =>
        Db(app, async db =>
        {
            var now = DateTime.UtcNow;
            var p = new Prospect
            {
                CampaignId = campaignId, PlaceId = "ChIJ-seed-" + Guid.NewGuid().ToString("N"),
                Name = "Seeded Physio " + Guid.NewGuid().ToString("N")[..6], Suburb = "Sydney", State = "NSW",
                Specialty = "physiotherapy", SourceUrl = "https://www.google.com/maps/place/?q=place_id:x",
                RetrievedUtc = now, CreatedUtc = now, UpdatedUtc = now,
            };
            change?.Invoke(p);
            db.Set<Prospect>().Add(p);
            await db.SaveChangesAsync();
            return p;
        });

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private static string PlacesJson(string tag) => $$"""
    {
      "places": [
        {
          "id": "ChIJ-{{tag}}-a",
          "displayName": { "text": "Sunrise Physio {{tag}}" },
          "addressComponents": [
            { "longText": "Manly", "shortText": "Manly", "types": ["locality"] },
            { "longText": "New South Wales", "shortText": "NSW", "types": ["administrative_area_level_1"] }
          ],
          "nationalPhoneNumber": "(02) 9876 0000",
          "websiteUri": "https://sunrise-{{tag}}.example.au/",
          "types": ["physiotherapist"]
        },
        {
          "displayName": { "text": "No Source Practice" }
        }
      ]
    }
    """;

    // ---------- The fallback gate ----------

    [Fact]
    public async Task Without_campaigns_the_fallback_gate_refuses_research_and_pushes()
    {
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var campaignId = Guid.NewGuid();
        var r = await marketing.PostAsJsonAsync("/api/marketing/prospects/research", new { campaignId, sample = true });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains(NoCampaignsYetGate.Message, await r.Content.ReadAsStringAsync());

        var p = await factory.WithDb(async db =>
        {
            var row = new Prospect
            {
                CampaignId = campaignId, Name = "Gate Physio", Phone = "02 9555 1212", Status = ProspectStatuses.Approved,
                SourceUrl = "https://www.google.com/maps/place/?q=place_id:gate", RetrievedUtc = DateTime.UtcNow,
                CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            };
            db.Set<Prospect>().Add(row);
            await db.SaveChangesAsync();
            return row;
        });
        var push = await marketing.PostAsync($"/api/marketing/prospects/{p.Id}/push", null);
        Assert.Equal(HttpStatusCode.Conflict, push.StatusCode);
        Assert.Equal("campaign_blocked", (await Json(push)).GetProperty("code").GetString());
    }

    // ---------- Research and provenance ----------

    [Fact]
    public async Task Research_needs_an_allowed_campaign_and_records_provenance()
    {
        var c = Connect();
        var tag = Tag();
        c.Google.Respond = (url, _) => url == PlacesClient.SearchUrl ? (HttpStatusCode.OK, PlacesJson(tag)) : (HttpStatusCode.NotFound, "{}");
        var (marketing, _) = await SignIn(c.Factory, StaffRole.Marketing);
        var campaignId = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.BadRequest,
            (await marketing.PostAsJsonAsync("/api/marketing/prospects/research", new { specialty = "physiotherapy", area = "Manly" })).StatusCode);

        c.Gate.Refused[campaignId] = CampaignGateResult.No(409, "This campaign is paused.");
        var paused = await marketing.PostAsJsonAsync("/api/marketing/prospects/research",
            new { campaignId, specialty = "physiotherapy", area = "Manly" });
        Assert.Equal(HttpStatusCode.Conflict, paused.StatusCode);
        Assert.Contains("paused", (await Json(paused)).GetProperty("title").GetString());
        Assert.DoesNotContain(c.Google.Requests, x => x.Url == PlacesClient.SearchUrl);

        c.Gate.Refused.Remove(campaignId);
        var r = await marketing.PostAsJsonAsync("/api/marketing/prospects/research",
            new { campaignId, specialty = "physiotherapy", area = "Manly" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        Assert.Equal(1, body.GetProperty("added").GetInt32());
        var row = body.GetProperty("items").EnumerateArray().Single();
        Assert.Equal($"ChIJ-{tag}-a", row.GetProperty("placeId").GetString());
        Assert.Equal("google-places", row.GetProperty("sourceName").GetString());
        Assert.StartsWith("https://www.google.com/maps/place/?q=place_id:ChIJ-", row.GetProperty("sourceUrl").GetString());
        Assert.True(row.GetProperty("retrievedUtc").GetDateTime() > DateTime.UtcNow.AddMinutes(-5));
        Assert.Equal("pending", row.GetProperty("status").GetString());
        Assert.False(row.GetProperty("isSample").GetBoolean());

        // Every stored prospect has a source.
        Assert.False(await Db(c.Factory, db => db.Set<Prospect>().AnyAsync(p => p.SourceUrl == "")));
    }

    [Fact]
    public void Rows_without_a_source_are_dropped()
    {
        var none = new PlaceResult("", "Mystery Clinic", null, null, null, null, null, null, "02 9000 0000", null, null, null, []);
        Assert.Null(MarketingEndpoints.ProspectFromPlace(none, Guid.NewGuid(), DateTime.UtcNow));
        var real = none with { PlaceId = "ChIJ-real" };
        var p = MarketingEndpoints.ProspectFromPlace(real, Guid.NewGuid(), DateTime.UtcNow)!;
        Assert.Equal("https://www.google.com/maps/place/?q=place_id:ChIJ-real", p.SourceUrl);
        Assert.Equal(ProspectSources.GooglePlaces, p.SourceName);
    }

    [Fact]
    public async Task Sample_rows_are_labelled_and_never_become_leads()
    {
        var c = Connect();
        var (marketing, _) = await SignIn(c.Factory, StaffRole.Marketing);
        var campaignId = Guid.NewGuid();
        var r = await Json(await marketing.PostAsJsonAsync("/api/marketing/prospects/research", new { campaignId, sample = true }));
        var rows = r.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(5, rows.Count);
        Assert.All(rows, x =>
        {
            Assert.True(x.GetProperty("isSample").GetBoolean());
            Assert.Equal("sample", x.GetProperty("sourceName").GetString());
        });
        var id = rows[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await marketing.PutAsJsonAsync($"/api/marketing/prospects/{id}", new { email = "a@b.example" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsync($"/api/marketing/prospects/{id}/approve", null)).StatusCode);
        var push = await marketing.PostAsync($"/api/marketing/prospects/{id}/push", null);
        Assert.Equal(HttpStatusCode.Conflict, push.StatusCode);
        Assert.Contains("Sample", (await Json(push)).GetProperty("title").GetString());
    }

    // ---------- Review, approve before push, pause ----------

    [Fact]
    public async Task Only_approved_prospects_with_a_contact_can_be_pushed_and_pausing_blocks_pushes()
    {
        var c = Connect();
        var (marketing, _) = await SignIn(c.Factory, StaffRole.Marketing);
        var campaignId = Guid.NewGuid();
        var tag = Tag();
        var p = await SeedProspect(c.Factory, campaignId, x => x.Name = "Review Physio " + tag);

        // Pending can't be pushed.
        var early = await marketing.PostAsync($"/api/marketing/prospects/{p.Id}/push", null);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Contains("Approve", (await Json(early)).GetProperty("title").GetString());

        // Approved but with no email or phone can't either.
        Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsync($"/api/marketing/prospects/{p.Id}/approve", null)).StatusCode);
        var noContact = await marketing.PostAsync($"/api/marketing/prospects/{p.Id}/push", null);
        Assert.Equal(HttpStatusCode.Conflict, noContact.StatusCode);
        Assert.Contains("email or phone", (await Json(noContact)).GetProperty("title").GetString());

        // Bad edits are refused; good ones saved.
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PutAsJsonAsync($"/api/marketing/prospects/{p.Id}", new { email = "nope" })).StatusCode);
        var edited = await Json(await marketing.PutAsJsonAsync($"/api/marketing/prospects/{p.Id}", new { email = $" Hello@Review{tag}.Example ", phone = "" }));
        Assert.Equal($"hello@review{tag}.example", edited.GetProperty("email").GetString());
        Assert.True(edited.GetProperty("canPush").GetBoolean());

        // Pausing the campaign blocks the push.
        c.Gate.Refused[campaignId] = CampaignGateResult.No(409, "This campaign is paused.");
        var paused = await marketing.PostAsync($"/api/marketing/prospects/{p.Id}/push", null);
        Assert.Equal(HttpStatusCode.Conflict, paused.StatusCode);
        Assert.Equal("campaign_blocked", (await Json(paused)).GetProperty("code").GetString());

        c.Gate.Refused.Remove(campaignId);
        var pushed = await Json(await marketing.PostAsync($"/api/marketing/prospects/{p.Id}/push", null));
        Assert.Equal("created", pushed.GetProperty("result").GetString());
        var leadId = pushed.GetProperty("leadId").GetGuid();
        var lead = await Db(c.Factory, db => db.Set<Lead>().SingleAsync(l => l.Id == leadId));
        Assert.Equal(campaignId, lead.SourceCampaignId);
        Assert.Equal(AttributionChannels.Research, lead.Channel);
        Assert.Equal("pushed", pushed.GetProperty("prospect").GetProperty("status").GetString());

        // Rejecting a second one, and auditing.
        var other = await SeedProspect(c.Factory, campaignId);
        var rejected = await Json(await marketing.PostAsJsonAsync($"/api/marketing/prospects/{other.Id}/reject", new { reason = "Not a clinic" }));
        Assert.Equal("rejected", rejected.GetProperty("status").GetString());
        var actions = await Db(c.Factory, db => db.AuditEvents.Where(a => a.Target == $"prospect {p.Id}").Select(a => a.Action).ToListAsync());
        Assert.Contains(ProspectAuditActions.Approve, actions);
        Assert.Contains(ProspectAuditActions.Push, actions);
    }

    [Fact]
    public async Task Approving_finds_contacts_on_the_website_and_fills_only_blank_fields()
    {
        var c = Connect();
        var (marketing, _) = await SignIn(c.Factory, StaffRole.Marketing);
        var campaignId = Guid.NewGuid();
        var site = $"https://coastal-{Tag()}.example.au/";
        c.Web.Pages[site + "robots.txt"] = (200, "User-agent: *\nDisallow: /private\n");
        c.Web.Pages[site] = (200, $"""
            <html><body><a href="/contact-us">Contact</a> <a href="/about">About us</a> <a href="/private/team">Team</a>
            <a href="https://elsewhere.example/contact">Partner</a></body></html>
            """);
        c.Web.Pages[site + "contact-us"] = (200, """
            <p>Email <a href="mailto:Reception@coastal.example.au">us</a> or call <a href="tel:+61 2 9876 5432">02 9876 5432</a>.</p>
            <p>Mobile 0412 345 678</p><script>var x = "tracker@sentry.io";</script>
            """);
        c.Web.Pages[site + "about"] = (200, "<p>We're a friendly team.</p>");

        var p = await SeedProspect(c.Factory, campaignId, x => { x.Website = site; x.Phone = "(02) 9111 2222"; });
        var approved = await Json(await marketing.PostAsync($"/api/marketing/prospects/{p.Id}/approve", null));
        Assert.Equal("found", approved.GetProperty("contactCheck").GetString());
        Assert.Equal("reception@coastal.example.au", approved.GetProperty("email").GetString());
        Assert.Equal("(02) 9111 2222", approved.GetProperty("phone").GetString()); // kept: only blanks are filled
        Assert.Equal(new[] { "email" }, approved.GetProperty("filledFromWebsite").EnumerateArray().Select(x => x.GetString()));
        var phones = approved.GetProperty("foundPhones").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("+61 2 9876 5432", phones);
        Assert.Contains("0412 345 678", phones);
        Assert.DoesNotContain("tracker@sentry.io", approved.GetProperty("foundEmails").EnumerateArray().Select(x => x.GetString()));
        var pages = approved.GetProperty("pagesRead").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains(site + "contact-us", pages);
        Assert.True(pages.Count <= 5);
        Assert.NotNull(approved.GetProperty("contactCheckedUtc").GetString());
        // robots.txt disallowed /private, and other sites are never read.
        Assert.DoesNotContain(c.Web.Requested, u => u.Contains("/private"));
        Assert.DoesNotContain(c.Web.Requested, u => u.Contains("elsewhere.example"));
    }

    [Fact]
    public async Task Bulk_find_contacts_runs_for_approved_prospects()
    {
        var c = Connect();
        var (marketing, _) = await SignIn(c.Factory, StaffRole.Marketing);
        var campaignId = Guid.NewGuid();
        var site = $"https://bulk-{Tag()}.example.au/";
        c.Web.Pages[site] = (200, "<p>Call us on 1300 123 456</p>");
        var a = await SeedProspect(c.Factory, campaignId, x => { x.Website = site; x.Status = ProspectStatuses.Approved; });
        var pending = await SeedProspect(c.Factory, campaignId, x => x.Website = site);
        var r = await Json(await marketing.PostAsJsonAsync("/api/marketing/prospects/bulk", new { campaignId, action = "find-contacts" }));
        Assert.Equal(1, r.GetProperty("done").GetInt32());
        var row = await Db(c.Factory, db => db.Set<Prospect>().SingleAsync(x => x.Id == a.Id));
        Assert.Equal("1300 123 456", row.Phone);
        Assert.Null((await Db(c.Factory, db => db.Set<Prospect>().SingleAsync(x => x.Id == pending.Id))).ContactCheckedUtc);

        var bulk = await Json(await marketing.PostAsJsonAsync("/api/marketing/prospects/bulk",
            new { ids = new[] { pending.Id }, action = "push" }));
        Assert.Equal(1, bulk.GetProperty("failed").GetInt32());
    }

    // ---------- Contact finder ----------

    [Fact]
    public async Task Contact_finder_respects_robots_and_never_guesses()
    {
        var web = new FakeWebFetcher();
        var finder = new ContactFinder(web);
        web.Pages["https://blocked.example.au/robots.txt"] = (200, "User-agent: *\nDisallow: /\n");
        var blocked = await finder.FindAsync("blocked.example.au", CancellationToken.None);
        Assert.Equal(ContactCheckOutcomes.Blocked, blocked.Outcome);
        Assert.DoesNotContain("https://blocked.example.au/", web.Requested);

        web.Pages["https://down.example.au/robots.txt"] = (503, "");
        Assert.Equal(ContactCheckOutcomes.Blocked, (await finder.FindAsync("https://down.example.au", CancellationToken.None)).Outcome);

        // Our own agent's group wins over *.
        web.Pages["https://mine.example.au/robots.txt"] = (200, "User-agent: *\nDisallow: /\n\nUser-agent: KavaniiBot\nAllow: /\n");
        web.Pages["https://mine.example.au/"] = (200, "<p>Nothing to see</p>");
        var none = await finder.FindAsync("https://mine.example.au", CancellationToken.None);
        Assert.Equal(ContactCheckOutcomes.NothingFound, none.Outcome);
        Assert.Empty(none.Emails);
        Assert.Null(none.BestEmail("https://mine.example.au"));

        Assert.Equal(ContactCheckOutcomes.NoWebsite, (await finder.FindAsync(null, CancellationToken.None)).Outcome);
        Assert.Equal(ContactCheckOutcomes.Blocked, (await finder.FindAsync("http://localhost/", CancellationToken.None)).Outcome);

        var rules = RobotsRules.Parse("User-agent: *\nDisallow: /a\nAllow: /a/b\nDisallow: /*.pdf$\n", ContactFinder.RobotsAgent);
        Assert.False(rules.Allows("/a/x"));
        Assert.True(rules.Allows("/a/b/c"));
        Assert.False(rules.Allows("/files/x.pdf"));
        Assert.True(rules.Allows("/files/x.pdf?v=1"));
        Assert.True(rules.Allows("/"));
    }

    [Fact]
    public void Contact_extraction_keeps_published_australian_details_only()
    {
        var html = """
            <a href="mailto:info%40clinic.example.au?subject=Hi">Email</a>
            <p>Reach Jo at jo.smith@clinic.example.au. Logo: icon@2x.png</p>
            <p>Phone (03) 9123 4567, fax +1 415 555 0100, mobile 0400-111-222, ABN 12 345 678 901</p>
            """;
        Assert.Equal(new[] { "info@clinic.example.au", "jo.smith@clinic.example.au" }, ContactFinder.ExtractEmails(html).ToArray());
        var phones = ContactFinder.ExtractPhones(html).ToList();
        Assert.Equal(new[] { "(03) 9123 4567", "0400-111-222" }, phones);
    }

    [Fact]
    public void Ssrf_rules_block_private_and_reserved_addresses()
    {
        foreach (var ip in new[] { "127.0.0.1", "10.1.2.3", "172.16.0.1", "192.168.1.1", "169.254.169.254", "100.64.0.1",
                     "0.0.0.0", "224.0.0.1", "255.255.255.255", "::1", "fe80::1", "fc00::1", "::ffff:127.0.0.1", "2001:db8::1", "::" })
            Assert.True(UrlSafety.IsBlocked(IPAddress.Parse(ip)), ip);
        foreach (var ip in new[] { "8.8.8.8", "203.2.218.214", "2606:4700:4700::1111" })
            Assert.False(UrlSafety.IsBlocked(IPAddress.Parse(ip)), ip);

        foreach (var url in new[] { "file:///etc/passwd", "ftp://example.com/", "http://localhost/", "http://intranet/",
                     "http://127.0.0.1/", "http://[::1]/", "http://2130706433/", "https://example.com:8443/",
                     "http://user:pw@example.com/", "http://printer.local/" })
            Assert.NotNull(UrlSafety.CheckUrl(new Uri(url)));
        Assert.Null(UrlSafety.CheckUrl(new Uri("https://www.example.com.au/contact")));
    }

    private sealed class StubResolver(Dictionary<string, string> map) : IHostAddressResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) =>
            Task.FromResult(map.TryGetValue(host, out var ip) ? new[] { IPAddress.Parse(ip) } : []);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Fact]
    public async Task Fetcher_rechecks_every_redirect_hop_and_the_resolved_address()
    {
        var handler = new StubHandler(req => req.RequestUri!.Host switch
        {
            "public.example.au" when req.RequestUri.AbsolutePath == "/meta" =>
                new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("http://169.254.169.254/latest/meta-data") } },
            "public.example.au" when req.RequestUri.AbsolutePath == "/hop" =>
                new HttpResponseMessage(HttpStatusCode.MovedPermanently) { Headers = { Location = new Uri("https://sneaky.example.au/") } },
            "public.example.au" when req.RequestUri.AbsolutePath == "/ftp" =>
                new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("ftp://public.example.au/x") } },
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<p>ok</p>", Encoding.UTF8, "text/html") },
        });
        var resolver = new StubResolver(new()
        {
            ["public.example.au"] = "203.2.218.214",
            ["sneaky.example.au"] = "10.0.0.5",
            ["internal.example.au"] = "192.168.0.10",
        });
        var fetcher = new SafeWebPageFetcher(new StubFactory(handler), resolver);

        var ok = await fetcher.FetchAsync(new Uri("https://public.example.au/"), CancellationToken.None);
        Assert.Equal(200, ok.Status);
        Assert.Contains("ok", ok.Body);

        await Assert.ThrowsAsync<WebFetchBlockedException>(() => fetcher.FetchAsync(new Uri("https://public.example.au/meta"), CancellationToken.None));
        await Assert.ThrowsAsync<WebFetchBlockedException>(() => fetcher.FetchAsync(new Uri("https://public.example.au/hop"), CancellationToken.None));
        await Assert.ThrowsAsync<WebFetchBlockedException>(() => fetcher.FetchAsync(new Uri("https://public.example.au/ftp"), CancellationToken.None));
        await Assert.ThrowsAsync<WebFetchBlockedException>(() => fetcher.FetchAsync(new Uri("https://internal.example.au/"), CancellationToken.None));
        Assert.DoesNotContain(handler.Seen, u => u.Contains("169.254") || u.Contains("sneaky") || u.Contains("internal"));
    }

    // ---------- Duplicates and merging ----------

    [Fact]
    public async Task Adding_a_lead_with_the_same_email_or_phone_merges_into_the_existing_one()
    {
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var tag = Tag();
        var first = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads",
            new { practiceName = $"Merge Physio {tag}", contactEmail = $"Owner@Merge{tag}.example", specialty = "physiotherapy" }));
        Assert.Equal("created", first.GetProperty("result").GetString());
        var id = first.GetProperty("id").GetGuid();

        var again = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads", new
        {
            practiceName = $"Merge Physiotherapy {tag}", contactEmail = $"  owner@MERGE{tag}.example ", contactPhone = "(02) 9555 7777",
            specialty = "chiropractic", suburb = "Ryde",
        }));
        Assert.Equal("merged", again.GetProperty("result").GetString());
        Assert.Equal(id, again.GetProperty("id").GetGuid());
        Assert.Equal("(02) 9555 7777", again.GetProperty("contactPhone").GetString()); // blank filled
        Assert.Equal("physiotherapy", again.GetProperty("specialty").GetString()); // existing kept
        Assert.Equal("Ryde", again.GetProperty("suburb").GetString());

        var byPhone = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads",
            new { practiceName = "Another Name " + tag, contactPhone = "+61 2 9555 7777", sizeEstimate = "medium" }));
        Assert.Equal("merged", byPhone.GetProperty("result").GetString());
        Assert.Equal(id, byPhone.GetProperty("id").GetGuid());
        Assert.Equal("medium", byPhone.GetProperty("sizeEstimate").GetString());

        var q = await Json(await marketing.GetAsync($"/api/marketing/leads/{id}/qualification"));
        var merges = q.GetProperty("history").EnumerateArray().Where(e => e.GetProperty("kind").GetString() == "merge").ToList();
        Assert.Equal(2, merges.Count);
        Assert.Contains(merges, m => m.GetProperty("detail").GetString()!.Contains("phone"));
        Assert.Equal(1, await factory.WithDb(db => db.Set<Lead>().CountAsync(l => l.ContactEmail == $"owner@merge{tag}.example")));
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(a => a.Action == ProspectAuditActions.LeadMerge && a.Target == $"lead {id}")));
    }

    // ---------- Scoring, MQL and handover ----------

    [Fact]
    public void Intent_and_software_add_to_the_existing_icp_score()
    {
        var lead = new Lead { PracticeName = "X", Specialty = "physiotherapy", Website = "https://x.example", CurrentSoftware = "Paper diary" };
        var before = LeadQualification.Score(lead, []);
        Assert.Equal(25 + 10 + 10, before.Score);
        Assert.Contains(before.Reasons, r => r.Label == "No practice software yet");
        lead.IntentDemoRequests = 1;
        lead.IntentEmailClicks = 5;
        var after = LeadQualification.Score(lead, []);
        Assert.Equal(45 + 20 + 9, after.Score);
        Assert.Equal(0, LeadQualification.Score(new Lead { Status = LeadStatuses.DoNotContact, IntentDemoRequests = 3 }, []).Score);
        Assert.Contains(LeadQualification.Score(new Lead { CurrentSoftware = "Cliniko" }, []).Reasons, r => r.Label.Contains("could switch"));
    }

    [Fact]
    public async Task Signals_lift_a_lead_to_mql_and_only_an_mql_can_be_handed_to_sales()
    {
        var c = Connect();
        var (marketing, _) = await SignIn(c.Factory, StaffRole.Marketing);
        var (_, salesId) = await SignIn(c.Factory, StaffRole.Sales);
        var tag = Tag();
        var lead = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads",
            new { practiceName = $"Qualify Podiatry {tag}", specialty = "podiatry", website = "https://q.example" }));
        var id = lead.GetProperty("id").GetGuid();
        Assert.Equal("new", lead.GetProperty("stage").GetString());
        Assert.Equal(35, lead.GetProperty("score").GetInt32());

        var refused = await marketing.PostAsJsonAsync($"/api/marketing/leads/{id}/handover", new { ownerId = salesId });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("marketing-qualified", (await Json(refused)).GetProperty("title").GetString());

        var q = await Json(await marketing.PostAsJsonAsync($"/api/marketing/leads/{id}/signals", new { kind = "demo-request", detail = "Pricing page form" }));
        Assert.Equal("mql", q.GetProperty("stage").GetString());
        Assert.Equal(55, q.GetProperty("score").GetInt32());
        Assert.Equal(50, q.GetProperty("threshold").GetInt32());
        Assert.Contains(q.GetProperty("intentReasons").EnumerateArray(), r => r.GetProperty("label").GetString() == "Asked for a demo");
        Assert.Contains(q.GetProperty("fitReasons").EnumerateArray(), r => r.GetProperty("label").GetString()!.StartsWith("Core specialty"));
        Assert.Contains(q.GetProperty("history").EnumerateArray(), e => e.GetProperty("kind").GetString() == "stage");
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PostAsJsonAsync($"/api/marketing/leads/{id}/signals", new { kind = "guess" })).StatusCode);

        // Owner must be in Sales.
        var (_, marketerId) = await SignIn(c.Factory, StaffRole.Marketing);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await marketing.PostAsJsonAsync($"/api/marketing/leads/{id}/handover", new { ownerId = marketerId })).StatusCode);

        var handed = await Json(await marketing.PostAsJsonAsync($"/api/marketing/leads/{id}/handover", new { ownerId = salesId }));
        Assert.Equal("sql", handed.GetProperty("stage").GetString());
        Assert.Equal(salesId, handed.GetProperty("ownerId").GetGuid());
        Assert.Contains("demo they asked for", handed.GetProperty("nextAction").GetString());
        var briefing = handed.GetProperty("briefings").EnumerateArray().Single();
        Assert.False(briefing.GetProperty("aiDrafted").GetBoolean());
        var body = briefing.GetProperty("body").GetString()!;
        Assert.Contains("## Who they are", body);
        Assert.Contains("## Why they qualified", body);
        Assert.Contains("## What they've engaged with", body);
        Assert.Contains("## Suggested next step", body);
        Assert.Contains("Asked for a demo", body);
        Assert.True(await Db(c.Factory, db => db.Set<SalesTask>().AnyAsync(t => t.AccountId == id && t.AssigneeId == salesId && t.Kind == "lead-handover")));
        Assert.True(await Db(c.Factory, db => db.AuditEvents.AnyAsync(a => a.Action == ProspectAuditActions.LeadHandover && a.Target == $"lead {id}")));

        // Once handed over, it can't be handed again.
        Assert.Equal(HttpStatusCode.Conflict, (await marketing.PostAsJsonAsync($"/api/marketing/leads/{id}/handover", new { ownerId = salesId })).StatusCode);
    }

    [Fact]
    public async Task Handover_briefing_is_ai_drafted_when_ai_is_connected_and_threshold_is_configurable()
    {
        var c = Connect(ai: true, new() { ["Marketing:MqlThreshold"] = "30" });
        var (marketing, _) = await SignIn(c.Factory, StaffRole.Marketing);
        var (_, salesId) = await SignIn(c.Factory, StaffRole.Sales);
        var lead = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads",
            new { practiceName = "AI Brief Chiro " + Tag(), specialty = "chiropractic", website = "https://c.example" }));
        Assert.Equal("mql", lead.GetProperty("stage").GetString()); // 35 >= 30
        var id = lead.GetProperty("id").GetGuid();
        var handed = await Json(await marketing.PostAsJsonAsync($"/api/marketing/leads/{id}/handover",
            new { ownerId = salesId, nextAction = "Call Tuesday" }));
        var briefing = handed.GetProperty("briefings").EnumerateArray().Single();
        Assert.True(briefing.GetProperty("aiDrafted").GetBoolean());
        Assert.Equal("Call Tuesday", handed.GetProperty("nextAction").GetString());
        var request = c.Ai!.Requests.Single(r => r.Purpose == "lead-handover");
        Assert.DoesNotContain("@", request.Messages[0].Text); // business facts only
    }

    // ---------- Attribution ----------

    [Fact]
    public void Channels_come_from_utm_tags_and_referrer()
    {
        Assert.Equal("paid", LeadQualification.ChannelFor("google", "cpc", null));
        Assert.Equal("organic", LeadQualification.ChannelFor(null, null, "https://www.google.com.au/"));
        Assert.Equal("email", LeadQualification.ChannelFor("newsletter", "email", null));
        Assert.Equal("social", LeadQualification.ChannelFor(null, null, "https://www.linkedin.com/feed"));
        Assert.Equal("referral", LeadQualification.ChannelFor(null, null, "https://physio-forum.example/thread"));
        Assert.Equal("direct", LeadQualification.ChannelFor(null, null, null));
    }

    [Fact]
    public async Task Captured_leads_keep_their_first_touch_and_every_touch_in_history()
    {
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var tag = Tag();
        var r = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads/capture", new
        {
            practiceName = "Captured Osteo " + tag, contactEmail = $"hi@captured{tag}.example", signal = "website-form",
            landingPage = "https://kavanii.com.au/osteopathy", utmSource = "google", utmMedium = "organic", utmCampaign = "osteo-guide",
        }));
        Assert.Equal("created", r.GetProperty("result").GetString());
        var id = r.GetProperty("lead").GetProperty("id").GetGuid();
        var attribution = r.GetProperty("qualification").GetProperty("attribution");
        Assert.Equal("organic", attribution.GetProperty("channel").GetString());
        Assert.Equal("https://kavanii.com.au/osteopathy", attribution.GetProperty("landingPage").GetString());
        Assert.Equal("osteo-guide", attribution.GetProperty("utmCampaign").GetString());
        Assert.Equal(1, r.GetProperty("qualification").GetProperty("signals").GetProperty("websiteForms").GetInt32());

        var later = await Json(await marketing.PostAsJsonAsync($"/api/marketing/leads/{id}/touches",
            new { landingPage = "https://kavanii.com.au/pricing", utmSource = "linkedin", utmMedium = "cpc" }));
        Assert.Equal("organic", later.GetProperty("attribution").GetProperty("channel").GetString()); // first touch kept
        var touches = later.GetProperty("history").EnumerateArray().Where(e => e.GetProperty("kind").GetString() == "touch").ToList();
        Assert.Equal(2, touches.Count);
        Assert.Contains(touches, t => t.GetProperty("code").GetString() == "paid" && t.GetProperty("landingPage").GetString()!.EndsWith("/pricing"));

        var dupe = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads/capture",
            new { practiceName = "Captured Osteo " + tag, contactEmail = $"HI@captured{tag}.example", signal = "reply" }));
        Assert.Equal("merged", dupe.GetProperty("result").GetString());
        Assert.Equal(1, dupe.GetProperty("qualification").GetProperty("signals").GetProperty("replies").GetInt32());
    }
}
