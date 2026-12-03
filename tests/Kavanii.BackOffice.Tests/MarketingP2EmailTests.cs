using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Phase 2 email: Mailchimp (sync, broadcasts, webhook, reports), backlink outreach, review history.</summary>
public sealed class MarketingP2EmailTests
{
    private const string Audience = "aud1";
    private const string HookSecret = "hook-secret-0123456789";
    private const string Mailbox = "hello@kavanii.test";

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    /// <summary>A pretend Mailchimp: records every call, answers what the client needs.</summary>
    private sealed class FakeMailchimp : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string Body, string? Auth)> Calls { get; } = [];

        /// <summary>Mailchimp's status per email (default subscribed).</summary>
        public Dictionary<string, string> Status { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HttpStatusCode SendStatus { get; set; } = HttpStatusCode.NoContent;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            var path = request.RequestUri!.AbsolutePath.Replace("/3.0", "");
            lock (Calls) Calls.Add((request.Method, path, body, request.Headers.Authorization?.ToString()));
            if (request.RequestUri.Host != "us21.api.mailchimp.com") return Reply(HttpStatusCode.BadGateway, new { });
            if (path == "/ping") return Reply(HttpStatusCode.OK, new { health_status = "Everything's Chimpy!" });
            if (path == $"/lists/{Audience}") return Reply(HttpStatusCode.OK, new { id = Audience, name = "Kavanii news", stats = new { member_count = 42 } });
            if (path.StartsWith("/lists/") && !path.StartsWith($"/lists/{Audience}")) return Reply(HttpStatusCode.NotFound, new { detail = "nope" });
            if (path.EndsWith("/tags")) return new HttpResponseMessage(HttpStatusCode.NoContent);
            if (path.StartsWith($"/lists/{Audience}/members/") && request.Method == HttpMethod.Put)
            {
                var email = JsonDocument.Parse(body).RootElement.GetProperty("email_address").GetString()!;
                return Reply(HttpStatusCode.OK, new { email_address = email, status = Status.GetValueOrDefault(email, "subscribed") });
            }
            if (path.StartsWith($"/lists/{Audience}/members/") && request.Method == HttpMethod.Patch)
                return Reply(HttpStatusCode.OK, new { status = "unsubscribed" });
            if (path == $"/lists/{Audience}/segments") return Reply(HttpStatusCode.OK, new { id = 77 });
            if (path == "/campaigns") return Reply(HttpStatusCode.OK, new { id = "camp1", web_id = 555 });
            if (path == "/campaigns/camp1/content") return Reply(HttpStatusCode.OK, new { });
            if (path == "/campaigns/camp1/actions/send") return new HttpResponseMessage(SendStatus);
            if (path == "/reports/camp1")
                return Reply(HttpStatusCode.OK, new
                {
                    emails_sent = 2, unsubscribed = 1, opens = new { opens_total = 5, unique_opens = 2 },
                    clicks = new { clicks_total = 3, unique_subscriber_clicks = 1 },
                    bounces = new { hard_bounces = 0, soft_bounces = 1, syntax_errors = 0 },
                });
            return Reply(HttpStatusCode.NotFound, new { detail = "Unknown" });
        }

        public static HttpResponseMessage Reply(HttpStatusCode status, object body) =>
            new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }

    /// <summary>A pretend Microsoft 365 mailbox: sign-in, sendMail (MIME) and the inbox.</summary>
    private sealed class FakeGraph : HttpMessageHandler
    {
        public List<string> Sent { get; } = [];
        public List<object> Inbox { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("/oauth2/v2.0/token")) return FakeMailchimp.Reply(HttpStatusCode.OK, new { access_token = "t1", expires_in = 3600 });
            if (url.EndsWith("/sendMail"))
            {
                Sent.Add(Encoding.UTF8.GetString(Convert.FromBase64String(await request.Content!.ReadAsStringAsync(ct))));
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }
            if (url.Contains("/mailFolders/inbox/messages")) return FakeMailchimp.Reply(HttpStatusCode.OK, new { value = Inbox });
            return FakeMailchimp.Reply(HttpStatusCode.NotFound, new { });
        }
    }

    private sealed class KeepAlive(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    private sealed record Host(BackOfficeFactory Factory, WebApplicationFactory<Program> App, FakeMailchimp Mailchimp, FakeGraph Graph,
        FakeAi Ai) : IDisposable
    {
        public async Task<T> Db<T>(Func<BackOfficeDbContext, Task<T>> action)
        {
            await using var scope = App.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>());
        }

        public async Task<HttpClient> SignIn(StaffRole role)
        {
            var staff = await Factory.SeedStaff(role);
            var client = App.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false,
            });
            client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
            var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = staff.Password });
            step.EnsureSuccessStatusCode();
            var token = (await Json(step)).GetProperty("mfaToken").GetString();
            (await client.PostAsJsonAsync("/api/auth/mfa", new { mfaToken = token, code = Totp.ComputeAt(staff.Secret, DateTimeOffset.UtcNow) }))
                .EnsureSuccessStatusCode();
            return client;
        }

        public HttpClient Anonymous() => App.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        public void Dispose()
        {
            App.Dispose();
            Factory.Dispose();
        }
    }

    private static Host Start(bool mailchimp = true, bool mailbox = false, bool broadcasts = true)
    {
        var factory = new BackOfficeFactory();
        var mc = new FakeMailchimp();
        var graph = new FakeGraph();
        var ai = new FakeAi { Answer = "negative" };
        var s = factory.Settings;
        s["Marketing:SenderName"] = "Kavanii Pty Ltd";
        s["Marketing:SenderContact"] = "hello@kavanii.com.au";
        s["Marketing:PostalAddress"] = "PO Box 123, Sydney NSW 2001";
        s["Marketing:PublicBaseUrl"] = "https://backoffice.kavanii.test";
        if (mailchimp)
        {
            s[MailchimpSettings.ApiKeyKey] = "0123456789abcdef-us21";
            s[MailchimpSettings.AudienceKey] = Audience;
            s[MailchimpSettings.WebhookSecretKey] = HookSecret;
            s[MailchimpSettings.SendBroadcastsKey] = broadcasts ? "true" : "false";
        }
        if (mailbox)
        {
            s[MailboxSettings.AddressKey] = Mailbox;
            s[MailboxSettings.TenantKey] = "tenant-1";
            s[MailboxSettings.ClientIdKey] = "client-1";
            s[MailboxSettings.SecretKey] = "secret-1";
            s[MailboxSettings.SendMailKey] = "true";
        }
        var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.AddSingleton<IAiClient>(ai);
            services.AddHttpClient(MailchimpClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new KeepAlive(mc));
            services.AddHttpClient(MicrosoftMailbox.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new KeepAlive(graph));
        }));
        return new Host(factory, app, mc, graph, ai);
    }

    private static async Task<Guid> ApprovedEmail(HttpClient author, HttpClient approver, string title, string body)
    {
        var d = await Json(await author.PostAsJsonAsync("/api/marketing/content", new { type = "email", title, body }));
        var id = d.GetProperty("draft").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/marketing/content/{id}/submit", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await approver.PostAsync($"/api/marketing/content/{id}/approve", null)).StatusCode);
        return id;
    }

    private static async Task<Guid> AddSubscriber(HttpClient client, string email, string tags, bool consent = true, string name = "Sam Taylor")
    {
        var r = await client.PostAsJsonAsync("/api/marketing/engage/subscribers", new
        {
            name, practiceName = "Taylor Physio", email, tags,
            emailConsent = new { given = consent, source = "Signed up on the website" },
            smsConsent = new { given = false, source = "" },
        });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await Json(r)).GetProperty("subscriber").GetProperty("id").GetGuid();
    }

    // ---------- Mailchimp ----------

    [Fact]
    public void Mailchimp_settings_take_the_datacenter_from_the_key()
    {
        var s = new MailchimpSettings("abc-us21", "aud", null, "a@b.c", true);
        Assert.Equal("us21", s.Datacenter);
        Assert.Equal("https://us21.api.mailchimp.com/3.0", s.BaseUrl);
        Assert.True(s.SendsBroadcasts);
        Assert.False(new MailchimpSettings("no-datacenter-here!", "aud", null, null, true).Configured);
        Assert.Equal("4b9bb80620f03eb3719e0a061c14283d", MailchimpClient.MemberHash(" Bob@Example.com "));
    }

    [Fact]
    public async Task Mailchimp_test_connection_pings_and_checks_the_audience()
    {
        using var host = Start();
        var admin = await host.SignIn(StaffRole.Admin);
        var r = await Json(await admin.PostAsync("/api/marketing/settings/test/mailchimp", null));
        Assert.True(r.GetProperty("ok").GetBoolean(), r.ToString());
        Assert.Contains("Kavanii news", r.GetProperty("message").GetString());
        Assert.Contains(host.Mailchimp.Calls, c => c.Path == "/ping" && c.Auth!.StartsWith("Basic "));
    }

    [Fact]
    public async Task Sync_sends_only_consented_people_and_never_resubscribes()
    {
        using var host = Start();
        var marketing = await host.SignIn(StaffRole.Marketing);
        await AddSubscriber(marketing, "yes@clinic.test", "news");
        await AddSubscriber(marketing, "no@clinic.test", "news", consent: false);
        await AddSubscriber(marketing, "gone@clinic.test", "news");
        host.Mailchimp.Status["gone@clinic.test"] = "unsubscribed";

        var r = await Json(await marketing.PostAsync("/api/marketing/mailchimp/sync", null));
        Assert.Equal(1, r.GetProperty("subscribed").GetInt32());

        var puts = host.Mailchimp.Calls.Where(c => c.Method == HttpMethod.Put).Select(c => c.Body).ToList();
        Assert.DoesNotContain(puts, b => b.Contains("no@clinic.test"));
        // Only status_if_new is ever sent: an existing member's status is never changed.
        Assert.All(puts, b => Assert.DoesNotContain("\"status\":", b));
        Assert.All(puts, b => Assert.Contains("\"status_if_new\":\"subscribed\"", b));
        Assert.Contains(host.Mailchimp.Calls, c => c.Path.EndsWith("/tags") && c.Body.Contains("news"));
        // Unsubscribed in Mailchimp → suppressed and consent withdrawn here.
        Assert.True(await host.Db(db => db.Set<MarketingSuppression>().AnyAsync(x => x.Value == "gone@clinic.test")));
        Assert.False(await host.Db(db => db.Set<MarketingSubscriber>().Where(x => x.Email == "gone@clinic.test").Select(x => x.EmailConsent).SingleAsync()));

        // Someone synced as subscribed who later unsubscribes here is marked unsubscribed in Mailchimp.
        await host.Db(async db =>
        {
            await MarketingEndpoints.SuppressAsync(db, "email", "yes@clinic.test", "staff", DateTime.UtcNow, default);
            return await db.SaveChangesAsync();
        });
        await marketing.PostAsync("/api/marketing/mailchimp/sync", null);
        Assert.Contains(host.Mailchimp.Calls, c => c.Method == HttpMethod.Patch && c.Body.Contains("unsubscribed") &&
                                                   c.Path.EndsWith(MailchimpClient.MemberHash("yes@clinic.test")));
    }

    [Fact]
    public async Task Broadcast_goes_through_Mailchimp_to_exactly_the_cleared_people_once()
    {
        using var host = Start();
        var marketing = await host.SignIn(StaffRole.Marketing);
        var admin = await host.SignIn(StaffRole.Admin);
        var content = await ApprovedEmail(marketing, admin, "Winter update", "Hello {{name}}. See [what's new](https://kavanii.com.au/new?a=1&b=2).");
        await AddSubscriber(marketing, "a@clinic.test", "winter");
        await AddSubscriber(marketing, "b@clinic.test", "winter");
        await AddSubscriber(marketing, "c@clinic.test", "winter", consent: false);

        // The SMTP broadcast path steps aside while Mailchimp takes broadcasts.
        var smtp = await Json(await marketing.PostAsJsonAsync("/api/marketing/engage/send", new { channel = "email", contentDraftId = content, tag = "winter" }));
        Assert.Equal(0, smtp.GetProperty("sent").GetInt32());
        Assert.Contains(MailchimpSettings.BroadcastsGoThroughMailchimp, smtp.GetProperty("reasons").ToString());

        var r = await marketing.PostAsJsonAsync("/api/marketing/mailchimp/campaigns", new { contentDraftId = content, tag = "winter" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(2, (await Json(r)).GetProperty("sent").GetInt32());
        var segment = host.Mailchimp.Calls.Single(c => c.Path.EndsWith("/segments")).Body;
        Assert.Contains("a@clinic.test", segment);
        Assert.DoesNotContain("c@clinic.test", segment);
        var campaign = host.Mailchimp.Calls.Single(c => c.Path == "/campaigns").Body;
        Assert.Contains("\"type\":\"regular\"", campaign);
        Assert.Contains("\"saved_segment_id\":77", campaign);
        var html = JsonDocument.Parse(host.Mailchimp.Calls.Single(c => c.Path.EndsWith("/content")).Body).RootElement.GetProperty("html").GetString()!;
        Assert.Contains("*|UNSUB|*", html);
        Assert.Contains("https://kavanii.com.au/new?a=1&amp;b=2", html);
        Assert.Contains(host.Mailchimp.Calls, c => c.Path.EndsWith("/actions/send"));
        var sent = await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.ContentDraftId == content && m.Status == MessageStatuses.Sent && m.ProviderId == "camp1"));
        Assert.Equal(2, sent);

        // Never twice.
        Assert.Equal(HttpStatusCode.Conflict,
            (await marketing.PostAsJsonAsync("/api/marketing/mailchimp/campaigns", new { contentDraftId = content, tag = "winter" })).StatusCode);

        // Reports come back into the record.
        var id = await host.Db(db => db.Set<MailchimpCampaign>().Select(c => c.Id).SingleAsync());
        var rep = await Json(await marketing.PostAsync($"/api/marketing/mailchimp/campaigns/{id}/report", null));
        Assert.Equal(2, rep.GetProperty("uniqueOpens").GetInt32());
        Assert.Equal(1, rep.GetProperty("bounces").GetInt32());
        Assert.Equal(1, rep.GetProperty("unsubscribes").GetInt32());
    }

    [Fact]
    public async Task Mailchimp_broadcast_respects_the_emergency_stop_and_runs_ab_subject_tests()
    {
        using var host = Start();
        var marketing = await host.SignIn(StaffRole.Marketing);
        var admin = await host.SignIn(StaffRole.Admin);
        var content = await ApprovedEmail(marketing, admin, "Spring update", "Hello.");
        await AddSubscriber(marketing, "ab@clinic.test", "spring");
        await host.Db(async db =>
        {
            db.Set<AutomationSettings>().Add(new AutomationSettings { StopOutbound = true, StopReason = "complaint" });
            return await db.SaveChangesAsync();
        });
        var stopped = await marketing.PostAsJsonAsync("/api/marketing/mailchimp/campaigns", new { contentDraftId = content, tag = "spring" });
        Assert.Equal(HttpStatusCode.Conflict, stopped.StatusCode);
        Assert.DoesNotContain(host.Mailchimp.Calls, c => c.Path == "/campaigns");

        await host.Db(async db =>
        {
            (await db.Set<AutomationSettings>().SingleAsync()).StopOutbound = false;
            return await db.SaveChangesAsync();
        });
        var r = await marketing.PostAsJsonAsync("/api/marketing/mailchimp/campaigns",
            new { contentDraftId = content, tag = "spring", subjectB = "Spring is here" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = host.Mailchimp.Calls.Single(c => c.Path == "/campaigns").Body;
        Assert.Contains("\"type\":\"variate\"", body);
        Assert.Contains("Spring is here", body);
    }

    [Fact]
    public async Task Webhook_checks_the_secret_and_applies_unsubscribes_bounces_and_email_changes()
    {
        using var host = Start();
        var marketing = await host.SignIn(StaffRole.Marketing);
        var sub = await AddSubscriber(marketing, "leaver@clinic.test", "news");
        await AddSubscriber(marketing, "mover@clinic.test", "news");
        var anon = host.Anonymous();

        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync($"{MailchimpRules.WebhookPath}/{HookSecret}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{MailchimpRules.WebhookPath}/wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.PostAsync($"{MailchimpRules.WebhookPath}/wrong",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["type"] = "unsubscribe", ["data[email]"] = "leaver@clinic.test" }))).StatusCode);
        Assert.False(await host.Db(db => db.Set<MarketingSuppression>().AnyAsync(x => x.Value == "leaver@clinic.test")));

        async Task Hook(Dictionary<string, string> form) =>
            Assert.Equal(HttpStatusCode.OK, (await anon.PostAsync($"{MailchimpRules.WebhookPath}/{HookSecret}", new FormUrlEncodedContent(form))).StatusCode);

        await Hook(new() { ["type"] = "unsubscribe", ["data[email]"] = "Leaver@Clinic.test", ["data[list_id]"] = Audience });
        Assert.True(await host.Db(db => db.Set<MarketingSuppression>().AnyAsync(x => x.Value == "leaver@clinic.test" && x.Source == "mailchimp-unsubscribe")));
        Assert.False(await host.Db(db => db.Set<MarketingSubscriber>().Where(x => x.Id == sub).Select(x => x.EmailConsent).SingleAsync()));
        Assert.True(await host.Db(db => db.Set<MarketingConsentEvent>().AnyAsync(x => x.SubscriberId == sub && !x.Given)));

        await Hook(new() { ["type"] = "cleaned", ["data[email]"] = "bounced@clinic.test", ["data[reason]"] = "hard", ["data[list_id]"] = Audience });
        Assert.True(await host.Db(db => db.Set<MarketingSuppression>().AnyAsync(x => x.Value == "bounced@clinic.test")));

        // Another audience's events are ignored.
        await Hook(new() { ["type"] = "unsubscribe", ["data[email]"] = "mover@clinic.test", ["data[list_id]"] = "other" });
        Assert.False(await host.Db(db => db.Set<MarketingSuppression>().AnyAsync(x => x.Value == "mover@clinic.test")));

        await Hook(new() { ["type"] = "upemail", ["data[old_email]"] = "mover@clinic.test", ["data[new_email]"] = "moved@clinic.test", ["data[list_id]"] = Audience });
        Assert.True(await host.Db(db => db.Set<MarketingSubscriber>().AnyAsync(x => x.Email == "moved@clinic.test")));
    }

    // ---------- Backlink outreach ----------

    private static async Task<Guid> SeedBacklink(Host host) => await host.Db(async db =>
    {
        var site = new SeoSite { Name = "Kavanii", BaseUrl = "https://kavanii.com.au", Host = "kavanii.com.au", CreatedBy = "test", CreatedUtc = DateTime.UtcNow };
        var b = new SeoBacklink
        {
            SiteId = site.Id, Kind = "directory", Title = "Allied health directory", Domain = "alliedlist.example.au",
            CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
        };
        db.Add(site);
        db.Add(b);
        await db.SaveChangesAsync();
        return b.Id;
    });

    [Fact]
    public async Task Outreach_is_sent_only_after_approval_and_replies_are_tracked()
    {
        using var host = Start(mailchimp: false, mailbox: true);
        var seo = await host.SignIn(StaffRole.Marketing);
        var backlink = await SeedBacklink(host);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await seo.PostAsJsonAsync($"/api/marketing/seo/backlinks/{backlink}/outreach/start", new { contactEmail = "nope" })).StatusCode);
        var start = await seo.PostAsJsonAsync($"/api/marketing/seo/backlinks/{backlink}/outreach/start",
            new { contactEmail = "Editor@AlliedList.example.au", contactName = "Jo Editor" });
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        Assert.Empty(host.Graph.Sent);

        var list = await Json(await seo.GetAsync("/api/marketing/seo/outreach"));
        var item = list.GetProperty("items")[0];
        Assert.Equal("draft", item.GetProperty("status").GetString());
        var email = item.GetProperty("emails")[0];
        Assert.DoesNotContain("[Your name]", email.GetProperty("body").GetString());
        Assert.StartsWith("Hi Jo,", email.GetProperty("body").GetString());
        var emailId = email.GetProperty("id").GetGuid();

        // The emergency stop holds it.
        await host.Db(async db =>
        {
            db.Set<AutomationSettings>().Add(new AutomationSettings { StopOutbound = true });
            return await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.Conflict, (await seo.PostAsync($"/api/marketing/seo/outreach/emails/{emailId}/approve", null)).StatusCode);
        Assert.Empty(host.Graph.Sent);
        await host.Db(async db =>
        {
            (await db.Set<AutomationSettings>().SingleAsync()).StopOutbound = false;
            return await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.OK, (await seo.PostAsync($"/api/marketing/seo/outreach/emails/{emailId}/approve", null)).StatusCode);
        var mime = Assert.Single(host.Graph.Sent);
        Assert.Contains("editor@alliedlist.example.au", mime);
        var text = Encoding.UTF8.GetString(Convert.FromBase64String(string.Concat(mime.Split("\r\n\r\n", 2)[1].Split('\n').Select(l => l.Trim()))));
        Assert.Contains("reply \"unsubscribe\"", text);
        Assert.Contains("Hi Jo,", text);
        var messageId = await host.Db(db => db.Set<BacklinkOutreachEmail>().Where(x => x.Id == emailId).Select(x => x.MessageId).SingleAsync());
        Assert.Contains(messageId!, mime);
        // Approving again doesn't send twice.
        Assert.Equal(HttpStatusCode.Conflict, (await seo.PostAsync($"/api/marketing/seo/outreach/emails/{emailId}/approve", null)).StatusCode);

        // A follow-up falls due: in approval mode it's drafted, not sent.
        await host.Db(async db =>
        {
            (await db.Set<BacklinkOutreach>().SingleAsync()).NextFollowUpUtc = DateTime.UtcNow.AddMinutes(-1);
            return await db.SaveChangesAsync();
        });
        await using (var scope = host.App.Services.CreateAsyncScope())
            Assert.Equal(0, await BacklinkOutreachJobs.RunAsync(scope.ServiceProvider, default));
        Assert.Single(host.Graph.Sent);
        Assert.True(await host.Db(db => db.Set<BacklinkOutreachEmail>().AnyAsync(x => x.Step == 1 && x.Status == OutreachEmailStatuses.Draft)));

        // Their reply threads by In-Reply-To: recorded on the outreach, the draft follow-up cancelled, no ticket.
        host.Graph.Inbox.Add(new
        {
            id = "r1", subject = "Re: link", from = new { emailAddress = new { address = "someone-else@alliedlist.example.au", name = "Jo" } },
            receivedDateTime = DateTime.UtcNow.ToString("o"), internetMessageId = "<r1@mail.test>", hasAttachments = false,
            body = new { contentType = "text", content = "Sure, happy to add a link." },
            internetMessageHeaders = new[] { new { name = "In-Reply-To", value = messageId } },
        });
        await using (var scope = host.App.Services.CreateAsyncScope())
            await SupportMailboxReader.CheckAsync(scope.ServiceProvider, default);
        var o = await host.Db(db => db.Set<BacklinkOutreach>().AsNoTracking().SingleAsync());
        Assert.Equal(OutreachStatuses.Replied, o.Status);
        Assert.Contains("happy to add", o.ReplySnippet);
        Assert.False(await host.Db(db => db.SupportTickets.AnyAsync(t => t.RequesterEmail == "someone-else@alliedlist.example.au")));
        Assert.True(await host.Db(db => db.Set<BacklinkOutreachEmail>().AnyAsync(x => x.Step == 1 && x.Status == OutreachEmailStatuses.Cancelled)));
    }

    [Fact]
    public async Task Outreach_refuses_suppressed_addresses_and_autopilot_sends_follow_ups()
    {
        using var host = Start(mailchimp: false, mailbox: true);
        var seo = await host.SignIn(StaffRole.Marketing);
        var backlink = await SeedBacklink(host);
        await host.Db(async db =>
        {
            await MarketingEndpoints.SuppressAsync(db, "email", "blocked@example.au", "staff", DateTime.UtcNow, default);
            db.Set<AutomationSettings>().Add(new AutomationSettings { BacklinkOutreachMode = AutomationModes.Autopilot });
            return await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.Conflict,
            (await seo.PostAsJsonAsync($"/api/marketing/seo/backlinks/{backlink}/outreach/start", new { contactEmail = "blocked@example.au" })).StatusCode);

        await seo.PostAsJsonAsync($"/api/marketing/seo/backlinks/{backlink}/outreach/start", new { contactEmail = "ed@example.au" });
        var first = await host.Db(db => db.Set<BacklinkOutreachEmail>().Select(x => x.Id).SingleAsync());
        await seo.PostAsync($"/api/marketing/seo/outreach/emails/{first}/approve", null);
        await host.Db(async db =>
        {
            (await db.Set<BacklinkOutreach>().SingleAsync()).NextFollowUpUtc = DateTime.UtcNow.AddMinutes(-1);
            return await db.SaveChangesAsync();
        });
        await using (var scope = host.App.Services.CreateAsyncScope())
            Assert.Equal(1, await BacklinkOutreachJobs.RunAsync(scope.ServiceProvider, default));
        Assert.Equal(2, host.Graph.Sent.Count);
        Assert.Contains("Re: ", host.Graph.Sent[1]);
        Assert.True(await host.Db(db => db.Set<BacklinkOutreachEmail>().AnyAsync(x => x.Step == 1 && x.AutoSent)));
    }

    // ---------- Reviews ----------

    [Fact]
    public async Task Review_history_keeps_snapshots_alerts_on_new_reviews_and_tracks_replies()
    {
        using var host = Start(mailchimp: false);
        var marketing = await host.SignIn(StaffRole.Marketing);
        var day0 = DateTime.UtcNow.AddDays(-10);
        var old = new GoogleReview("Ann", 5, "Great software", "a month ago", day0.AddDays(-30), null);
        var fresh = new GoogleReview("Bob", 2, "Support was slow", "a day ago", day0.AddDays(5), null);
        await host.Db(async db =>
        {
            db.Add(new GoogleReviewSnapshot { PlaceId = "p", Rating = 4.8, ReviewCount = 10, CheckedUtc = day0 });
            await ReviewHistory.RecordAsync(db, "p", [old], day0, default);
            await db.SaveChangesAsync();
            db.Add(new GoogleReviewSnapshot { PlaceId = "p", Rating = 4.6, ReviewCount = 11, CheckedUtc = day0.AddDays(9) });
            await ReviewHistory.RecordAsync(db, "p", [old, fresh], day0.AddDays(9), default);
            return await db.SaveChangesAsync();
        });
        var records = await host.Db(db => db.Set<GoogleReviewRecord>().AsNoTracking().ToListAsync());
        Assert.Equal(2, records.Count);
        Assert.False(records.Single(r => r.Author == "Ann").IsNew); // the first check is history
        Assert.True(records.Single(r => r.Author == "Bob").IsNew);

        var history = await Json(await marketing.GetAsync("/api/marketing/reviews/history?days=30"));
        Assert.Equal(2, history.GetProperty("trend").GetArrayLength());
        Assert.Equal(1, history.GetProperty("unreplied").GetInt32());

        var candidates = await host.Db(db => ReviewHistory.CandidatesAsync(db, DateTime.UtcNow, default));
        var alert = Assert.Single(candidates, c => c.SourceKey.StartsWith("review:"));
        Assert.Equal(RecommendationImpacts.High, alert.Impact);

        // AI sentiment, labelled as AI.
        var s = await Json(await marketing.PostAsync("/api/marketing/reviews/records/sentiment", null));
        Assert.Equal(2, s.GetProperty("labelled").GetInt32());
        var bob = await host.Db(db => db.Set<GoogleReviewRecord>().AsNoTracking().SingleAsync(r => r.Author == "Bob"));
        Assert.Equal(("negative", "ai"), (bob.Sentiment, bob.SentimentSource));

        Assert.Equal(HttpStatusCode.NoContent,
            (await marketing.PostAsJsonAsync($"/api/marketing/reviews/records/{bob.Id}/replied", new { replied = true })).StatusCode);
        candidates = await host.Db(db => ReviewHistory.CandidatesAsync(db, DateTime.UtcNow, default));
        Assert.DoesNotContain(candidates, c => c.SourceKey.StartsWith("review:"));
    }
}
