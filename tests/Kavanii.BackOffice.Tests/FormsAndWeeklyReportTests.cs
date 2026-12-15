using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>The weekly growth report (schedule, content, recipients, test send) and the website form builder.</summary>
public sealed class FormsAndWeeklyReportTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    // Sydney is UTC+11 in summer (AEDT) and UTC+10 in winter (AEST).
    private static DateTime Utc(int y, int m, int d, int h, int min = 0) => new(y, m, d, h, min, 0, DateTimeKind.Utc);

    // ---------- Weekly report: schedule ----------

    [Fact]
    public void The_report_is_due_from_Monday_8_am_Sydney_and_only_once_a_week()
    {
        // Summer: Monday 14 Dec 2026, 8:00 AEDT is Sunday 13 Dec 21:00 UTC.
        Assert.False(WeeklyReportRules.IsDue(Utc(2026, 12, 13, 20, 59), null));
        Assert.True(WeeklyReportRules.IsDue(Utc(2026, 12, 13, 21), null));
        // Winter: Monday 6 Jul 2026, 8:00 AEST is Sunday 5 Jul 22:00 UTC.
        Assert.False(WeeklyReportRules.IsDue(Utc(2026, 7, 5, 21, 59), null));
        Assert.True(WeeklyReportRules.IsDue(Utc(2026, 7, 5, 22), null));
        // The day daylight saving ended (Sunday 5 Apr 2026, 3 am to 2 am): Monday 6 Apr 8:00 AEST is 22:00 UTC the day before.
        Assert.False(WeeklyReportRules.IsDue(Utc(2026, 4, 5, 21), null));
        Assert.True(WeeklyReportRules.IsDue(Utc(2026, 4, 5, 22), null));
        // And when it started (Sunday 4 Oct 2026, 2 am to 3 am): Monday 5 Oct 8:00 AEDT is 21:00 UTC on the Sunday.
        Assert.False(WeeklyReportRules.IsDue(Utc(2026, 10, 4, 20), null));
        Assert.True(WeeklyReportRules.IsDue(Utc(2026, 10, 4, 21), null));
        // A catch-up through Tuesday, then nothing until next Monday.
        Assert.True(WeeklyReportRules.IsDue(Utc(2026, 12, 15, 5), null));
        Assert.False(WeeklyReportRules.IsDue(Utc(2026, 12, 15, 14), null));
        Assert.False(WeeklyReportRules.IsDue(Utc(2026, 12, 16, 22), null));

        // Once per Sydney week.
        var monday = WeeklyReportRules.WeekStart(Utc(2026, 12, 13, 22));
        Assert.Equal(new DateOnly(2026, 12, 14), monday);
        Assert.False(WeeklyReportRules.IsDue(Utc(2026, 12, 13, 22), WeeklyReportRules.WeekKey(monday)));
        Assert.True(WeeklyReportRules.IsDue(Utc(2026, 12, 20, 21), WeeklyReportRules.WeekKey(monday)));

        // The report covers last Monday to Sunday.
        Assert.Equal((new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 13)), WeeklyReportRules.ReportWeek(Utc(2026, 12, 13, 22)));
        Assert.Equal((new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 13)), WeeklyReportRules.ReportWeek(Utc(2026, 12, 16, 3)));
    }

    [Fact]
    public void Recipient_lists_are_cleaned()
    {
        Assert.Equal(["a@x.test", "b@x.test"], WeeklyReportRules.ParseRecipients("A@x.test, b@x.test;a@x.test\nnot-an-email"));
        Assert.Empty(WeeklyReportRules.ParseRecipients(null));
    }

    // ---------- Weekly report: recipients ----------

    [Fact]
    public async Task By_default_it_goes_to_active_owners_admins_and_the_marketing_manager()
    {
        var admin = await factory.SeedStaff(StaffRole.Admin);
        var owner = await factory.SeedStaff(StaffRole.PlatformOwner);
        var sales = await factory.SeedStaff(StaffRole.Sales);
        var gone = await factory.SeedStaff(StaffRole.Admin);
        var manager = await factory.SeedStaff(StaffRole.Marketing);
        var plainMarketing = await factory.SeedStaff(StaffRole.Marketing);
        await factory.WithDb(async db =>
        {
            (await db.StaffUsers.FirstAsync(u => u.Id == gone.Id)).IsActive = false;
            (await db.StaffUsers.FirstAsync(u => u.Id == manager.Id)).RoleDefinitionId = new Guid("6b1c0f0e-0000-4000-8000-000000000008");
            return await db.SaveChangesAsync();
        });

        var (emails, isDefault) = await factory.WithDb(db => WeeklyReport.RecipientsAsync(db, new AutomationSettings(), default));
        Assert.True(isDefault);
        Assert.Contains(admin.Email, emails);
        Assert.Contains(owner.Email, emails);
        Assert.Contains(manager.Email, emails);
        Assert.DoesNotContain(sales.Email, emails);
        Assert.DoesNotContain(gone.Email, emails);
        Assert.DoesNotContain(plainMarketing.Email, emails);

        var (saved, savedDefault) = await factory.WithDb(db =>
            WeeklyReport.RecipientsAsync(db, new AutomationSettings { WeeklyReportRecipients = "ceo@kavanii.test" }, default));
        Assert.False(savedDefault);
        Assert.Equal(["ceo@kavanii.test"], saved);
    }

    // ---------- Weekly report: content ----------

    [Fact]
    public async Task The_report_uses_last_weeks_funnel_spend_recommendations_and_top_open_items()
    {
        var plan = await factory.WithDb(db => db.Plans.AsNoTracking().OrderBy(p => p.MonthlyExGstCents).FirstAsync(p => p.MonthlyExGstCents > 0));
        // Monday 13 Jan 2031, 9 am Sydney (AEDT). Last week is 6 to 12 January; no other test uses these dates.
        var now = Utc(2031, 1, 12, 22);
        var inWeek = Utc(2031, 1, 8, 3);
        Lead L(string name) => new()
        {
            PracticeName = name + " " + Guid.NewGuid().ToString("N")[..4], Channel = AttributionChannels.Paid, CreatedUtc = inWeek, UpdatedUtc = inWeek,
        };
        var first = L("Report Physio");
        var second = L("Report Chiro");
        first.MqlUtc = inWeek;
        var trial = new BillingAccount
        {
            PracticeId = Guid.NewGuid(), PracticeName = "Report Trial", Status = BillingStatuses.Trial, PlanCode = plan.Code,
            TrialStartedUtc = inWeek, CreatedUtc = inWeek, UpdatedUtc = inWeek,
        };
        var paying = new BillingAccount
        {
            PracticeId = Guid.NewGuid(), PracticeName = first.PracticeName, Status = BillingStatuses.Active, PlanCode = plan.Code,
            TrialStartedUtc = Utc(2030, 12, 20, 3), FirstPaidUtc = inWeek, CreatedUtc = Utc(2030, 12, 20, 3), UpdatedUtc = inWeek,
        };
        MarketingRecommendation Rec(string key, string status, int priority, DateTime? decided = null) => new()
        {
            Source = "test", SourceKey = "weekly-report-" + key + Guid.NewGuid().ToString("N")[..6], Area = "operations",
            Action = "Action " + key, Reason = "Because", Impact = RecommendationImpacts.High, Priority = priority, Status = status,
            DecidedUtc = decided, CreatedUtc = inWeek, UpdatedUtc = inWeek, LastSeenUtc = inWeek,
        };
        await factory.WithDb(async db =>
        {
            db.BillingAccounts.AddRange(trial, paying);
            await db.SaveChangesAsync();
            first.LinkedAccountId = paying.Id;
            first.Status = LeadStatuses.Won;
            db.Set<Lead>().AddRange(first, second);
            db.Set<LeadEvent>().Add(new LeadEvent
            {
                LeadId = first.Id, Kind = LeadEventKinds.Status, Code = LeadStatuses.DemoBooked, CreatedBy = "test", OccurredUtc = inWeek,
            });
            db.Set<AdSpendDay>().Add(new AdSpendDay
            {
                Platform = AdPlatforms.GoogleAds, Date = new DateOnly(2031, 1, 7), AdCampaign = "Jan search", Spend = 600m, Source = "manual",
                CreatedBy = "test", CreatedUtc = inWeek,
            });
            db.Set<MarketingRecommendation>().AddRange(
                Rec("approved", RecommendationStatuses.Approved, 5, inWeek),
                Rec("done", RecommendationStatuses.Done, 5, inWeek),
                Rec("done-old", RecommendationStatuses.Done, 5, Utc(2031, 1, 1, 3)),
                Rec("top1", RecommendationStatuses.Open, 5000), Rec("top2", RecommendationStatuses.Open, 4000),
                Rec("top3", RecommendationStatuses.Open, 3000), Rec("fourth", RecommendationStatuses.Open, 2000));
            return await db.SaveChangesAsync();
        });

        var model = await factory.WithDb(db => WeeklyReport.BuildAsync(db, factory.Services.GetRequiredService<MarketingSettings>(), now, default));
        Assert.Equal((new DateOnly(2031, 1, 6), new DateOnly(2031, 1, 12)), (model.From, model.To));
        var funnel = model.Funnel.ToDictionary(s => s.Key);
        Assert.Equal(2, funnel["leads"].Count);
        Assert.Equal(1, funnel["mqls"].Count);
        Assert.Equal(1, funnel["demos"].Count);
        Assert.Equal(1, funnel["trials"].Count);
        Assert.Equal(1, funnel["customers"].Count);
        Assert.Equal(600m, model.AdSpend);
        Assert.Equal(600m, model.CostPerCustomer);
        Assert.True(model.TargetCustomers > 0);
        Assert.Equal(1, model.ApprovedLastWeek);
        Assert.Equal(1, model.DoneLastWeek);
        Assert.Equal(["Action top1", "Action top2", "Action top3"], model.TopOpen.Select(r => r.Action));

        var mail = WeeklyReportRules.Render(model, test: false);
        Assert.Contains("6 Jan to 12 Jan", mail.Text);
        Assert.Contains("Ad spend: $600.", mail.Text);
        Assert.Contains("Cost per new customer: $600.", mail.Text);
        Assert.Contains("Approved last week: 1. Done last week: 1.", mail.Text);
        Assert.Contains("1. Action top1", mail.Text);
        Assert.DoesNotContain("Action fourth", mail.Text);
        // No public address is set in tests, so there's no link; with one, the email links to the dashboard.
        Assert.Contains("Open Growth, then Dashboard", mail.Text);
        var linked = WeeklyReportRules.Render(model with { DashboardUrl = "https://bo.kavanii.test/#/marketing/dashboard" }, test: false);
        Assert.Contains("href=\"https://bo.kavanii.test/#/marketing/dashboard\"", linked.Html);
        Assert.Contains("Open the dashboard: https://bo.kavanii.test/#/marketing/dashboard", linked.Text);
        Assert.StartsWith("[Test] ", WeeklyReportRules.Render(model, test: true).Subject);
        Assert.DoesNotContain("[Test]", mail.Subject);
    }

    // ---------- Weekly report: sending ----------

    [Fact]
    public async Task It_sends_once_a_week_to_the_saved_recipients_and_a_test_goes_only_to_the_person_asking()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var a = $"weekly-a-{Guid.NewGuid():N}@kavanii.test";
        var b = $"weekly-b-{Guid.NewGuid():N}@kavanii.test";

        // Validation, then save.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/marketing/weekly-report", new { recipients = "nope" })).StatusCode);
        var saved = await Json(await admin.PutAsJsonAsync("/api/marketing/weekly-report", new { recipients = $"{a}, {b}" }));
        Assert.False(saved.GetProperty("usingDefault").GetBoolean());
        Assert.Equal(2, saved.GetProperty("effectiveRecipients").GetArrayLength());
        Assert.Contains("Growth report", saved.GetProperty("preview").GetProperty("text").GetString());

        int Count(string to) => factory.Emails.Sent.Count(e => e.To == to && e.Subject.StartsWith("Kavanii growth report"));
        async Task<string?> Run(DateTime when)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await WeeklyReport.RunDueAsync(scope.ServiceProvider, when, default);
        }

        var monday = Utc(2031, 1, 12, 22);
        Assert.Contains("Not due", await Run(Utc(2031, 1, 12, 20)));
        Assert.Equal(0, Count(a));
        Assert.Contains("Sent to 2 of 2", await Run(monday));
        Assert.Equal((1, 1), (Count(a), Count(b)));
        var mail = factory.Emails.Sent.Last(e => e.To == a);
        Assert.NotNull(mail.Html);
        // Run again the same week (the job runs every 15 minutes while it's due): nothing more goes out.
        Assert.Contains("Not due", await Run(monday.AddHours(3)));
        Assert.Contains("Not due", await Run(monday.AddDays(1)));
        Assert.Equal(1, Count(a));
        Assert.Equal("2031-01-13", await factory.WithDb(async db => (await Automation.LoadAsync(db, default)).WeeklyReportLastWeek));
        // Next week it goes again.
        Assert.Contains("Sent to 2 of 2", await Run(monday.AddDays(7)));
        Assert.Equal(2, Count(a));

        // The outbound stop is for marketing email and SMS; this internal email isn't blocked by it.
        await admin.PutAsJsonAsync("/api/marketing/automation", new { stopOutbound = true, stopReason = "test" });
        try { Assert.Contains("Sent to 2 of 2", await Run(monday.AddDays(14))); }
        finally { await admin.PutAsJsonAsync("/api/marketing/automation", new { stopOutbound = false }); }
        Assert.Equal(3, Count(a));

        // A test goes to the signed-in person only, is marked, and doesn't use up the week.
        var before = await factory.WithDb(async db => (await Automation.LoadAsync(db, default)).WeeklyReportLastWeek);
        var test = await Json(await admin.PostAsync("/api/marketing/weekly-report/test", null));
        var to = test.GetProperty("sentTo").GetString()!;
        Assert.NotEqual(a, to);
        Assert.Contains(factory.Emails.Sent, e => e.To == to && e.Subject.StartsWith("[Test] Kavanii growth report"));
        Assert.Equal(3, Count(a));
        Assert.Equal(before, await factory.WithDb(async db => (await Automation.LoadAsync(db, default)).WeeklyReportLastWeek));

        // Only people who manage marketing can change or test it; anyone who can see the tab can read it.
        var sales = await factory.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/marketing/weekly-report")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PutAsJsonAsync("/api/marketing/weekly-report", new { recipients = a })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsync("/api/marketing/weekly-report/test", null)).StatusCode);
        // Emptying the list goes back to the default.
        Assert.True((await Json(await admin.PutAsJsonAsync("/api/marketing/weekly-report", new { recipients = "" }))).GetProperty("usingDefault").GetBoolean());
    }

    [Fact]
    public async Task The_job_is_in_the_automation_list_with_run_history()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var view = await Json(await admin.GetAsync("/api/marketing/automation"));
        Assert.Contains(view.GetProperty("jobs").EnumerateArray(), j => j.GetProperty("job").GetString() == JobNames.WeeklyReport);
        var run = await Json(await admin.PostAsync($"/api/marketing/automation/jobs/{JobNames.WeeklyReport}/run", null));
        Assert.Equal("ok", run.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(run.GetProperty("summary").GetString()));
    }

    // ---------- Forms: builder ----------

    private static object FormBody(string name = "Demo form", string type = "demo-request", object[]? fields = null,
        string? consentEmail = "Yes, email me about Kavanii.", string? consentSms = null, string? tag = "demo-lead", string? redirect = null,
        Guid? campaign = null, bool active = true) => new
    {
        name, type, active,
        fields = fields ?? [new { key = "name", required = true }, new { key = "email", required = true }, new { key = "practitioners", required = false }],
        consentEmailText = consentEmail, consentSmsText = consentSms, thanksMessage = "Thanks, we'll call you.", redirectUrl = redirect, tag,
        campaignId = campaign,
    };

    private async Task<Guid> MakeForm(HttpClient admin, object? body = null)
    {
        var r = await admin.PostAsJsonAsync("/api/marketing/forms", body ?? FormBody());
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await Json(r)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Forms_are_checked_when_saved_and_only_managers_can_save_them()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        async Task<string> Bad(object body)
        {
            var r = await admin.PostAsJsonAsync("/api/marketing/forms", body);
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            return (await Json(r)).GetProperty("title").GetString()!;
        }
        Assert.Contains("name", await Bad(FormBody(name: " ")));
        Assert.Contains("demo request", await Bad(FormBody(type: "newsletter")));
        Assert.Contains("at least one", await Bad(FormBody(fields: [])));
        Assert.Contains("from the list", await Bad(FormBody(fields: [new { key = "password", required = true }])));
        Assert.Contains("only be added once", await Bad(FormBody(fields: [new { key = "email", required = true }, new { key = "email", required = false }])));
        Assert.Contains("email address or a phone", await Bad(FormBody(fields: [new { key = "name", required = true }], consentEmail: null)));
        Assert.Contains("needs the email question", await Bad(FormBody(fields: [new { key = "phone", required = true }], consentEmail: "Email me")));
        Assert.Contains("needs the phone question", await Bad(FormBody(fields: [new { key = "email", required = true }], consentEmail: null, consentSms: "Text me")));
        Assert.Contains("https", await Bad(FormBody(redirect: "http://kavanii.test/thanks")));
        Assert.Contains("campaign", await Bad(FormBody(campaign: Guid.NewGuid())));

        var id = await MakeForm(admin, FormBody(tag: "Demo Lead"));
        var detail = await Json(await admin.GetAsync($"/api/marketing/forms/{id}"));
        Assert.Equal("demo-lead", detail.GetProperty("form").GetProperty("tag").GetString());
        var embed = detail.GetProperty("embed").GetString()!;
        Assert.Contains($"data-kavanii-form=\"{id}\"", embed);
        Assert.Contains("/api/public/forms/embed.js", embed);
        Assert.Contains($"/api/public/forms/{id}/page", embed);

        var update = await admin.PutAsJsonAsync($"/api/marketing/forms/{id}", FormBody(name: "Renamed", active: false));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal("Renamed", (await Json(await admin.GetAsync($"/api/marketing/forms/{id}"))).GetProperty("form").GetProperty("name").GetString());
        Assert.Contains(((await Json(await admin.GetAsync("/api/marketing/forms"))).GetProperty("items")).EnumerateArray(),
            f => f.GetProperty("id").GetGuid() == id);

        var sales = await factory.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/marketing/forms")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/marketing/forms", FormBody())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PutAsJsonAsync($"/api/marketing/forms/{id}", FormBody())).StatusCode);
    }

    // ---------- Forms: public ----------

    private static object Submit(string email, string? name = "Sam Lee", bool consent = false, string? company = null, long elapsed = 6000,
        string? practitioners = "4", string? phone = null, string? message = null, string? utmCampaign = null) => new
    {
        name, email, phone, practitioners, message, emailConsent = consent, company, elapsedMs = elapsed,
        landingPage = "https://www.kavanii.test/demo", referrer = "https://www.google.com/", utmSource = "google", utmMedium = "cpc", utmCampaign,
    };

    [Fact]
    public async Task The_public_definition_and_embed_script_need_no_sign_in_and_hide_forms_that_are_off()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var id = await MakeForm(admin, FormBody(consentSms: null));
        var web = factory.Client(withHeader: false);

        var def = await Json(await web.GetAsync($"/api/public/forms/{id}"));
        Assert.Equal("Request a demo", def.GetProperty("button").GetString());
        var fields = def.GetProperty("fields").EnumerateArray().ToList();
        Assert.Equal(["name", "email", "practitioners"], fields.Select(f => f.GetProperty("key").GetString()));
        Assert.Equal("Number of practitioners", fields[2].GetProperty("label").GetString());
        Assert.True(fields[1].GetProperty("required").GetBoolean());
        Assert.Equal("Yes, email me about Kavanii.", def.GetProperty("consent").GetProperty("email").GetString());
        Assert.Equal(JsonValueKind.Null, def.GetProperty("consent").GetProperty("sms").ValueKind);
        // Nothing internal is published: no tag, campaign or redirect.
        Assert.False(def.TryGetProperty("tag", out _));
        Assert.False(def.TryGetProperty("campaignId", out _));

        var script = await web.GetAsync("/api/public/forms/embed.js");
        Assert.Equal("application/javascript", script.Content.Headers.ContentType?.MediaType);
        var js = await script.Content.ReadAsStringAsync();
        Assert.Contains("data-kavanii-form", js);
        Assert.Contains("X-Requested-With", js);
        var page = await web.GetAsync($"/api/public/forms/{id}/page");
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Contains($"data-kavanii-form=\"{id}\"", await page.Content.ReadAsStringAsync());

        await admin.PutAsJsonAsync($"/api/marketing/forms/{id}", FormBody(active: false));
        Assert.Equal(HttpStatusCode.NotFound, (await web.GetAsync($"/api/public/forms/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await factory.Client().PostAsJsonAsync($"/api/public/forms/{id}/submit", Submit("x@y.test"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.GetAsync($"/api/public/forms/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task A_submission_with_consent_makes_a_lead_records_consent_and_adds_the_tag()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var program = new MarketingProgram
        {
            Name = "Form campaign", Channels = "web", CreatedBy = "test", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
        };
        await factory.WithDb(async db => { db.Set<MarketingProgram>().Add(program); return await db.SaveChangesAsync(); });
        var id = await MakeForm(admin, FormBody(name: "Guide form", type: "guide-download", campaign: program.Id));
        var web = factory.Client();
        var email = $"sam-{Guid.NewGuid():N}@physio.test";

        var r = await web.PostAsJsonAsync($"/api/public/forms/{id}/submit", Submit(email, consent: true, phone: "0400 000 000", message: "ignored"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        Assert.True(body.GetProperty("ok").GetBoolean());
        Assert.Equal("Thanks, we'll call you.", body.GetProperty("message").GetString());

        var lead = await factory.WithDb(db => db.Set<Lead>().AsNoTracking().FirstAsync(l => l.ContactEmail == email));
        Assert.Equal(LeadSources.Website, lead.Source);
        Assert.Equal("Sam Lee", lead.ContactName);
        Assert.Equal(4, lead.PractitionerCount);
        Assert.Null(lead.ContactPhone);   // not asked by this form
        Assert.Null(lead.Notes);          // not asked either
        Assert.Equal(AttributionChannels.Paid, lead.Channel);
        Assert.Equal("google", lead.UtmSource);
        Assert.Equal(program.Id, lead.CampaignId);
        Assert.True(lead.EmailConsent);
        Assert.Contains("Guide form", lead.EmailConsentSource);
        Assert.Contains("Yes, email me about Kavanii.", lead.EmailConsentSource);
        Assert.False(lead.SmsConsent);

        var (subscriber, consents) = await factory.WithDb(async db =>
        {
            var s = await db.Set<MarketingSubscriber>().AsNoTracking().FirstAsync(x => x.Email == email);
            return (s, await db.Set<MarketingConsentEvent>().AsNoTracking().Where(c => c.SubscriberId == s.Id).ToListAsync());
        });
        Assert.True(subscriber.EmailConsent);
        Assert.Contains(",demo-lead,", subscriber.Tags);
        Assert.Equal(lead.Id, subscriber.LeadId);
        Assert.Single(consents, c => c.Given && c.Channel == "email");

        var touch = await factory.WithDb(db => db.Set<LeadEvent>().AsNoTracking().Where(e => e.LeadId == lead.Id && e.Kind == LeadEventKinds.Touch).ToListAsync());
        Assert.Contains(touch, t => t.Detail == "Form: Guide form" && t.UtmMedium == "cpc");

        // A repeat from the same email merges into the same lead, and both count.
        await web.PostAsJsonAsync($"/api/public/forms/{id}/submit", Submit(email, consent: true));
        Assert.Equal(1, await factory.WithDb(db => db.Set<Lead>().CountAsync(l => l.ContactEmail == email)));
        var list = await Json(await admin.GetAsync($"/api/marketing/forms/{id}/submissions"));
        Assert.Equal(2, list.GetProperty("total").GetInt32());
        Assert.Equal(email, list.GetProperty("items")[0].GetProperty("contactEmail").GetString());
        var forms = await Json(await admin.GetAsync("/api/marketing/forms"));
        Assert.Equal(2, forms.GetProperty("items").EnumerateArray().Single(f => f.GetProperty("id").GetGuid() == id).GetProperty("submissions").GetInt32());
    }

    [Fact]
    public async Task Without_the_consent_box_ticked_the_lead_is_saved_but_no_marketing_consent_or_tag_is_recorded()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var id = await MakeForm(admin);
        var email = $"quiet-{Guid.NewGuid():N}@physio.test";

        Assert.Equal(HttpStatusCode.OK, (await factory.Client().PostAsJsonAsync($"/api/public/forms/{id}/submit", Submit(email, consent: false))).StatusCode);
        var lead = await factory.WithDb(db => db.Set<Lead>().AsNoTracking().FirstAsync(l => l.ContactEmail == email));
        Assert.False(lead.EmailConsent);
        Assert.Null(lead.EmailConsentSource);
        Assert.Equal(1, lead.IntentDemoRequests);
        Assert.False(await factory.WithDb(db => db.Set<MarketingSubscriber>().AnyAsync(s => s.Email == email)));
        Assert.False(await factory.WithDb(db => db.Set<MarketingConsentEvent>().AnyAsync(c => c.Source.Contains(email))));

        // A form with no consent wording never records consent, even if a script sends the flag.
        var plain = await MakeForm(admin, FormBody(consentEmail: null, tag: null));
        var other = $"plain-{Guid.NewGuid():N}@physio.test";
        await factory.Client().PostAsJsonAsync($"/api/public/forms/{plain}/submit", Submit(other, consent: true));
        Assert.False((await factory.WithDb(db => db.Set<Lead>().AsNoTracking().FirstAsync(l => l.ContactEmail == other))).EmailConsent);
    }

    [Fact]
    public async Task Bots_and_bad_forms_are_handled_like_the_website_lead_form()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var id = await MakeForm(admin);
        var web = factory.Client();
        var trap = $"bot-{Guid.NewGuid():N}@spam.test";
        var fast = $"fast-{Guid.NewGuid():N}@spam.test";

        // Hidden field filled, or sent too fast: the same thanks, nothing saved.
        var bot = await web.PostAsJsonAsync($"/api/public/forms/{id}/submit", Submit(trap, company: "Acme"));
        Assert.Equal(HttpStatusCode.OK, bot.StatusCode);
        Assert.True((await Json(bot)).GetProperty("ok").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await web.PostAsJsonAsync($"/api/public/forms/{id}/submit", Submit(fast, elapsed: 300))).StatusCode);
        Assert.False(await factory.WithDb(db => db.Set<Lead>().AnyAsync(l => l.ContactEmail == trap || l.ContactEmail == fast)));

        // Required questions, address and number checks.
        Assert.Equal(HttpStatusCode.BadRequest, (await web.PostAsJsonAsync($"/api/public/forms/{id}/submit", Submit($"n-{Guid.NewGuid():N}@x.test", name: null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await web.PostAsJsonAsync($"/api/public/forms/{id}/submit", Submit("not-an-email"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await web.PostAsJsonAsync($"/api/public/forms/{id}/submit", Submit($"p-{Guid.NewGuid():N}@x.test", practitioners: "many"))).StatusCode);
        // Without the app header it's refused like every other write.
        Assert.Equal(HttpStatusCode.BadRequest, (await factory.Client(withHeader: false).PostAsJsonAsync($"/api/public/forms/{id}/submit", Submit($"h-{Guid.NewGuid():N}@x.test"))).StatusCode);
    }

    [Fact]
    public async Task A_captcha_can_only_be_turned_on_once_the_Turnstile_keys_are_set()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var list = await Json(await admin.GetAsync("/api/marketing/forms"));
        Assert.False(list.GetProperty("captchaReady").GetBoolean());
        var refused = await admin.PostAsJsonAsync("/api/marketing/forms", WithCaptcha(FormBody()));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Turnstile", (await Json(refused)).GetProperty("title").GetString());

        // Off by default, and an older client that doesn't send it leaves it as it was.
        var id = await MakeForm(admin);
        Assert.False((await Json(await admin.GetAsync($"/api/marketing/forms/{id}"))).GetProperty("form").GetProperty("captcha").GetBoolean());
        Assert.Equal(JsonValueKind.Null, (await Json(await factory.Client(withHeader: false).GetAsync($"/api/public/forms/{id}"))).GetProperty("captcha").ValueKind);
    }

    [Fact]
    public async Task A_form_with_a_captcha_publishes_only_the_site_key_and_refuses_submissions_that_fail_the_check()
    {
        await using var host = new BackOfficeFactory();
        host.Settings[CaptchaSettings.SiteKeyKey] = "0xSITE";
        host.Settings[CaptchaSettings.SecretKeyKey] = "0xSECRET";
        var admin = await host.SignedInClient(StaffRole.Admin);
        Assert.True((await Json(await admin.GetAsync("/api/marketing/forms"))).GetProperty("captchaReady").GetBoolean());
        var id = await MakeForm(admin, WithCaptcha(FormBody()));
        var plain = await MakeForm(admin);

        var def = await Json(await host.Client(withHeader: false).GetAsync($"/api/public/forms/{id}"));
        Assert.Equal("turnstile", def.GetProperty("captcha").GetProperty("provider").GetString());
        Assert.Equal("0xSITE", def.GetProperty("captcha").GetProperty("siteKey").GetString());
        Assert.DoesNotContain("0xSECRET", def.GetRawText());
        Assert.Equal(JsonValueKind.Null, (await Json(await host.Client(withHeader: false).GetAsync($"/api/public/forms/{plain}"))).GetProperty("captcha").ValueKind);
        Assert.Contains("challenges.cloudflare.com/turnstile", await (await host.Client(withHeader: false).GetAsync("/api/public/forms/embed.js")).Content.ReadAsStringAsync());

        var web = host.Client();
        async Task<HttpResponseMessage> Send(string email, string? token) =>
            await web.PostAsJsonAsync($"/api/public/forms/{id}/submit", WithToken(Submit(email), token));
        async Task<bool> Saved(string email) => await host.WithDb(db => db.Set<Lead>().AnyAsync(l => l.ContactEmail == email));

        // No token or a failed one: refused with a message the person can act on, nothing saved.
        var none = $"none-{Guid.NewGuid():N}@x.test";
        var noToken = await Send(none, null);
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.Contains("robot", (await Json(noToken)).GetProperty("title").GetString());
        var bad = $"bad-{Guid.NewGuid():N}@x.test";
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(bad, "forged")).StatusCode);
        Assert.False(await Saved(none) || await Saved(bad));

        // Passed: saved, and the secret (never the site key) was used to check it.
        var ok = $"ok-{Guid.NewGuid():N}@x.test";
        Assert.Equal(HttpStatusCode.OK, (await Send(ok, "pass")).StatusCode);
        Assert.True(await Saved(ok));
        Assert.Contains(host.Captcha.Calls, c => c.Secret == "0xSECRET" && c.Token == "pass");

        // Cloudflare unreachable: real enquiries aren't lost.
        var down = $"down-{Guid.NewGuid():N}@x.test";
        Assert.Equal(HttpStatusCode.OK, (await Send(down, "down")).StatusCode);
        Assert.True(await Saved(down));

        // The token isn't used up on answers that are wrong anyway, and forms without a captcha never check one.
        var calls = host.Captcha.Calls.Count;
        Assert.Equal(HttpStatusCode.BadRequest, (await web.PostAsJsonAsync($"/api/public/forms/{id}/submit", WithToken(Submit("not-an-email"), "pass"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await web.PostAsJsonAsync($"/api/public/forms/{plain}/submit", Submit($"plain-{Guid.NewGuid():N}@x.test"))).StatusCode);
        Assert.Equal(calls, host.Captcha.Calls.Count);

        // Bots caught by the hidden field still get the quiet thank-you without a check.
        Assert.Equal(HttpStatusCode.OK, (await web.PostAsJsonAsync($"/api/public/forms/{id}/submit", Submit($"trap-{Guid.NewGuid():N}@x.test", company: "Acme"))).StatusCode);
        Assert.Equal(calls, host.Captcha.Calls.Count);
    }

    private static Dictionary<string, object?> WithCaptcha(object body) => Merge(body, "captcha", true);

    private static Dictionary<string, object?> WithToken(object body, string? token) => Merge(body, "captchaToken", token);

    private static Dictionary<string, object?> Merge(object body, string key, object? value)
    {
        var d = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(body))!;
        d[key] = value;
        return d;
    }

    [Fact]
    public async Task The_public_endpoints_are_rate_limited_and_only_the_website_origins_may_call_them_from_a_browser()
    {
        await using var host = new BackOfficeFactory();
        host.Settings["Web:ChatOrigins"] = "https://www.kavanii.test";
        host.Settings["Marketing:PublicPermitsPerMinute"] = "6";
        var admin = await host.SignedInClient(StaffRole.Admin);
        var r = await admin.PostAsJsonAsync("/api/marketing/forms", FormBody());
        var id = (await Json(r)).GetProperty("id").GetGuid();
        var web = host.Client(withHeader: false);

        HttpRequestMessage Get(string origin) =>
            new(HttpMethod.Get, $"/api/public/forms/{id}") { Headers = { { "Origin", origin } } };
        var allowed = await web.SendAsync(Get("https://www.kavanii.test"));
        Assert.Equal("https://www.kavanii.test", allowed.Headers.GetValues("Access-Control-Allow-Origin").Single());
        var denied = await web.SendAsync(Get("https://evil.test"));
        Assert.False(denied.Headers.Contains("Access-Control-Allow-Origin"));

        // A browser's preflight for the submit call is answered for the website and not for anyone else.
        HttpRequestMessage Preflight(string origin) => new(HttpMethod.Options, $"/api/public/forms/{id}/submit")
        {
            Headers = { { "Origin", origin }, { "Access-Control-Request-Method", "POST" }, { "Access-Control-Request-Headers", "content-type,x-requested-with" } },
        };
        Assert.True((await web.SendAsync(Preflight("https://www.kavanii.test"))).Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False((await web.SendAsync(Preflight("https://evil.test"))).Headers.Contains("Access-Control-Allow-Origin"));

        // Past the permits for a minute, calls from the same address are refused.
        HttpStatusCode last = HttpStatusCode.OK;
        for (var i = 0; i < 10 && last != HttpStatusCode.TooManyRequests; i++) last = (await web.GetAsync($"/api/public/forms/{id}")).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }
}
