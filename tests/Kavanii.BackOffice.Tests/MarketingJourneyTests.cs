using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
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

/// <summary>Journeys: the graph rules, conditions, SMS hours, and the engine (consent, stops, never twice, exits).</summary>
public sealed class MarketingJourneyTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static JourneyStep Step(string key, string kind, string? next = null, string? yes = null, string? no = null,
        int wait = 0, string? cond = null, string? value = null, string? refKey = null, Guid? content = null, int timeout = 0) =>
        new()
        {
            Key = key, Kind = kind, NextKey = next, YesKey = yes, NoKey = no, WaitHours = wait, ConditionKind = cond,
            ConditionValue = value, RefKey = refKey, ContentDraftId = content, TimeoutHours = timeout,
            TaskTitle = kind == JourneyStepKinds.Task ? "Call {practice}" : null,
        };

    // ---------- Graph rules ----------

    [Fact]
    public void A_sound_graph_passes_and_each_fault_is_named()
    {
        var ok = new[]
        {
            Step("a", "email", next: "w", content: Guid.NewGuid()), Step("w", "wait", next: "b", wait: 24),
            Step("b", "branch", yes: "end", no: "end", cond: JourneyConditions.Clicked, refKey: "a"), Step("end", "end"),
        };
        Assert.Empty(JourneyRules.Validate("a", ok));

        var dangling = new[] { Step("a", "task", next: "ghost"), Step("end", "end") };
        Assert.Contains(JourneyRules.Validate("a", dangling), e => e.Contains("ghost"));

        Assert.Contains(JourneyRules.Validate("zzz", ok), e => e.Contains("first step"));

        var island = ok.Append(Step("lonely", "task", next: "end")).ToArray();
        Assert.Contains(JourneyRules.Validate("a", island), e => e.Contains("lonely") && e.Contains("reached"));

        var half = new[] { Step("b", "branch", yes: "end", cond: JourneyConditions.HasTag, value: "x"), Step("end", "end") };
        Assert.Contains(JourneyRules.Validate("b", half), e => e.Contains("no"));

        var badRef = new[] { Step("t", "task", next: "b"), Step("b", "branch", yes: "end", no: "end", cond: JourneyConditions.Clicked, refKey: "t"), Step("end", "end") };
        Assert.Contains(JourneyRules.Validate("t", badRef), e => e.Contains("email step"));
    }

    [Fact]
    public void A_loop_needs_a_wait_and_a_way_out()
    {
        var noWait = new[]
        {
            Step("t", "task", next: "b"),
            Step("b", "branch", yes: "end", no: "t", cond: JourneyConditions.HasTag, value: "x"), Step("end", "end"),
        };
        Assert.Contains(JourneyRules.Validate("t", noWait), e => e.Contains("loop"));

        var withWait = new[]
        {
            Step("t", "task", next: "w"), Step("w", "wait", next: "b", wait: 24),
            Step("b", "branch", yes: "end", no: "t", cond: JourneyConditions.HasTag, value: "x"), Step("end", "end"),
        };
        Assert.Empty(JourneyRules.Validate("t", withWait));

        var forever = new[] { Step("t", "task", next: "w"), Step("w", "wait", next: "t", wait: 24), Step("end", "end") };
        Assert.NotEmpty(JourneyRules.Validate("t", forever));
    }

    // ---------- Conditions ----------

    private static JourneyFacts Facts(DateTime now, MarketingSubscriber? s = null, Lead? lead = null, BillingAccount? account = null,
        MarketingMessage? email = null) => new(now, s ?? new MarketingSubscriber(), lead, account, _ => email);

    [Fact]
    public void Each_branch_condition_reads_the_right_thing()
    {
        var now = new DateTime(2026, 12, 15, 1, 0, 0, DateTimeKind.Utc);
        bool Test(string kind, string? value, JourneyFacts f) =>
            JourneyRules.Evaluate(Step("b", "branch", cond: kind, value: value, refKey: "mail"), f);

        Assert.False(Test(JourneyConditions.Clicked, null, Facts(now)));
        Assert.False(Test(JourneyConditions.Clicked, null, Facts(now, email: new MarketingMessage { Opens = 3 })));
        Assert.True(Test(JourneyConditions.Clicked, null, Facts(now, email: new MarketingMessage { Clicks = 1 })));
        Assert.True(Test(JourneyConditions.Opened, null, Facts(now, email: new MarketingMessage { Opens = 1 })));
        Assert.False(Test(JourneyConditions.Opened, null, Facts(now, email: new MarketingMessage())));

        Assert.True(Test(JourneyConditions.LeadStatus, LeadStatuses.Interested, Facts(now, lead: new Lead { Status = LeadStatuses.Interested })));
        Assert.False(Test(JourneyConditions.LeadStatus, LeadStatuses.Interested, Facts(now, lead: new Lead { Status = LeadStatuses.New })));
        Assert.False(Test(JourneyConditions.LeadStatus, LeadStatuses.Interested, Facts(now)));

        Assert.True(Test(JourneyConditions.OnboardingAtLeast, "30", Facts(now, account: new BillingAccount { OnboardingPercent = 30 })));
        Assert.False(Test(JourneyConditions.OnboardingAtLeast, "30", Facts(now, account: new BillingAccount { OnboardingPercent = 29 })));
        Assert.False(Test(JourneyConditions.OnboardingAtLeast, "30", Facts(now, account: new BillingAccount())));

        Assert.True(Test(JourneyConditions.ActiveWithinDays, "3", Facts(now, account: new BillingAccount { LastActiveUtc = now.AddDays(-2) })));
        Assert.False(Test(JourneyConditions.ActiveWithinDays, "3", Facts(now, account: new BillingAccount { LastActiveUtc = now.AddDays(-4) })));
        Assert.False(Test(JourneyConditions.ActiveWithinDays, "3", Facts(now)));

        var tagged = new MarketingSubscriber { Tags = ",expo,vip," };
        Assert.True(Test(JourneyConditions.HasTag, "VIP", Facts(now, tagged)));
        Assert.False(Test(JourneyConditions.HasTag, "other", Facts(now, tagged)));
    }

    [Fact]
    public void Sms_only_goes_between_8am_and_8pm_Sydney()
    {
        // Mid December Sydney is UTC+11.
        Assert.True(JourneyRules.SmsHoursOpen(new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc))); // 11:00
        Assert.False(JourneyRules.SmsHoursOpen(new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc))); // 21:00
        Assert.False(JourneyRules.SmsHoursOpen(new DateTime(2026, 12, 14, 20, 0, 0, DateTimeKind.Utc))); // 07:00
        Assert.True(JourneyRules.SmsHoursOpen(new DateTime(2026, 12, 14, 21, 0, 0, DateTimeKind.Utc))); // 08:00
        Assert.Equal(new DateTime(2026, 12, 14, 21, 0, 0, DateTimeKind.Utc), JourneyRules.NextSmsWindow(new DateTime(2026, 12, 14, 20, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(new DateTime(2026, 12, 15, 21, 0, 0, DateTimeKind.Utc), JourneyRules.NextSmsWindow(new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc)));
    }

    // ---------- Engine ----------

    private sealed record Host(WebApplicationFactory<Program> App, EngageFakeCampaignGate Gate)
    {
        public async Task<T> Db<T>(Func<BackOfficeDbContext, Task<T>> action)
        {
            await using var scope = App.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>());
        }

        public async Task<JourneyRunResult> Run(DateTime at)
        {
            await using var scope = App.Services.CreateAsyncScope();
            return await JourneyEngine.RunAsync(scope.ServiceProvider, CancellationToken.None, at);
        }
    }

    private Host Start()
    {
        var gate = new EngageFakeCampaignGate();
        var settings = new Dictionary<string, string?>
        {
            ["Marketing:SenderName"] = "Kavanii Pty Ltd",
            ["Marketing:SenderContact"] = "hello@kavanii.com.au",
            ["Marketing:PostalAddress"] = "PO Box 123, Sydney NSW 2001",
            ["Marketing:PublicBaseUrl"] = "https://backoffice.kavanii.test",
        };
        var app = factory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings));
            b.ConfigureTestServices(s => s.AddScoped<ICampaignGate>(_ => gate));
        });
        return new Host(app, gate);
    }

    private static readonly DateTime Noon = new(2026, 12, 15, 1, 0, 0, DateTimeKind.Utc); // 12:00 in Sydney

    private static ContentDraft Draft(string type, bool approved = true) => new()
    {
        Type = type, Title = type == "email" ? "Hello {{name}}" : "Nudge",
        Body = type == "email" ? "Hi {{name}}, [see more](https://kavanii.com.au/x)." : "Hi, your trial is waiting.",
        Status = approved ? ContentStatuses.Approved : ContentStatuses.Draft, OwnerId = Guid.NewGuid(), OwnerName = "Test",
        CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
    };

    private static MarketingSubscriber Subscriber(string tag, bool sms = false, bool email = true) => new()
    {
        Name = "Sam Smith", PracticeName = "Smith Physio", Email = $"sam-{Guid.NewGuid():N}@physio.test", Tags = $",{tag},",
        Mobile = sms ? "04" + Random.Shared.NextInt64(10000000, 99999999) : null,
        EmailConsent = email, EmailConsentUtc = DateTime.UtcNow, EmailConsentSource = "web form",
        SmsConsent = sms, SmsConsentUtc = sms ? DateTime.UtcNow : null, SmsConsentSource = sms ? "web form" : null,
        CreatedBy = "test", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
    };

    private static async Task<Journey> Save(Host host, Journey j, params JourneyStep[] steps)
    {
        j.StartKey = steps[0].Key;
        j.CreatedBy = "test";
        j.CreatedUtc = j.UpdatedUtc = DateTime.UtcNow;
        await host.Db(async db =>
        {
            db.Set<Journey>().Add(j);
            foreach (var s in steps) { s.JourneyId = j.Id; db.Set<JourneyStep>().Add(s); }
            await db.SaveChangesAsync();
            return 0;
        });
        return j;
    }

    private static Journey TagJourney(string tag, string status = SequenceStatuses.Active) =>
        new() { Name = "Test " + tag, Status = status, TriggerKind = JourneyTriggers.Tag, TriggerValue = tag };

    private static string NewTag() => "j" + Guid.NewGuid().ToString("N")[..10];

    private static async Task<(Journey J, MarketingSubscriber S, ContentDraft Mail)> MailJourney(Host host)
    {
        var tag = NewTag();
        var mail = Draft("email");
        var sub = Subscriber(tag);
        await host.Db(async db => { db.AddRange(mail, sub); await db.SaveChangesAsync(); return 0; });
        var j = await Save(host, TagJourney(tag), Step("mail", "email", next: "end", content: mail.Id), Step("end", "end"));
        return (j, sub, mail);
    }

    [Fact]
    public async Task A_tag_enrols_one_email_goes_once_and_a_second_run_sends_nothing_more()
    {
        var host = Start();
        var (j, sub, _) = await MailJourney(host);
        var first = await host.Run(Noon);
        Assert.True(first.Enrolled >= 1);
        Assert.True(first.Sent >= 1);
        var second = await host.Run(Noon.AddHours(1));
        Assert.Equal(0, second.Sent);
        Assert.Equal(0, second.Enrolled);
        var path = await host.Db(db => db.Set<JourneyEvent>().Where(e => e.JourneyId == j.Id).OrderBy(e => e.Seq).Select(e => e.Outcome).ToListAsync());
        Assert.Equal(["Email sent", "Finished"], path);
        Assert.Equal(1, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == sub.Id && m.Kind == "journey")));
    }

    [Fact]
    public async Task A_run_that_repeats_a_step_does_not_send_the_email_again()
    {
        var host = Start();
        var (j, sub, _) = await MailJourney(host);
        await host.Run(Noon);
        // Put the person back on the email step, as if the save after sending had been lost.
        await host.Db(async db =>
        {
            var e = await db.Set<JourneyEnrolment>().SingleAsync(x => x.JourneyId == j.Id);
            e.Status = EnrolmentStatuses.Active; e.CurrentKey = "mail"; e.NextRunUtc = Noon;
            await db.SaveChangesAsync();
            return 0;
        });
        await host.Run(Noon.AddMinutes(15));
        Assert.Equal(1, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == sub.Id && m.Kind == "journey")));
        Assert.Equal(EnrolmentStatuses.Completed, (await host.Db(db => db.Set<JourneyEnrolment>().SingleAsync(e => e.JourneyId == j.Id))).Status);
    }

    [Fact]
    public async Task Draft_journeys_do_not_run()
    {
        var host = Start();
        var tag = NewTag();
        var sub = Subscriber(tag);
        var mail = Draft("email");
        await host.Db(async db => { db.AddRange(mail, sub); await db.SaveChangesAsync(); return 0; });
        var j = await Save(host, TagJourney(tag, SequenceStatuses.Draft), Step("mail", "email", next: "end", content: mail.Id), Step("end", "end"));
        await host.Run(Noon);
        Assert.Equal(0, await host.Db(db => db.Set<JourneyEnrolment>().CountAsync(e => e.JourneyId == j.Id)));
    }

    [Fact]
    public async Task A_branch_follows_whether_the_email_was_clicked()
    {
        var host = Start();
        var tag = NewTag();
        var mail = Draft("email");
        var clicker = Subscriber(tag);
        var reader = Subscriber(tag);
        await host.Db(async db => { db.AddRange(mail, clicker, reader); await db.SaveChangesAsync(); return 0; });
        var j = await Save(host, TagJourney(tag),
            Step("mail", "email", next: "w", content: mail.Id), Step("w", "wait", next: "b", wait: 24),
            Step("b", "branch", yes: "done", no: "quiet-task", cond: JourneyConditions.Clicked, refKey: "mail"),
            Step("quiet-task", "task", next: "done"), Step("done", "end"));
        await host.Run(Noon);
        Assert.Equal(2, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => (m.SubscriberId == clicker.Id || m.SubscriberId == reader.Id) && m.Kind == "journey")));
        await host.Db(async db =>
        {
            var m = await db.Set<MarketingMessage>().SingleAsync(x => x.SubscriberId == clicker.Id && x.Kind == "journey");
            m.Clicks = 1; m.FirstClickUtc = Noon.AddHours(2);
            await db.SaveChangesAsync();
            return 0;
        });
        await host.Run(Noon.AddHours(25));
        var outcomes = await host.Db(async db => await db.Set<JourneyEvent>().Where(e => e.JourneyId == j.Id && e.StepKey == "b").Select(e => e.Outcome).ToListAsync());
        Assert.Equal(1, outcomes.Count(o => o.StartsWith("Yes")));
        Assert.Equal(1, outcomes.Count(o => o.StartsWith("No")));
    }

    [Fact]
    public async Task Wait_until_takes_the_yes_path_when_met_and_the_timeout_path_when_not()
    {
        var host = Start();
        var tag = NewTag();
        var withTag = Subscriber(tag);
        var without = Subscriber(tag);
        await host.Db(async db => { db.AddRange(withTag, without); await db.SaveChangesAsync(); return 0; });
        var j = await Save(host, TagJourney(tag),
            Step("hold", "wait-until", yes: "met", no: "late", cond: JourneyConditions.HasTag, value: "vip", timeout: 48),
            Step("met", "end"), Step("late", "end"));
        await host.Run(Noon);
        Assert.Equal(2, await host.Db(db => db.Set<JourneyEnrolment>().CountAsync(e => e.JourneyId == j.Id && e.Status == EnrolmentStatuses.Active)));
        await host.Db(async db => { (await db.Set<MarketingSubscriber>().SingleAsync(s => s.Id == withTag.Id)).Tags += "vip,"; await db.SaveChangesAsync(); return 0; });
        await host.Run(Noon.AddHours(2));
        var done = await host.Db(db => db.Set<JourneyEvent>().Where(e => e.JourneyId == j.Id && e.StepKey == "hold").Select(e => e.Outcome).ToListAsync());
        Assert.Single(done);
        Assert.StartsWith("Met", done[0]);
        await host.Run(Noon.AddHours(50));
        done = await host.Db(db => db.Set<JourneyEvent>().Where(e => e.JourneyId == j.Id && e.StepKey == "hold").Select(e => e.Outcome).ToListAsync());
        Assert.Equal(2, done.Count);
        Assert.Contains(done, o => o.StartsWith("Timed out"));
    }

    [Fact]
    public async Task Sms_waits_for_Sydney_daytime_and_skips_people_who_did_not_agree()
    {
        var host = Start();
        var tag = NewTag();
        var sms = Draft("sms");
        var agreed = Subscriber(tag, sms: true);
        var noSms = Subscriber(tag, sms: false);
        await host.Db(async db => { db.AddRange(sms, agreed, noSms); await db.SaveChangesAsync(); return 0; });
        var j = await Save(host, TagJourney(tag), Step("text", "sms", next: "end", content: sms.Id), Step("end", "end"));

        var night = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc); // 9pm in Sydney
        await host.Run(night);
        Assert.Equal(0, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == agreed.Id)));
        var held = await host.Db(db => db.Set<JourneyEnrolment>().SingleAsync(e => e.JourneyId == j.Id && e.SubscriberId == agreed.Id));
        Assert.Equal(EnrolmentStatuses.Active, held.Status);
        Assert.Equal(JourneyRules.NextSmsWindow(night), held.NextRunUtc);
        Assert.Contains("SMS hours", held.Note);
        // No SMS consent: the step is skipped, nothing is texted.
        Assert.Equal(EnrolmentStatuses.Completed, (await host.Db(db => db.Set<JourneyEnrolment>().SingleAsync(e => e.JourneyId == j.Id && e.SubscriberId == noSms.Id))).Status);
        Assert.Equal(0, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == noSms.Id)));

        await host.Run(JourneyRules.NextSmsWindow(night).AddMinutes(10));
        var message = await host.Db(db => db.Set<MarketingMessage>().SingleAsync(m => m.SubscriberId == agreed.Id));
        Assert.Equal("sms", message.Channel);
        Assert.InRange(message.Segments, 1, 2);
    }

    [Fact]
    public async Task The_emergency_stop_holds_sends_and_they_go_once_it_is_off()
    {
        var host = Start();
        var (j, sub, _) = await MailJourney(host);
        await SetAutomation(host, a => a.StopOutbound = true);
        try
        {
            await host.Run(Noon);
            Assert.Equal(0, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == sub.Id)));
            var e = await host.Db(db => db.Set<JourneyEnrolment>().SingleAsync(x => x.JourneyId == j.Id));
            Assert.Equal(EnrolmentStatuses.Active, e.Status);
            Assert.Contains("emergency stop", e.Note);
        }
        finally { await SetAutomation(host, a => a.StopOutbound = false); }
        await host.Run(Noon.AddMinutes(15));
        Assert.Equal(1, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == sub.Id)));
    }

    [Fact]
    public async Task Advisory_mode_runs_nothing()
    {
        var host = Start();
        var (j, sub, _) = await MailJourney(host);
        await SetAutomation(host, a => a.EmailSequencesMode = AutomationModes.Advisory);
        try
        {
            var r = await host.Run(Noon);
            Assert.Equal(0, r.Sent);
            Assert.Equal(0, r.Enrolled);
            Assert.Equal(0, await host.Db(db => db.Set<JourneyEnrolment>().CountAsync(e => e.JourneyId == j.Id)));
        }
        finally { await SetAutomation(host, a => a.EmailSequencesMode = AutomationModes.Approval); }
        await host.Run(Noon);
        Assert.Equal(1, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == sub.Id)));
    }

    private static Task SetAutomation(Host host, Action<AutomationSettings> change) => host.Db(async db =>
    {
        var s = await db.Set<AutomationSettings>().FirstOrDefaultAsync(x => x.Id == 1);
        if (s is null) { s = new AutomationSettings(); db.Set<AutomationSettings>().Add(s); }
        change(s);
        await db.SaveChangesAsync();
        return 0;
    });

    [Fact]
    public async Task People_leave_when_they_unsubscribe_or_become_customers_and_staff_can_remove_them()
    {
        var host = Start();
        var tag = NewTag();
        var mail = Draft("email");
        var gone = Subscriber(tag);
        var customer = Subscriber(tag);
        var removed = Subscriber(tag);
        var stays = Subscriber(tag);
        var account = await factory.SeedAccount(a => a.Status = BillingStatuses.Trial);
        var lead = new Lead { PracticeName = "Cust Physio", ContactEmail = customer.Email, Status = LeadStatuses.Interested, LinkedAccountId = account.Id };
        customer.LeadId = lead.Id;
        await host.Db(async db => { db.AddRange(mail, gone, customer, removed, stays, lead); await db.SaveChangesAsync(); return 0; });
        var j = await Save(host, TagJourney(tag), Step("w", "wait", next: "mail", wait: 24), Step("mail", "email", next: "end", content: mail.Id), Step("end", "end"));
        await host.Run(Noon);
        Assert.Equal(4, await host.Db(db => db.Set<JourneyEnrolment>().CountAsync(e => e.JourneyId == j.Id && e.Status == EnrolmentStatuses.Active)));

        await host.Db(async db =>
        {
            db.Set<MarketingSuppression>().Add(new MarketingSuppression { Kind = "email", Value = gone.Email!, Source = "unsubscribe-link", CreatedUtc = Noon });
            (await db.BillingAccounts.SingleAsync(a => a.Id == account.Id)).Status = BillingStatuses.Active;
            var e = await db.Set<JourneyEnrolment>().SingleAsync(x => x.JourneyId == j.Id && x.SubscriberId == removed.Id);
            JourneyEngine.RemoveByStaff(db, e, "Staff", Noon);
            await db.SaveChangesAsync();
            return 0;
        });
        await host.Run(Noon.AddHours(25));
        var reasons = await host.Db(async db => await db.Set<JourneyEnrolment>().Where(e => e.JourneyId == j.Id).ToDictionaryAsync(e => e.SubscriberId, e => e.ExitReason));
        Assert.Equal("Unsubscribed", reasons[gone.Id]);
        Assert.Equal("Became a customer", reasons[customer.Id]);
        Assert.Equal("Removed by Staff", reasons[removed.Id]);
        Assert.Null(reasons[stays.Id]);
        Assert.Equal(0, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == gone.Id || m.SubscriberId == customer.Id || m.SubscriberId == removed.Id)));
        Assert.Equal(1, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == stays.Id)));
    }

    [Fact]
    public async Task A_campaign_journey_runs_only_while_the_campaign_is_approved()
    {
        var host = Start();
        var (j, sub, _) = await MailJourney(host);
        var campaign = Guid.NewGuid();
        await host.Db(async db => { (await db.Set<Journey>().SingleAsync(x => x.Id == j.Id)).CampaignId = campaign; await db.SaveChangesAsync(); return 0; });
        await host.Run(Noon);
        Assert.Equal(0, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == sub.Id)));
        host.Gate.Approved[campaign] = "Spring trials";
        await host.Run(Noon.AddMinutes(15));
        Assert.Equal(1, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == sub.Id)));
        Assert.Contains(host.Gate.Checks, c => c.Id == campaign && c.Channel == "email");
    }

    [Fact]
    public async Task Content_that_is_not_approved_holds_the_person_instead_of_sending()
    {
        var host = Start();
        var tag = NewTag();
        var mail = Draft("email", approved: false);
        var sub = Subscriber(tag);
        await host.Db(async db => { db.AddRange(mail, sub); await db.SaveChangesAsync(); return 0; });
        var j = await Save(host, TagJourney(tag), Step("mail", "email", next: "end", content: mail.Id), Step("end", "end"));
        await host.Run(Noon);
        Assert.Equal(0, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == sub.Id)));
        Assert.Equal(EnrolmentStatuses.Active, (await host.Db(db => db.Set<JourneyEnrolment>().SingleAsync(e => e.JourneyId == j.Id))).Status);
    }

    // ---------- Trials and the starter templates ----------

    [Fact]
    public async Task Starter_templates_are_made_as_drafts_with_unapproved_content()
    {
        var host = Start();
        foreach (var info in JourneyTemplates.All)
        {
            var j = await host.Db(db => JourneyTemplates.CreateAsync(db, info.Key, "Tester", DateTime.UtcNow, CancellationToken.None));
            Assert.NotNull(j);
            Assert.Equal(SequenceStatuses.Draft, j!.Status);
            var steps = await host.Db(db => db.Set<JourneyStep>().Where(s => s.JourneyId == j.Id).ToListAsync());
            Assert.Empty(JourneyRules.Validate(j.StartKey, steps));
            var ids = steps.Select(s => s.ContentDraftId).OfType<Guid>().ToList();
            var content = await host.Db(db => db.Set<ContentDraft>().Where(d => ids.Contains(d.Id)).ToListAsync());
            Assert.NotEmpty(content);
            Assert.All(content, d => Assert.Equal(ContentStatuses.Draft, d.Status));
        }
        Assert.Contains(JourneyTemplates.All, t => t.Name == "Trial: activation");
        Assert.Contains(JourneyTemplates.All, t => t.Name == "Trial: expiring");
        Assert.Null(await host.Db(db => JourneyTemplates.CreateAsync(db, "nope", "Tester", DateTime.UtcNow, CancellationToken.None)));
    }

    [Fact]
    public async Task The_activation_journey_nudges_a_stalled_trial_and_calls_one_that_went_quiet()
    {
        var host = Start();
        var now = DateTime.UtcNow;
        // Mid-morning in Sydney on or after now, so the SMS step is inside SMS hours.
        var start = JourneyRules.NextSmsWindow(now).AddHours(2);
        var account = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Trial; a.TrialStartedUtc = now; a.TrialEndsUtc = now.AddDays(14); a.OnboardingPercent = 10;
        });
        var lead = new Lead
        {
            PracticeName = "Trial Physio " + Guid.NewGuid().ToString("N")[..5], ContactEmail = $"t-{Guid.NewGuid():N}@physio.test",
            PhoneDigits = "0412345678", Status = LeadStatuses.Trial, LinkedAccountId = account.Id,
            EmailConsent = true, EmailConsentUtc = now, EmailConsentSource = "trial signup",
            SmsConsent = true, SmsConsentUtc = now, SmsConsentSource = "trial signup",
        };
        await host.Db(async db => { db.Add(lead); await db.SaveChangesAsync(); return 0; });
        var journey = await host.Db(async db =>
        {
            var j = (await JourneyTemplates.CreateAsync(db, JourneyTemplates.Activation, "Tester", now, CancellationToken.None))!;
            j.Status = SequenceStatuses.Active;
            var ids = await db.Set<JourneyStep>().Where(s => s.JourneyId == j.Id && s.ContentDraftId != null).Select(s => s.ContentDraftId!.Value).ToListAsync();
            foreach (var d in await db.Set<ContentDraft>().Where(d => ids.Contains(d.Id)).ToListAsync()) d.Status = ContentStatuses.Approved;
            await db.SaveChangesAsync();
            return j;
        });
        await host.Run(start);
        var sub = await host.Db(db => db.Set<MarketingSubscriber>().SingleAsync(s => s.LeadId == lead.Id));
        Assert.True(sub.SmsConsent);
        Assert.Equal(1, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == sub.Id && m.Channel == "email")));

        await host.Run(start.AddHours(49)); // welcome + 2 days: onboarding is 10%, under 30, so SMS and task
        Assert.Equal(1, await host.Db(db => db.Set<MarketingMessage>().CountAsync(m => m.SubscriberId == sub.Id && m.Channel == "sms")));
        Assert.Equal(1, await host.Db(db => db.Set<SalesTask>().CountAsync(t => t.Kind == "journey" && t.AccountId == account.Id)));

        await host.Run(start.AddHours(49 + 121)); // five days later, not active in 3 days: call task
        var tasks = await host.Db(db => db.Set<SalesTask>().Where(t => t.Kind == "journey" && t.AccountId == account.Id).Select(t => t.Title).ToListAsync());
        Assert.Equal(2, tasks.Count);
        Assert.Contains(tasks, t => t.Contains(lead.PracticeName) && t.Contains("Check in"));
        var enrolment = await host.Db(db => db.Set<JourneyEnrolment>().SingleAsync(e => e.JourneyId == journey.Id && e.SubscriberId == sub.Id));
        Assert.Equal(EnrolmentStatuses.Completed, enrolment.Status);
        var path = await host.Db(db => db.Set<JourneyEvent>().Where(e => e.EnrolmentId == enrolment.Id).OrderBy(e => e.Seq).Select(e => e.StepKey).ToListAsync());
        Assert.Contains("nudge-sms", path);
        Assert.DoesNotContain("tips", path);
        Assert.Contains("call-task", path);
        Assert.DoesNotContain("convert", path);
    }

    // ---------- API ----------

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<HttpClient> SignIn(Host host)
    {
        const string password = "correct-horse-battery-1";
        string email;
        byte[] secret;
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<StaffUser>>();
            var protector = scope.ServiceProvider.GetRequiredService<MfaSecretProtector>();
            secret = Totp.NewSecret();
            var user = new StaffUser
            {
                Email = $"journey-{Guid.NewGuid():N}@kavanii.test", Name = "Test Marketing", Role = StaffRole.Marketing,
                CreatedUtc = DateTime.UtcNow, MfaEnabled = true, MfaSecret = protector.Protect(Base32.Encode(secret)),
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
        (await client.PostAsJsonAsync("/api/auth/mfa", new { mfaToken = token, code = Totp.ComputeAt(secret, DateTimeOffset.UtcNow) })).EnsureSuccessStatusCode();
        return client;
    }

    [Fact]
    public async Task The_api_checks_the_graph_locks_steps_after_enrolment_and_copies_to_a_new_version()
    {
        var host = Start();
        var client = await SignIn(host);
        var tag = NewTag();
        var mail = Draft("email");
        var sub = Subscriber(tag);
        await host.Db(async db => { db.AddRange(mail, sub); await db.SaveChangesAsync(); return 0; });

        object Body(string name, object[] steps) => new { name, triggerKind = "tag", triggerValue = tag, startKey = "mail", steps };
        var okSteps = new object[]
        {
            new { key = "mail", kind = "email", contentDraftId = mail.Id, nextKey = "end" }, new { key = "end", kind = "end" },
        };

        var bad = await client.PostAsJsonAsync("/api/marketing/engage/journeys",
            Body("Bad", [new { key = "mail", kind = "email", contentDraftId = mail.Id, nextKey = "ghost" }, new { key = "end", kind = "end" }]));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var created = await client.PostAsJsonAsync("/api/marketing/engage/journeys", Body("Good journey", okSteps));
        created.EnsureSuccessStatusCode();
        var createdJson = await Json(created);
        var id = createdJson.GetProperty("id").GetGuid();
        Assert.Equal("draft", createdJson.GetProperty("status").GetString());

        await host.Db(async db => { (await db.Set<ContentDraft>().SingleAsync(d => d.Id == mail.Id)).Status = ContentStatuses.InReview; await db.SaveChangesAsync(); return 0; });
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/marketing/engage/journeys/{id}/activate", null)).StatusCode);
        await host.Db(async db => { (await db.Set<ContentDraft>().SingleAsync(d => d.Id == mail.Id)).Status = ContentStatuses.Approved; await db.SaveChangesAsync(); return 0; });
        (await client.PostAsync($"/api/marketing/engage/journeys/{id}/activate", null)).EnsureSuccessStatusCode();

        await host.Run(Noon);
        // Locked: the same steps may be saved (a rename), changed steps may not.
        (await client.PutAsJsonAsync($"/api/marketing/engage/journeys/{id}", Body("Renamed", okSteps))).EnsureSuccessStatusCode();
        var changed = await client.PutAsJsonAsync($"/api/marketing/engage/journeys/{id}", Body("Renamed",
            [new { key = "mail", kind = "email", contentDraftId = mail.Id, nextKey = "wait" },
             new { key = "wait", kind = "wait", waitHours = 24, nextKey = "end" }, new { key = "end", kind = "end" }]));
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);

        (await client.PostAsync($"/api/marketing/engage/journeys/{id}/pause", null)).EnsureSuccessStatusCode();
        var copy = await Json(await client.PostAsync($"/api/marketing/engage/journeys/{id}/copy", null));
        Assert.Equal("draft", copy.GetProperty("status").GetString());
        Assert.Equal(2, copy.GetProperty("version").GetInt32());
        Assert.False(copy.GetProperty("locked").GetBoolean());
        Assert.Equal(2, copy.GetProperty("stepCount").GetInt32());

        var detail = await Json(await client.GetAsync($"/api/marketing/engage/journeys/{id}"));
        Assert.Equal(1, detail.GetProperty("steps")[0].GetProperty("passed").GetInt32());
        var enrolment = detail.GetProperty("enrolments")[0];
        Assert.Equal("completed", enrolment.GetProperty("status").GetString());
        Assert.True(enrolment.GetProperty("path").GetArrayLength() >= 2);

        var starter = await client.PostAsync("/api/marketing/engage/journeys/templates/trial-expiring", null);
        starter.EnsureSuccessStatusCode();
        Assert.Equal("draft", (await Json(starter)).GetProperty("journey").GetProperty("status").GetString());
    }
}
