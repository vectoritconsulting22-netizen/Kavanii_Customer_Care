using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.ContactCentre;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// Phase 1 items 6–13: the command centre, automation controls and job runs, Search Console opportunities, technical
/// SEO, content refresh, the trial lifecycle, usage and cost, and the marketing job roles; plus defects #2, #3, #5–#7.
/// </summary>
public sealed class MarketingOperationsTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Unique(string s) => s + " " + Guid.NewGuid().ToString("N")[..6];

    // ---------- Defect #2: the outbound AI gate honours the lead's consent and Do Not Call ----------

    [Fact]
    public void Outbound_call_consent_comes_from_the_lead_and_any_do_not_call_blocks()
    {
        var recorded = new ConsentFacts(true, DateTime.UtcNow, "contact centre", false);
        var lead = new Lead { PracticeName = "A", CallConsent = false };
        // The contact centre said yes, but the call is about a lead that never agreed: no consent.
        var facts = LeadCallConsentRules.Combine(recorded, lead, false, false)!;
        Assert.False(facts.Consent);
        Assert.False(facts.DoNotCall);

        lead.CallConsent = true;
        lead.DoNotCall = true;
        Assert.True(LeadCallConsentRules.Combine(recorded, lead, false, false)!.DoNotCall);

        // Another lead with the number is marked do not contact, or the number is suppressed.
        Assert.True(LeadCallConsentRules.Combine(recorded, null, true, false)!.DoNotCall);
        Assert.True(LeadCallConsentRules.Combine(recorded, null, false, true)!.DoNotCall);
        Assert.True(LeadCallConsentRules.Combine(null, null, false, true)!.DoNotCall);
        Assert.Null(LeadCallConsentRules.Combine(null, null, false, false));
        Assert.Equal(recorded, LeadCallConsentRules.Combine(recorded, null, false, false));
    }

    [Fact]
    public async Task The_registered_consent_source_reads_the_leads_flags()
    {
        var lead = new Lead
        {
            PracticeName = Unique("DNC Physio"), PhoneDigits = "0298765" + Random.Shared.Next(100, 999), CallConsent = true,
            DoNotCall = true, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
        };
        await factory.WithDb(async db =>
        {
            db.Set<Lead>().Add(lead);
            return await db.SaveChangesAsync();
        });
        await using var scope = factory.Services.CreateAsyncScope();
        var source = scope.ServiceProvider.GetRequiredService<IOutboundConsentSource>();
        Assert.IsType<LeadAwareConsentSource>(source);
        var facts = await source.GetAsync("lead", lead.Id.ToString(), lead.PhoneDigits!, CancellationToken.None);
        Assert.True(facts!.DoNotCall);
        // Any other call to the same number is blocked too.
        Assert.True((await source.GetAsync(null, null, lead.PhoneDigits!, CancellationToken.None))!.DoNotCall);
    }

    private static string SourceFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    // ---------- Defect #5: Search Console average position is never called a rank ----------

    [Fact]
    public void Search_console_position_is_labelled_average_position_not_rank()
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(SourceFile())!);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "web", "src"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var insights = File.ReadAllText(Path.Combine(dir!.FullName, "web", "src", "pages", "marketingInsights.tsx"));
        Assert.Contains("Avg. position", insights);
        Assert.DoesNotContain(">Rank<", insights);
        Assert.Contains(SearchOpportunities.Notes, n => n.Contains("average", StringComparison.OrdinalIgnoreCase));
    }

    // ---------- Item 7 and defect #7: job runs, retries and failure alerts ----------

    [Fact]
    public async Task A_failing_job_is_retried_recorded_and_alerted_and_a_staff_run_is_not_retried()
    {
        var job = "test-job-" + Guid.NewGuid().ToString("N")[..6];
        var app = factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["Jobs:Retries"] = "2", ["Jobs:RetrySeconds"] = "0" })));
        await factory.WithDb(async db =>
        {
            var s = await Automation.LoadAsync(db, CancellationToken.None);
            var row = await db.Set<AutomationSettings>().FirstOrDefaultAsync(x => x.Id == s.Id);
            if (row is null) db.Set<AutomationSettings>().Add(row = new AutomationSettings());
            row.AlertEmail = "ops@kavanii.test";
            return await db.SaveChangesAsync();
        });
        var calls = 0;
        var run = await JobRunner.RunAsync(app.Services, job, "schedule", null, (_, _) =>
        {
            calls++;
            throw new InvalidOperationException("Google said no");
        }, CancellationToken.None);
        Assert.Equal(3, calls);
        Assert.Equal(JobRunStatuses.Failed, run.Status);
        Assert.True(run.AlertSent);
        var rows = await factory.WithDb(db => db.Set<JobRun>().Where(r => r.Job == job).OrderBy(r => r.Attempt).ToListAsync());
        Assert.Equal([1, 2, 3], rows.Select(r => r.Attempt));
        Assert.All(rows, r => Assert.Contains("Google said no", r.Error));
        var emails = app.Services.GetRequiredService<Kavanii.BackOffice.Api.Support.LoggingEmailSender>();
        Assert.Contains(emails.Sent, e => e.To == "ops@kavanii.test" && e.Text.Contains("Google said no"));
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == "jobs.failed" && e.Target == $"job {job}")));

        calls = 0;
        var staff = await JobRunner.RunAsync(app.Services, job, "staff", "Tester", (_, _) =>
        {
            calls++;
            return Task.FromResult<string?>(calls == 1 ? throw new InvalidOperationException("once") : "ok");
        }, CancellationToken.None);
        Assert.Equal(1, calls);
        Assert.Equal(JobRunStatuses.Failed, staff.Status);
    }

    [Fact]
    public async Task Emergency_stops_and_modes_are_saved_and_enforced_by_the_sender()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var put = await admin.PutAsJsonAsync("/api/marketing/automation",
            new AutomationRequest(null, true, null, "Checking a complaint", null, AutomationModes.Advisory, null, null));
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
        try
        {
            var a = await Json(await admin.GetAsync("/api/marketing/automation"));
            Assert.True(a.GetProperty("settings").GetProperty("stopOutbound").GetBoolean());
            Assert.Contains(a.GetProperty("jobs").EnumerateArray(), j => j.GetProperty("job").GetString() == JobNames.Engage);
            await factory.WithDb(async db =>
            {
                Assert.Contains("Checking a complaint", await Automation.StoppedAsync(db, AutomationStops.Outbound, CancellationToken.None));
                Assert.Null(await Automation.StoppedAsync(db, AutomationStops.Publishing, CancellationToken.None));
                Assert.Equal(AutomationModes.Advisory, await Automation.ModeAsync(db, AutomationActivities.EmailSequences, CancellationToken.None));
                return 0;
            });
            // Advisory: sequences don't send on their own.
            await using var scope = factory.Services.CreateAsyncScope();
            var result = await EngageJobs.RunSequencesAsync(scope.ServiceProvider, CancellationToken.None);
            Assert.Equal(0, result.Sent);

            // Sales can't change automation.
            var sales = await factory.SignedInClient(StaffRole.Sales);
            Assert.Equal(HttpStatusCode.Forbidden, (await sales.PutAsJsonAsync("/api/marketing/automation",
                new AutomationRequest(null, false, null, null, null, null, null, null))).StatusCode);
        }
        finally
        {
            await admin.PutAsJsonAsync("/api/marketing/automation",
                new AutomationRequest(false, false, false, null, null, AutomationModes.Approval, null, null));
        }
    }

    // ---------- Item 6: the command centre ----------

    [Fact]
    public async Task The_command_centre_gathers_follow_ups_and_failed_jobs_and_records_decisions()
    {
        var lead = new Lead
        {
            PracticeName = Unique("Overdue Physio"), Status = LeadStatuses.Proposal, NextAction = "Send the proposal",
            NextActionDueUtc = DateTime.UtcNow.AddDays(-3), CreatedUtc = DateTime.UtcNow.AddDays(-10), UpdatedUtc = DateTime.UtcNow,
        };
        var job = "cmd-job-" + Guid.NewGuid().ToString("N")[..6];
        await factory.WithDb(async db =>
        {
            db.Set<Lead>().Add(lead);
            db.Set<JobRun>().Add(new JobRun
            {
                Job = job, Trigger = "schedule", Attempt = 2, Status = JobRunStatuses.Failed, Error = "timeout",
                StartedUtc = DateTime.UtcNow.AddHours(-1), FinishedUtc = DateTime.UtcNow.AddHours(-1),
            });
            return await db.SaveChangesAsync();
        });
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        await Json(await marketing.PostAsync("/api/marketing/command/refresh", null));
        var list = await Json(await marketing.GetAsync("/api/marketing/command"));
        var items = list.GetProperty("items").EnumerateArray().ToList();
        var follow = items.Single(i => i.GetProperty("sourceKey").GetString() == $"follow-up:{lead.Id}");
        Assert.Equal("sales", follow.GetProperty("area").GetString());
        Assert.Equal(RecommendationImpacts.High, follow.GetProperty("impact").GetString());
        Assert.Contains("overdue", follow.GetProperty("reason").GetString());
        Assert.Contains(items, i => i.GetProperty("sourceKey").GetString() == $"job-failure:{job}");

        var id = follow.GetProperty("id").GetGuid();
        var done = await marketing.PostAsJsonAsync($"/api/marketing/command/{id}/decide", new { action = "done", note = "Sent it" });
        Assert.True(done.IsSuccessStatusCode, await done.Content.ReadAsStringAsync());
        var row = await factory.WithDb(db => db.Set<MarketingRecommendation>().SingleAsync(r => r.Id == id));
        Assert.Equal(RecommendationStatuses.Done, row.Status);
        Assert.Equal("Sent it", row.Outcome);

        // Once the follow-up is no longer due, a still-open item resolves itself; schedule then brings one back.
        var jobItem = items.Single(i => i.GetProperty("sourceKey").GetString() == $"job-failure:{job}").GetProperty("id").GetGuid();
        var later = DateTime.UtcNow.AddDays(2).ToString("O");
        Assert.True((await marketing.PostAsJsonAsync($"/api/marketing/command/{jobItem}/decide",
            new { action = "schedule", scheduledFor = later })).IsSuccessStatusCode);
        Assert.Equal(RecommendationStatuses.Scheduled,
            (await factory.WithDb(db => db.Set<MarketingRecommendation>().SingleAsync(r => r.Id == jobItem))).Status);
        await factory.WithDb(async db =>
        {
            db.Set<JobRun>().Add(new JobRun
            {
                Job = job, Trigger = "schedule", Attempt = 1, Status = JobRunStatuses.Ok, StartedUtc = DateTime.UtcNow,
                FinishedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });
        await Json(await marketing.PostAsync("/api/marketing/command/refresh", null));
        Assert.Equal(RecommendationStatuses.Resolved,
            (await factory.WithDb(db => db.Set<MarketingRecommendation>().SingleAsync(r => r.Id == jobItem))).Status);
    }

    [Fact]
    public void Priority_rises_with_impact_and_urgency()
    {
        int P(string impact, int urgency = 0) => RecommendationRules.Priority(impact, "low", urgency);
        Assert.True(P(RecommendationImpacts.High) > P(RecommendationImpacts.Medium));
        Assert.True(P(RecommendationImpacts.Medium, 10) > P(RecommendationImpacts.Medium));
    }

    // ---------- Item 8: Search Console opportunities and the keyword register ----------

    private static SearchConsoleRow Row(string period, string? query, string page, double clicks, double impressions, double position) => new()
    {
        Period = period, Query = query, Page = page, Clicks = clicks, Impressions = impressions,
        Ctr = impressions == 0 ? 0 : clicks / impressions, Position = position, StartDate = new DateOnly(2026, 10, 1),
        EndDate = new DateOnly(2026, 10, 28), FetchedUtc = DateTime.UtcNow,
    };

    [Fact]
    public void Search_opportunities_find_low_ctr_striking_distance_decline_and_cannibalisation()
    {
        const string c = SearchPeriods.Current, p = SearchPeriods.Previous;
        var report = SearchOpportunities.Build(
        [
            Row(c, null, "https://k.test/pricing", 3, 2000, 3.2), // well under the CTR expected at position 3
            Row(c, null, "https://k.test/blog/no-shows", 10, 400, 9),
            Row(p, null, "https://k.test/blog/no-shows", 60, 900, 6), // clicks fell 83%
            Row(c, "physio software", "https://k.test/physio", 4, 300, 8.5), // striking distance
            Row(c, "clinic software", "https://k.test/a", 2, 120, 12),
            Row(c, "clinic software", "https://k.test/b", 1, 100, 15), // two pages share the search
            Row(c, "rare", "https://k.test/c", 0, 5, 7),
        ]);
        Assert.True(report.HasData);
        Assert.Contains(report.LowCtr, x => x.Page == "https://k.test/pricing");
        Assert.Contains(report.StrikingDistance, x => x.Query == "physio software" && x.Position == 8.5);
        Assert.DoesNotContain(report.StrikingDistance, x => x.Query == "rare");
        var d = Assert.Single(report.Declining);
        Assert.Equal("https://k.test/blog/no-shows", d.Page);
        Assert.True(d.ChangePercent < -80);
        var cannibal = Assert.Single(report.Cannibalisation);
        Assert.Equal("clinic software", cannibal.Query);
        Assert.Equal(2, cannibal.Pages.Count);
        Assert.False(SearchOpportunities.Build([]).HasData);
        Assert.True(SearchOpportunities.ExpectedCtr(1) > SearchOpportunities.ExpectedCtr(10));
    }

    [Fact]
    public async Task The_register_suggests_updating_the_page_that_already_ranks()
    {
        var keyword = "telehealth notes " + Guid.NewGuid().ToString("N")[..5];
        await factory.WithDb(async db =>
        {
            db.Set<SearchConsoleRow>().Add(Row(SearchPeriods.Current, keyword, "https://k.test/telehealth", 5, 220, 7.4));
            return await db.SaveChangesAsync();
        });
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var put = await marketing.PutAsJsonAsync("/api/marketing/seo/register",
            new KeywordPageRequest(keyword, "https://k.test/telehealth", "Main page"));
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
        var register = await Json(await marketing.GetAsync("/api/marketing/seo/register"));
        Assert.Contains(register.GetProperty("items").EnumerateArray(), k => k.GetProperty("keyword").GetString() == keyword);

        var existing = await Json(await marketing.GetAsync($"/api/marketing/seo/existing-page?keyword={Uri.EscapeDataString(keyword)}"));
        Assert.Equal("https://k.test/telehealth", existing.GetProperty("existing").GetProperty("url").GetString());

        var sales = await factory.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PutAsJsonAsync("/api/marketing/seo/register",
            new KeywordPageRequest("x " + keyword, null, null))).StatusCode);
    }

    // ---------- Item 9: technical SEO ----------

    private static string Page(string title, IEnumerable<string> links, string head = "") =>
        $"<html lang=\"en-AU\"><head><title>{title} – Kavanii practice software</title>{head}</head><body><h1>{title}</h1>" +
        string.Concat(links.Select(l => $"<a href=\"{l}\">{l}</a>")) + "<p>" + string.Join(" ", Enumerable.Repeat("words", 300)) + "</p></body></html>";

    [Fact]
    public async Task The_crawl_finds_depth_orphans_loops_self_canonical_and_sitemap_problems()
    {
        var site = new FakeSeoSite();
        const string b = "https://site.test";
        site.Html(b + "/", Page("Home", ["/a", "/loop"]));
        site.Html(b + "/a", Page("A", ["/b"], "<link rel=\"canonical\" href=\"https://site.test/b\">"));
        site.Html(b + "/b", Page("B", ["/c"]));
        site.Html(b + "/c", Page("C", ["/d"]));
        site.Html(b + "/d", Page("D", ["/"]));
        site.Html(b + "/orphan", Page("Orphan", ["/"]));
        site.Html(b + "/noidx", Page("Hidden", ["/"], "<meta name=\"robots\" content=\"noindex\">"));
        site.Redirect(b + "/old", b + "/a");
        site.Redirect(b + "/loop", b + "/loop2");
        site.Redirect(b + "/loop2", b + "/loop");
        site.Pages[b + "/sitemap.xml"] = new SeoHttpResponse(200, null, "application/xml",
            "<urlset><url><loc>https://site.test/orphan</loc></url><url><loc>https://site.test/old</loc></url>" +
            "<url><loc>https://site.test/missing</loc></url><url><loc>https://site.test/noidx</loc></url></urlset>");
        var fetcher = new SeoFetcher(site, new FakeSeoResolver(), new SeoOptions { DelayMs = 0 });
        var crawl = await new SeoCrawler(fetcher, TimeProvider.System).CrawlAsync(new Uri(b + "/"), CancellationToken.None);

        Assert.True(crawl.Complete);
        var issues = crawl.Issues;
        Assert.Contains(issues, i => i.Check == SeoChecks.RedirectLoop && i.PageUrl == b + "/loop");
        Assert.Contains(issues, i => i.Check == SeoChecks.DeepPage && i.PageUrl == b + "/d");
        Assert.Contains(issues, i => i.Check == SeoChecks.OrphanPage && i.PageUrl == b + "/orphan");
        Assert.DoesNotContain(issues, i => i.Check == SeoChecks.OrphanPage && i.PageUrl == b + "/a");
        Assert.Contains(issues, i => i.Check == SeoChecks.CanonicalOther && i.PageUrl == b + "/a");
        Assert.DoesNotContain(issues, i => i.Check == SeoChecks.CanonicalOther && i.PageUrl == b + "/b");
        Assert.Contains(issues, i => i.Check == SeoChecks.SitemapBadUrl && i.PageUrl == b + "/old" && i.Message.Contains("redirects"));
        Assert.Contains(issues, i => i.Check == SeoChecks.SitemapBadUrl && i.PageUrl == b + "/missing" && i.Severity == SeoSeverities.High);
        Assert.Contains(issues, i => i.Check == SeoChecks.SitemapBadUrl && i.PageUrl == b + "/noidx" && i.Message.Contains("noindex"));

        var pages = crawl.Pages.ToDictionary(p => p.Url);
        Assert.Equal(0, pages[b + "/"].Depth);
        Assert.Equal(4, pages[b + "/d"].Depth);
        Assert.Equal(1, pages[b + "/b"].Inlinks);
        Assert.True(pages[b + "/orphan"].InSitemap);
        Assert.Null(pages[b + "/orphan"].Depth);
    }

    [Fact]
    public async Task An_invalid_sitemap_is_reported_and_orphans_are_not_guessed_from_a_partial_crawl()
    {
        var site = new FakeSeoSite();
        site.Html("https://p.test/", Page("Home", ["/x"]));
        site.Html("https://p.test/x", Page("X", ["/"]));
        site.Text("https://p.test/sitemap.xml", "not a sitemap");
        var fetcher = new SeoFetcher(site, new FakeSeoResolver(), new SeoOptions { DelayMs = 0, MaxPages = 1 });
        var crawl = await new SeoCrawler(fetcher, TimeProvider.System).CrawlAsync(new Uri("https://p.test/"), CancellationToken.None);
        Assert.False(crawl.Complete);
        Assert.Contains(crawl.Issues, i => i.Check == SeoChecks.SitemapInvalid);
        Assert.DoesNotContain(crawl.Issues, i => i.Check == SeoChecks.OrphanPage);
    }

    [Fact]
    public void Certificates_speed_and_the_impact_and_fix_guide()
    {
        var now = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        var site = new Uri("https://k.test/");
        Assert.Empty(TechnicalSeo.CertificateIssues(site, new SeoCertificate(now.AddDays(90), "R3", true, null), now));
        Assert.Empty(TechnicalSeo.CertificateIssues(site, null, now)); // couldn't check: nothing guessed
        var soon = Assert.Single(TechnicalSeo.CertificateIssues(site, new SeoCertificate(now.AddDays(10), "R3", true, null), now));
        Assert.Equal((SeoChecks.SslExpiring, SeoSeverities.High), (soon.Check, soon.Severity));
        Assert.Equal(SeoSeverities.Medium,
            Assert.Single(TechnicalSeo.CertificateIssues(site, new SeoCertificate(now.AddDays(25), "R3", true, null), now)).Severity);
        Assert.Contains(TechnicalSeo.CertificateIssues(site, new SeoCertificate(now.AddDays(90), "R3", false, "the certificate doesn't match the domain"), now),
            i => i.Check == SeoChecks.SslInvalid);
        Assert.Equal(SeoChecks.NoHttps, Assert.Single(TechnicalSeo.CertificateIssues(new Uri("http://k.test/"), null, now)).Check);

        var slow = TechnicalSeo.SpeedIssues(new SeoSpeed("https://k.test/", 38, 5200, 180, 0.05m, true, "SLOW")).ToList();
        Assert.Contains(slow, i => i.Check == SeoChecks.PoorVitals && i.Message.Contains("LCP 5.2s") && i.Message.Contains("real visitors"));
        Assert.DoesNotContain(slow, i => i.Message.Contains("INP"));
        Assert.Contains(slow, i => i.Check == SeoChecks.SlowPage);
        Assert.Empty(TechnicalSeo.SpeedIssues(new SeoSpeed("https://k.test/", 92, 1800, 120, 0.02m, false, null)));

        foreach (var check in new[] { SeoChecks.TitleMissing, SeoChecks.OrphanPage, SeoChecks.SslExpiring, SeoChecks.PoorVitals, "anything" })
        {
            var g = SeoCheckGuide.For(check);
            Assert.False(string.IsNullOrWhiteSpace(g.Impact));
            Assert.False(string.IsNullOrWhiteSpace(g.Fix));
        }
    }

    [Fact]
    public void PageSpeed_responses_use_field_data_when_google_has_it_and_lab_data_otherwise()
    {
        var field = JsonDocument.Parse("""
            {"lighthouseResult":{"categories":{"performance":{"score":0.42}}},
             "loadingExperience":{"overall_category":"SLOW","metrics":{
               "LARGEST_CONTENTFUL_PAINT_MS":{"percentile":4300},"INTERACTION_TO_NEXT_PAINT":{"percentile":250},
               "CUMULATIVE_LAYOUT_SHIFT_SCORE":{"percentile":12}}}}
            """).RootElement;
        var f = TechnicalSeo.ParsePageSpeed("https://k.test/", field);
        Assert.Equal((42, 4300, 250, 0.12m, true, "SLOW"), (f.Score, f.LcpMs, f.InpMs, f.Cls, f.FieldData, f.Overall));

        var lab = JsonDocument.Parse("""
            {"lighthouseResult":{"categories":{"performance":{"score":0.9}},"audits":{
              "largest-contentful-paint":{"numericValue":2100.4},"cumulative-layout-shift":{"numericValue":0.0312}}},
             "loadingExperience":{"metrics":{}}}
            """).RootElement;
        var l = TechnicalSeo.ParsePageSpeed("https://k.test/", lab);
        Assert.Equal((90, 2100, (int?)null, 0.031m, false), (l.Score, l.LcpMs, l.InpMs, l.Cls, l.FieldData));
    }

    // ---------- Item 10: content refresh ----------

    [Fact]
    public void Refresh_is_measured_only_on_a_full_period_after_it_and_links_are_suggested_from_the_crawl()
    {
        var item = new ContentRefreshItem
        {
            Url = "https://k.test/blog/a", BeforeClicks = 40, BeforePosition = 9.2, RefreshedUtc = new DateTime(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc),
            Status = RefreshStatuses.Refreshed,
        };
        var overlapping = Row(SearchPeriods.Current, null, item.Url, 50, 900, 7);
        Assert.False(ContentRefresh.TryMeasure(item, overlapping)); // period starts 1 Oct, before the refresh
        Assert.Null(ContentRefresh.Measure(item));
        var after = Row(SearchPeriods.Current, null, item.Url, 60, 1000, 6.1);
        after.StartDate = new DateOnly(2026, 10, 12);
        Assert.True(ContentRefresh.TryMeasure(item, after));
        Assert.Equal(RefreshStatuses.Measured, item.Status);
        var m = ContentRefresh.Measure(item)!;
        Assert.Equal(50, m.ClicksChangePercent);
        Assert.Equal(-3.1, m.PositionChange); // lower is better

        var pages = new List<SeoPage>
        {
            new() { Url = "https://k.test/blog/a", StatusCode = 200, Title = "No-show reminders" },
            new() { Url = "https://k.test/features", StatusCode = 200, Title = "Features", TextSample = "Cut no-show reminders with SMS", Inlinks = 9 },
            new() { Url = "https://k.test/about", StatusCode = 200, Title = "About us", TextSample = "Our story" },
        };
        var links = ContentRefresh.LinkSuggestions(item.Url, ["no-show reminders", "sms"], pages);
        var s = Assert.Single(links);
        Assert.Equal("https://k.test/features", s.FromUrl);
        Assert.Equal("no-show reminders", s.Anchor);
    }

    [Fact]
    public async Task A_page_is_queued_refreshed_and_measured_with_search_console_before_and_after()
    {
        var url = $"https://k.test/blog/{Guid.NewGuid():N}";
        await factory.WithDb(async db =>
        {
            db.Set<SearchConsoleRow>().AddRange(Row(SearchPeriods.Current, null, url, 12, 500, 11),
                Row(SearchPeriods.Previous, null, url, 40, 900, 8));
            return await db.SaveChangesAsync();
        });
        var content = await factory.SignedInClientAs(Perms.JobRoles.Single(r => r.Name == "Content manager").Id);
        var queued = await Json(await content.PostAsJsonAsync("/api/marketing/content-refresh", new RefreshQueueRequest(url, "Clicks fell")));
        var id = queued.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict,
            (await content.PostAsJsonAsync("/api/marketing/content-refresh", new RefreshQueueRequest(url, null))).StatusCode);
        var item = await factory.WithDb(db => db.Set<ContentRefreshItem>().SingleAsync(i => i.Id == id));
        Assert.Equal((12d, 40d), (item.BeforeClicks!.Value, item.PeakClicks!.Value));

        Assert.True((await content.PostAsJsonAsync($"/api/marketing/content-refresh/{id}/status",
            new RefreshStatusRequest(RefreshStatuses.Refreshed, "Updated facts"))).IsSuccessStatusCode);
        // Search Console's next full period (it starts after today's refresh) arrives.
        await factory.WithDb(async db =>
        {
            var now = DateTime.UtcNow;
            db.Set<SearchConsoleRow>().RemoveRange(db.Set<SearchConsoleRow>().Where(r => r.Page == url));
            var r = Row(SearchPeriods.Current, null, url, 30, 800, 7);
            r.StartDate = DateOnly.FromDateTime(now).AddDays(1);
            r.EndDate = r.StartDate.AddDays(27);
            db.Set<SearchConsoleRow>().Add(r);
            await db.SaveChangesAsync();
            return await ContentRefresh.MeasureAsync(db, now, CancellationToken.None);
        });
        var list = await Json(await content.GetAsync("/api/marketing/content-refresh"));
        var got = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id);
        Assert.Equal(RefreshStatuses.Measured, got.GetProperty("status").GetString());
        Assert.Contains("12 → 30 clicks", got.GetProperty("measure").GetProperty("summary").GetString());
    }

    // ---------- Item 11 and defect #3: the trial lifecycle ----------

    [Fact]
    public void Onboarding_comes_from_kavanii_facts_and_trial_states_decide_the_sequence()
    {
        var summary = new KavaniiPracticeSummary(Guid.NewGuid(), "P", null, [], 1, 0, 1, 0, null);
        var owners = new KavaniiPracticeOwners(summary.PracticeId,
        [
            new KavaniiPracticeOwnerAccess(Guid.NewGuid(), "O", "o@p.test", true, true, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), 0, false),
            new KavaniiPracticeOwnerAccess(Guid.NewGuid(), "Q", "q@p.test", false, true, new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc), 0, false),
        ]);
        var steps = TrialOnboarding.Steps(summary, owners);
        Assert.Equal(["signed-in", "practitioner", "location"], steps.Where(s => s.Done).Select(s => s.Key));
        Assert.Equal(60, TrialOnboarding.Percent(steps));
        Assert.Equal(new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc), TrialOnboarding.LastActive(owners));
        Assert.Null(TrialOnboarding.LastActive(null));

        var now = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        var a = new BillingAccount { Status = BillingStatuses.Trial, TrialStartedUtc = now.AddDays(-10), TrialEndsUtc = now.AddDays(3), OnboardingPercent = 20 };
        Assert.True(TrialStates.InState(a, TrialStates.Started, now));
        Assert.True(TrialStates.InState(a, TrialStates.LowSetup, now));
        Assert.True(TrialStates.InState(a, TrialStates.Ending, now));
        Assert.False(TrialStates.InState(a, TrialStates.Expired, now));
        a.OnboardingPercent = 80;
        Assert.False(TrialStates.InState(a, TrialStates.LowSetup, now));
        Assert.Null(TrialStates.StopReason(a, TrialStates.Ending, now));
        a.Status = BillingStatuses.Active;
        Assert.Equal("Converted", TrialStates.StopReason(a, TrialStates.Ending, now));
        a.Status = BillingStatuses.TrialExpired;
        a.TrialEndsUtc = now.AddDays(-2);
        Assert.True(TrialStates.InState(a, TrialStates.Expired, now));
        Assert.Equal("Trial ended", TrialStates.StopReason(a, TrialStates.Ending, now));

        // A lifecycle sequence doesn't treat "linked to an account" as converted, but still honours consent.
        var s = new MarketingSubscriber { Email = "o@p.test", EmailConsent = true, EmailConsentUtc = now, EmailConsentSource = "web form" };
        var lead = new Lead { PracticeName = "P", Status = LeadStatuses.Trial, LinkedAccountId = Guid.NewGuid() };
        Assert.Equal("Converted", EngageJobs.StopReason(s, lead, false));
        Assert.Null(EngageJobs.LifecycleStopReason(s, lead, new BillingAccount { Status = BillingStatuses.Trial, TrialEndsUtc = now.AddDays(2) },
            TrialStates.Ending, false, now));
        Assert.Equal("Unsubscribed", EngageJobs.LifecycleStopReason(s, lead, null, TrialStates.Ending, true, now));
    }

    [Fact]
    public async Task Trial_progress_and_last_active_sync_from_kavanii()
    {
        var kavanii = new StubKavanii();
        using var f = new BackOfficeFactory { KavaniiHandler = kavanii };
        f.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        f.Settings["Kavanii:ClientId"] = "backoffice";
        f.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        var account = await f.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Trial;
            a.OnboardingPercent = 5; // typed in by staff earlier
        });
        kavanii.Practices.Add(new StubKavanii.Practice(account.PracticeId, account.PracticeName, "trialing"));
        kavanii.Activity[account.PracticeId] = new StubKavanii.Usage(2, 3, 1, 40);
        var login = DateTime.UtcNow.AddHours(-2);
        kavanii.Owners[account.PracticeId] = [new StubKavanii.Owner(Guid.NewGuid(), "Owner", "owner@p.test", LastLoginUtc: login)];

        await using (var scope = f.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<TrialActivitySync>().RunAsync(CancellationToken.None);
            Assert.Equal(1, result.Updated);
        }
        var saved = await f.WithDb(db => db.BillingAccounts.AsNoTracking().SingleAsync(a => a.Id == account.Id));
        Assert.Equal(100, saved.OnboardingPercent);
        Assert.NotNull(saved.ActivitySyncedUtc);
        Assert.Equal(login, saved.LastActiveUtc!.Value, TimeSpan.FromSeconds(1));

        // From the trial page, on demand.
        kavanii.Activity[account.PracticeId] = new StubKavanii.Usage(1, 0, 0, 0);
        var sales = await f.SignedInClient(StaffRole.Sales);
        var detail = await Json(await sales.PostAsync($"/api/trials/{account.Id}/sync-activity", null));
        Assert.Equal(40, detail.GetProperty("trial").GetProperty("onboardingPercent").GetInt32());
        var steps = detail.GetProperty("onboarding").EnumerateArray().ToList();
        Assert.Equal(5, steps.Count);
        Assert.False(steps.Single(s => s.GetProperty("key").GetString() == "location").GetProperty("done").GetBoolean());
    }

    [Fact]
    public async Task An_ending_trial_joins_the_expiry_sequence_and_a_new_trial_does_not()
    {
        var now = DateTime.UtcNow;
        var ending = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Trial;
            a.TrialStartedUtc = now.AddDays(-12);
            a.TrialEndsUtc = now.AddDays(2);
        });
        var fresh = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Trial;
            a.TrialStartedUtc = now.AddDays(-1);
            a.TrialEndsUtc = now.AddDays(13);
        });
        Lead L(BillingAccount a) => new()
        {
            PracticeName = a.PracticeName, Status = LeadStatuses.Trial, LinkedAccountId = a.Id, ContactEmail = $"{Guid.NewGuid():N}@p.test",
            EmailConsent = true, EmailConsentUtc = now.AddDays(-20), EmailConsentSource = "web form", CreatedUtc = now, UpdatedUtc = now,
        };
        var endingLead = L(ending);
        var freshLead = L(fresh);
        var seq = new NurtureSequence
        {
            Name = Unique("Trial ending"), EnrolTrialState = TrialStates.Ending, Status = SequenceStatuses.Active, CreatedBy = "test",
            CreatedUtc = now, UpdatedUtc = now,
        };
        await factory.WithDb(async db =>
        {
            db.Set<Lead>().AddRange(endingLead, freshLead);
            var draft = new ContentDraft
            {
                Type = ContentTypes.Email, Title = "Your trial ends soon", Body = "Hi", Status = ContentStatuses.Approved, OwnerName = "test",
                CreatedUtc = now, UpdatedUtc = now,
            };
            db.Set<ContentDraft>().Add(draft);
            db.Set<NurtureSequence>().Add(seq);
            db.Set<NurtureStep>().Add(new NurtureStep { SequenceId = seq.Id, Position = 1, DelayDays = 1, ContentDraftId = draft.Id });
            return await db.SaveChangesAsync();
        });
        await using (var scope = factory.Services.CreateAsyncScope())
            await EngageJobs.RunSequencesAsync(scope.ServiceProvider, CancellationToken.None);
        var enrolled = await factory.WithDb(db => db.Set<NurtureEnrolment>().Where(e => e.SequenceId == seq.Id)
            .Join(db.Set<MarketingSubscriber>(), e => e.SubscriberId, s => s.Id, (e, s) => s.LeadId).ToListAsync());
        Assert.Equal([endingLead.Id], enrolled.Cast<Guid>());

        // Sequences can be set up by trial state, but not mixed with a tag.
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var bad = await marketing.PostAsJsonAsync("/api/marketing/engage/sequences",
            new SequenceRequest("Mixed", "vip", null, null, null, TrialStates.Started));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    // ---------- Item 12 and defect #6: usage, caps and connection tests ----------

    [Fact]
    public void Usage_is_priced_only_when_a_price_is_set()
    {
        var usage = new UsageCosts.Usage(2_000_000, 500_000, 10, 300, 4000);
        var none = UsageCosts.Lines(usage, new UsageCostSettings());
        Assert.All(none, l => Assert.Null(l.Cost));
        Assert.All(none, l => Assert.False(l.Priced));

        var s = new UsageCostSettings
        {
            AiInputPerMillion = 4.5m, AiOutputPerMillion = 18m, ImagePrice = 0.06m, SmsPerSegment = 0.05m, EmailPerThousand = 1m,
            SmsCap = 20m, AiCap = 100m,
        };
        var lines = UsageCosts.Lines(usage, s).ToDictionary(l => l.Category);
        Assert.Equal(18m, lines[UsageCategories.Ai].Cost);
        Assert.Equal(0.6m, lines[UsageCategories.Images].Cost);
        Assert.Equal(15m, lines[UsageCategories.Sms].Cost);
        Assert.Equal(75, lines[UsageCategories.Sms].CapPercent);
        Assert.Equal(4m, lines[UsageCategories.Email].Cost);
        Assert.Null(lines[UsageCategories.Email].CapPercent);
        Assert.Equal([UsageCategories.Sms], UsageCosts.OverAlert(lines.Values, 70).Select(l => l.Category));
    }

    [Fact]
    public async Task Reaching_the_sms_cap_stops_marketing_sms_and_alerts_once()
    {
        using var f = new BackOfficeFactory();
        var now = DateTime.UtcNow;
        await f.WithDb(async db =>
        {
            db.Set<UsageCostSettings>().Add(new UsageCostSettings { SmsPerSegment = 0.10m, SmsCap = 1m, AlertPercent = 80 });
            db.Set<AutomationSettings>().Add(new AutomationSettings { AlertEmail = "ops@kavanii.test" });
            for (var i = 0; i < 6; i++)
                db.Set<MarketingMessage>().Add(new MarketingMessage
                {
                    Channel = "sms", Address = "+61400000000", DedupeKey = $"t:{i}", Status = MessageStatuses.Sent, Segments = 2,
                    CreatedUtc = now, SentUtc = now,
                });
            return await db.SaveChangesAsync();
        });
        await f.WithDb(async db =>
        {
            Assert.Contains("cap", await UsageCosts.CapReachedAsync(db, UsageCategories.Sms, now, CancellationToken.None));
            Assert.Null(await UsageCosts.CapReachedAsync(db, UsageCategories.Email, now, CancellationToken.None));
            Assert.Equal(1, await UsageCosts.AlertAsync(db, f.Emails, now, CancellationToken.None));
            Assert.Equal(0, await UsageCosts.AlertAsync(db, f.Emails, now, CancellationToken.None)); // once a month
            return 0;
        });
        Assert.Single(f.Emails.Sent, e => e.Subject == "Back Office usage alert");

        var marketing = await f.SignedInClient(StaffRole.Marketing);
        var usage = await Json(await marketing.GetAsync("/api/marketing/usage"));
        var sms = usage.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("category").GetString() == "sms");
        Assert.Equal(12, sms.GetProperty("quantity").GetInt64());
        Assert.Equal(1.2m, sms.GetProperty("cost").GetDecimal());
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PutAsJsonAsync("/api/marketing/usage",
            new UsageSettingsRequest(null, null, null, -1, null, null, null, null, null, null))).StatusCode);
    }

    [Fact]
    public async Task Google_and_ads_connection_tests_make_a_live_read_only_call()
    {
        var google = new FakeGoogle();
        var app = factory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Google:OAuthClientId"] = "cid", ["Google:OAuthClientSecret"] = "csecret", ["Google:OAuthRefreshToken"] = "rt",
                ["GoogleAds:DeveloperToken"] = "devtoken", ["GoogleAds:CustomerId"] = "123-456-7890", ["GoogleAds:RefreshToken"] = "ads-rt",
            }));
            b.ConfigureTestServices(s =>
                s.AddHttpClient(MarketingSetup.GoogleHttpClient).ConfigurePrimaryHttpMessageHandler(() => new KeepAliveHandler(google)));
        });
        google.Respond = (url, _) => url.Contains("searchAnalytics/query")
            ? (HttpStatusCode.OK, """{"rows":[]}""")
            : url.Contains("googleAds:search")
                ? (HttpStatusCode.Forbidden, """{"error":{"message":"The developer token is not approved."}}""")
                : (HttpStatusCode.NotFound, "{}");
        var config = app.Services.GetRequiredService<IConfiguration>();
        var s = MarketingSettings.From(config);
        await using var scope = app.Services.CreateAsyncScope();
        var reports = scope.ServiceProvider.GetRequiredService<GoogleReportsClient>();
        var places = scope.ServiceProvider.GetRequiredService<PlacesClient>();

        var (ok, message) = await GoogleConnectionTest.GoogleAsync(s, places, reports, DateTime.UtcNow, CancellationToken.None);
        Assert.True(ok, message);
        Assert.Contains("Search Console: answered", message);
        Assert.Contains(google.Requests, r => r.Url.Contains("searchAnalytics/query"));

        var (adsOk, adsMessage) = await GoogleConnectionTest.AdsAsync(s, reports, DateTime.UtcNow, CancellationToken.None);
        Assert.False(adsOk);
        Assert.StartsWith("Google Ads refused", adsMessage);

        var none = await GoogleConnectionTest.GoogleAsync(MarketingSettings.From(new ConfigurationBuilder().Build()), places, reports,
            DateTime.UtcNow, CancellationToken.None);
        Assert.False(none.Ok);
        Assert.StartsWith("Not connected", none.Message);
    }

    private sealed class KeepAliveHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    // ---------- Item 13: roles ----------

    [Fact]
    public void Marketing_areas_map_to_the_split_permissions()
    {
        Assert.Contains(Perms.MarketingSeoEdit, MarketingEndpoints.ManagePermsFor("seo/register"));
        Assert.Contains(Perms.MarketingSeoEdit, MarketingEndpoints.ManagePermsFor("competitors"));
        Assert.Contains(Perms.MarketingContentEdit, MarketingEndpoints.ManagePermsFor("content-refresh/abc/status"));
        Assert.Contains(Perms.MarketingContentEdit, MarketingEndpoints.ManagePermsFor("studio/items"));
        Assert.Equal([Perms.MarketingEdit], MarketingEndpoints.ManagePermsFor("automation"));
        Assert.Equal(6, Perms.JobRoles.Length);
        Assert.Contains(StaffRoleDefinition.Seed, r => r.Name == "Read-only" && r.IsBuiltIn);
        var readOnly = Perms.Decode(StaffRoleDefinition.Seed.Single(r => r.Name == "Read-only").Permissions);
        Assert.DoesNotContain(readOnly, p => p.EndsWith(":edit") || p.EndsWith(":create") || p.EndsWith(":delete"));
        var rep = Perms.Decode(StaffRoleDefinition.Seed.Single(r => r.Name == "Sales rep").Permissions);
        Assert.DoesNotContain(Perms.RevenueView, rep);
        Assert.Contains(Perms.RevenueView, Perms.Decode(StaffRoleDefinition.Seed.Single(r => r.Name == "Sales manager").Permissions));
    }

    [Fact]
    public async Task Seo_and_content_roles_change_only_their_own_area()
    {
        Guid Role(string name) => Perms.JobRoles.Single(r => r.Name == name).Id;
        var seo = await factory.SignedInClientAs(Role("SEO specialist"));
        var content = await factory.SignedInClientAs(Role("Content manager"));
        var readOnly = await factory.SignedInClientAs(Role("Read-only"));
        var keyword = "role test " + Guid.NewGuid().ToString("N")[..5];

        Assert.True((await seo.PutAsJsonAsync("/api/marketing/seo/register", new KeywordPageRequest(keyword, null, null))).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await seo.PostAsJsonAsync("/api/marketing/content-refresh",
            new RefreshQueueRequest("https://k.test/x", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await seo.PutAsJsonAsync("/api/marketing/automation",
            new AutomationRequest(null, null, null, null, null, null, null, null))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await content.PutAsJsonAsync("/api/marketing/seo/register",
            new KeywordPageRequest(keyword + "x", null, null))).StatusCode);

        // Read-only sees Marketing but changes nothing.
        Assert.True((await readOnly.GetAsync("/api/marketing/command")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.PutAsJsonAsync("/api/marketing/seo/register",
            new KeywordPageRequest(keyword + "y", null, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.PostAsync("/api/marketing/jobs/daily", null)).StatusCode);
    }
}
