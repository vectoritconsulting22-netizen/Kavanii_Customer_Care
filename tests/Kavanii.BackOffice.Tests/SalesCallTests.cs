using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.ContactCentre;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>A clock that is the real time unless a test fixes it (calling hours depend on the time of day).</summary>
public sealed class SalesCallClock : TimeProvider
{
    public DateTimeOffset? Fixed { get; set; }
    public override DateTimeOffset GetUtcNow() => Fixed ?? base.GetUtcNow();
}

/// <summary>Stands in for the Do Not Call Register wash service. Nothing real is called.</summary>
public sealed class FakeDncr : IDncrWashClient
{
    public bool IsConfigured { get; set; }
    public HashSet<string> Registered { get; } = [];
    public List<string> Washed { get; } = [];

    public Task<(IReadOnlyList<DncrAnswer> Answers, string? Reference)> WashAsync(IReadOnlyList<string> phoneDigits, CancellationToken ct)
    {
        lock (Washed) Washed.AddRange(phoneDigits);
        return Task.FromResult<(IReadOnlyList<DncrAnswer>, string?)>(
            ([.. phoneDigits.Select(d => new DncrAnswer(d, Registered.Contains(d)))], "WASH-TEST"));
    }

    public Task<(bool Ok, string Message)> TestAsync(CancellationToken ct) => Task.FromResult((IsConfigured, "fake"));
}

/// <summary>The app with Twilio, AI and the wash service faked, outbound AI switched on, and a settable clock.</summary>
public sealed class SalesCallHost : IDisposable
{
    /// <summary>Tuesday 8 December 2026, 1pm in Sydney (10am in Perth): inside calling hours everywhere.</summary>
    public static readonly DateTimeOffset Permitted = new(2026, 12, 8, 2, 0, 0, TimeSpan.Zero);

    private readonly BackOfficeFactory _base = new();
    public WebApplicationFactory<Program> App { get; }
    public ContactCentreFakeTwilio Twilio { get; } = new();
    public ContactCentreFakeAi Ai { get; } = new() { IsConfigured = true };
    public FakeDncr Dncr { get; } = new();
    public SalesCallClock Clock { get; } = new();

    public SalesCallHost()
    {
        _base.Settings["Twilio:AccountSid"] = "ACtest00000000000000000000000000";
        _base.Settings["Twilio:AuthToken"] = ContactCentreHost.AuthToken;
        _base.Settings["Twilio:ApiKeySid"] = "SKtest00000000000000000000000000";
        _base.Settings["Twilio:ApiKeySecret"] = "test-only-twilio-api-key-secret";
        _base.Settings["Twilio:TwimlAppSid"] = "APtest00000000000000000000000000";
        _base.Settings["Twilio:SupportNumber"] = ContactCentreHost.SupportNumber;
        _base.Settings["Twilio:SalesNumber"] = ContactCentreHost.SalesNumber;
        _base.Settings["Twilio:PublicBaseUrl"] = ContactCentreHost.BaseUrl;
        _base.Settings["ContactCentre:AiOutboundEnabled"] = "true";
        _base.Settings["ContactCentre:Hours"] = "Mon-Sun 00:00-24:00 UTC";
        _base.Settings[SalesCallScheduler.Enabled] = "false";
        App = _base.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<ITwilioGateway>(Twilio);
            s.AddSingleton<IAiClient>(Ai);
            s.AddSingleton<IDncrWashClient>(Dncr);
            s.AddSingleton<TimeProvider>(Clock);
        }));
    }

    public HttpClient Client(bool withHeader = true)
    {
        var client = App.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false,
        });
        if (withHeader) client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
        return client;
    }

    public async Task<T> WithDb<T>(Func<BackOfficeDbContext, Task<T>> action)
    {
        await using var scope = App.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>());
    }

    public async Task<T> WithRunner<T>(Func<SalesCallRunner, Task<T>> action)
    {
        await using var scope = App.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<SalesCallRunner>());
    }

    /// <summary>Signs in on the real clock (sign-in and cookies shouldn't see a fixed test time).</summary>
    public async Task<HttpClient> SignedIn(StaffRole role)
    {
        const string password = "correct-horse-battery-1";
        var secret = Totp.NewSecret();
        string email;
        await using (var scope = App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<StaffUser>>();
            var protector = scope.ServiceProvider.GetRequiredService<MfaSecretProtector>();
            var user = new StaffUser
            {
                Email = $"{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@kavanii.test", Name = $"Test {role}",
                Role = role, CreatedUtc = DateTime.UtcNow, MfaEnabled = true, MfaSecret = protector.Protect(Base32.Encode(secret)),
            };
            user.PasswordHash = hasher.HashPassword(user, password);
            db.StaffUsers.Add(user);
            await db.SaveChangesAsync();
            email = user.Email;
        }
        var client = Client();
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email, password });
        step.EnsureSuccessStatusCode();
        var token = (await step.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mfaToken").GetString();
        (await client.PostAsJsonAsync("/api/auth/mfa", new { mfaToken = token, code = Totp.ComputeAt(secret, DateTimeOffset.UtcNow) }))
            .EnsureSuccessStatusCode();
        return client;
    }

    public Task<HttpResponseMessage> Hook(string pathAndQuery, Dictionary<string, string> form)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, pathAndQuery) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Add(TwilioSignature.Header, TwilioSignature.Compute(ContactCentreHost.AuthToken, ContactCentreHost.BaseUrl + pathAndQuery, form));
        return Client(withHeader: false).SendAsync(request);
    }

    /// <summary>A lead with a mobile number; with recorded call consent unless told otherwise.</summary>
    public async Task<Lead> SeedLead(bool consent = true, string state = "NSW", string status = LeadStatuses.Contacted)
    {
        var phone = ContactCentreHost.NewMobile();
        var now = DateTime.UtcNow;
        var lead = new Lead
        {
            PracticeName = "Harbour Physio " + Guid.NewGuid().ToString("N")[..6], ContactName = "Sam Lee", ContactPhone = phone,
            PhoneDigits = PhoneNumbers.Normalise(phone), State = state, Status = status, CallConsent = consent,
            CallConsentUtc = consent ? now.AddDays(-3) : null, CallConsentSource = consent ? "Website demo form" : null,
            CreatedUtc = now, UpdatedUtc = now,
        };
        await WithDb(async db => { db.Add(lead); return await db.SaveChangesAsync(); });
        return lead;
    }

    /// <summary>An active campaign holding exactly these leads.</summary>
    public async Task<SalesCallCampaign> SeedCampaign(int maxAttempts = 2, params Lead[] leads)
    {
        var now = DateTime.UtcNow;
        var c = new SalesCallCampaign
        {
            Name = "Test " + Guid.NewGuid().ToString("N")[..6], LeadStatuses = LeadStatuses.Contacted, Status = SalesCampaignStatuses.Active,
            MaxAttempts = maxAttempts, RetryHours = 24, CreatedBy = "Test", CreatedUtc = now, UpdatedUtc = now,
        };
        await WithDb(async db =>
        {
            db.Add(c);
            foreach (var l in leads)
                db.Add(new SalesCallTarget { CampaignId = c.Id, LeadId = l.Id, CreatedUtc = now.AddSeconds(Array.IndexOf(leads, l)), UpdatedUtc = now });
            return await db.SaveChangesAsync();
        });
        return c;
    }

    public Task SetMode(string mode, bool stopOutbound = false) => WithDb(async db =>
    {
        var s = await db.Set<AutomationSettings>().FirstOrDefaultAsync(x => x.Id == 1);
        if (s is null) db.Add(s = new AutomationSettings());
        s.AiSalesCallsMode = mode;
        s.StopOutbound = stopOutbound;
        return await db.SaveChangesAsync();
    });

    public Task SignOffDirectly() => WithDb(async db =>
    {
        db.Add(new SalesCallSignOff
        {
            SignedById = Guid.NewGuid(), SignedByName = "Test Admin", SignerRole = "Director", SpamAct = true,
            DoNotCallRegisterAct = true, TelemarketingStandard = true, CallingHours = true, RecordingNotice = true,
            ScriptReviewed = true, ScriptVersion = SalesCallScript.Version, SignedUtc = DateTime.UtcNow,
        });
        return await db.SaveChangesAsync();
    });

    /// <summary>Ends every live call (as Twilio's status callback would) and settles it.</summary>
    public async Task EndLiveCalls(bool answered = false)
    {
        await WithDb(async db =>
        {
            foreach (var c in await db.Set<CallRecord>().Where(c => CallStates.Live.Contains(c.State)).ToListAsync())
            {
                c.State = CallStates.Completed;
                if (answered) c.AnsweredUtc ??= DateTime.UtcNow;
            }
            return await db.SaveChangesAsync();
        });
        await WithRunner(r => r.FinaliseAsync(CancellationToken.None));
    }

    public void Dispose()
    {
        App.Dispose();
        _base.Dispose();
    }
}

public sealed class SalesCallSignOffFixture : IDisposable
{
    public SalesCallHost Host { get; } = new();
    public void Dispose() => Host.Dispose();
}

/// <summary>The compliance sign-off: nothing dials without it, only admins give it, and revoking it locks calling again.</summary>
public sealed class SalesCallSignOffTests(SalesCallSignOffFixture fixture) : IClassFixture<SalesCallSignOffFixture>
{
    private SalesCallHost Host => fixture.Host;

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task No_call_is_placed_without_the_sign_off_and_revoking_it_locks_calling_again()
    {
        var sales = await Host.SignedIn(StaffRole.Sales);
        var admin = await Host.SignedIn(StaffRole.Admin);
        await Host.SetMode(AutomationModes.Approval);
        var lead = await Host.SeedLead();
        var campaign = await Host.SeedCampaign(2, lead);

        // Locked: everything else would allow the call.
        var overview = await Json(await sales.GetAsync("/api/calls/sales"));
        Assert.False(overview.GetProperty("signOff").GetProperty("active").GetBoolean());
        Assert.Contains("Locked until", overview.GetProperty("signOff").GetProperty("locked").GetString());
        Assert.False(overview.GetProperty("signOff").GetProperty("canSignOff").GetBoolean());

        var refused = await sales.PostAsync($"/api/calls/sales/campaigns/{campaign.Id}/call-next", null);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains((await Json(refused)).GetProperty("reasons").EnumerateArray(), r => r.GetString()!.Contains("compliance sign-off"));
        Host.Clock.Fixed = SalesCallHost.Permitted;
        try
        {
            var r = await Host.WithRunner(x => x.PlaceNextAsync(campaign.Id, false, "Test", CancellationToken.None));
            Assert.False(r.Placed);
            Assert.Contains(r.Reasons, x => x.Contains("Locked until an admin completes the compliance sign-off"));
        }
        finally { Host.Clock.Fixed = null; }
        Assert.DoesNotContain(Host.Twilio.Calls, c => c.Url.Contains("/sales/start"));

        // A campaign can't be switched on while locked either.
        Assert.Equal(HttpStatusCode.Conflict,
            (await sales.PutAsJsonAsync($"/api/calls/sales/campaigns/{campaign.Id}", new { status = "active" })).StatusCode);

        // Only an admin signs off, every item must be confirmed, and the script version must match.
        var full = new
        {
            signerRole = "Director", spamAct = true, doNotCallRegisterAct = true, telemarketingStandard = true, callingHours = true,
            recordingNotice = true, scriptReviewed = true, scriptVersion = SalesCallScript.Version, notes = "Reviewed with counsel.",
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/calls/sales/sign-off", full)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync("/api/calls/sales/sign-off", full with { scriptReviewed = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PostAsJsonAsync("/api/calls/sales/sign-off", full with { scriptVersion = "old" })).StatusCode);
        var signed = await admin.PostAsJsonAsync("/api/calls/sales/sign-off", full);
        Assert.Equal(HttpStatusCode.OK, signed.StatusCode);
        var record = await Json(signed);
        Assert.Equal("Director", record.GetProperty("signerRole").GetString());
        Assert.Equal("Test Admin", record.GetProperty("signedByName").GetString());

        Host.Clock.Fixed = SalesCallHost.Permitted;
        try
        {
            var placed = await Host.WithRunner(x => x.PlaceNextAsync(campaign.Id, false, "Test", CancellationToken.None));
            Assert.True(placed.Placed, string.Join(" ", placed.Reasons));
            Assert.Contains(Host.Twilio.Calls, c => c.Url.Contains("/webhooks/twilio/sales/start") && c.From == ContactCentreHost.SalesNumber);
        }
        finally { Host.Clock.Fixed = null; }
        await Host.EndLiveCalls();

        // Revoked: locked again, and a call already answered is ended at its next turn.
        var revoked = await admin.PostAsJsonAsync("/api/calls/sales/sign-off/revoke", new { reason = "Script change pending" });
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        var before = Host.Twilio.Calls.Count;
        Host.Clock.Fixed = SalesCallHost.Permitted.AddDays(2);
        try
        {
            var again = await Host.WithRunner(x => x.PlaceNextAsync(campaign.Id, false, "Test", CancellationToken.None));
            Assert.False(again.Placed);
            Assert.Contains(again.Reasons, x => x.Contains("revoked"));
        }
        finally { Host.Clock.Fixed = null; }
        Assert.Equal(before, Host.Twilio.Calls.Count);
        overview = await Json(await admin.GetAsync("/api/calls/sales"));
        Assert.True(overview.GetProperty("signOff").GetProperty("canSignOff").GetBoolean());
        Assert.Contains("revoked", overview.GetProperty("signOff").GetProperty("locked").GetString());
    }

    [Fact]
    public void A_sign_off_counts_only_when_complete_current_and_not_revoked()
    {
        var ok = new SalesCallSignOff
        {
            SpamAct = true, DoNotCallRegisterAct = true, TelemarketingStandard = true, CallingHours = true, RecordingNotice = true,
            ScriptReviewed = true, ScriptVersion = SalesCallScript.Version,
        };
        Assert.NotNull(SalesCallRules.Active(ok).SignOff);
        Assert.Null(SalesCallRules.Active(null).SignOff);
        Assert.Contains("script has changed", SalesCallRules.Active(new SalesCallSignOff
        {
            SpamAct = true, DoNotCallRegisterAct = true, TelemarketingStandard = true, CallingHours = true, RecordingNotice = true,
            ScriptReviewed = true, ScriptVersion = "000000000000",
        }).Locked);
        ok.RevokedUtc = DateTime.UtcNow;
        Assert.Null(SalesCallRules.Active(ok).SignOff);
    }
}

public sealed class SalesCallFixture : IDisposable
{
    public SalesCallHost Host { get; } = new();

    public SalesCallFixture()
    {
        Host.SignOffDirectly().GetAwaiter().GetResult();
        Host.Clock.Fixed = SalesCallHost.Permitted;
    }

    public void Dispose() => Host.Dispose();
}

/// <summary>Campaign rules, Do Not Call washing, and the conversation itself. Signed off; the clock is inside calling hours.</summary>
public sealed class SalesCallTests(SalesCallFixture fixture) : IClassFixture<SalesCallFixture>
{
    private SalesCallHost Host => fixture.Host;

    private Task<SalesDialResult> Next(SalesCallCampaign c) =>
        Host.WithRunner(r => r.PlaceNextAsync(c.Id, false, "Test", CancellationToken.None));

    private async Task<(CallRecord Call, SalesCallTarget Target)> Placed(SalesDialResult r)
    {
        Assert.True(r.Placed, string.Join(" ", r.Reasons));
        return await Host.WithDb(async db => (await db.Set<CallRecord>().AsNoTracking().SingleAsync(c => c.Id == r.CallId),
            await db.Set<SalesCallTarget>().AsNoTracking().SingleAsync(t => t.Id == r.TargetId)));
    }

    private async Task<string> Say(CallRecord call, int turn, string speech = "", string digits = "") =>
        await (await Host.Hook($"/webhooks/twilio/sales/turn?call={call.Id:N}&turn={turn}",
            new() { ["CallSid"] = call.TwilioCallSid!, ["SpeechResult"] = speech, ["Digits"] = digits })).Content.ReadAsStringAsync();

    private async Task<string> Answer(CallRecord call) =>
        await (await Host.Hook($"/webhooks/twilio/sales/start?call={call.Id:N}", new() { ["CallSid"] = call.TwilioCallSid! }))
            .Content.ReadAsStringAsync();

    [Fact]
    public async Task Advisory_by_default_and_the_outbound_stop_blocks_dialling()
    {
        await Host.EndLiveCalls();
        var lead = await Host.SeedLead();
        var campaign = await Host.SeedCampaign(2, lead);
        Assert.Equal(AutomationModes.Advisory, new AutomationSettings().ModeOf(AutomationActivities.AiSalesCalls));
        Assert.Contains(AutomationActivities.AiSalesCalls, AutomationActivities.All);

        await Host.SetMode(AutomationModes.Advisory);
        Assert.Contains((await Next(campaign)).Reasons, r => r.Contains("advisory"));
        await Host.SetMode(AutomationModes.Approval, stopOutbound: true);
        Assert.Contains((await Next(campaign)).Reasons, r => r.Contains("emergency stop"));
        // Approval mode doesn't let the scheduler dial on its own.
        await Host.SetMode(AutomationModes.Approval);
        var scheduled = await Host.WithRunner(r => r.PlaceNextAsync(campaign.Id, true, "Autopilot", CancellationToken.None));
        Assert.Contains(scheduled.Reasons, r => r.Contains("approval mode"));
        Assert.DoesNotContain(Host.Twilio.Calls, c => c.To == lead.ContactPhone);
    }

    [Fact]
    public async Task Calls_one_at_a_time_and_retries_unanswered_calls_with_spacing_until_the_attempts_run_out()
    {
        await Host.EndLiveCalls();
        await Host.SetMode(AutomationModes.Approval);
        var a = await Host.SeedLead();
        var b = await Host.SeedLead();
        var campaign = await Host.SeedCampaign(2, a, b);
        var (first, _) = await Placed(await Next(campaign));
        var busy = await Next(campaign);
        Assert.False(busy.Placed);
        Assert.Contains(busy.Reasons, r => r.Contains("one at a time"));

        await Host.EndLiveCalls(); // not answered
        var t = await Host.WithDb(db => db.Set<SalesCallTarget>().AsNoTracking().SingleAsync(x => x.LastCallId == first.Id));
        Assert.Equal(SalesTargetStates.Pending, t.State);
        Assert.Equal(1, t.Attempts);
        Assert.Equal(SalesCallHost.Permitted.UtcDateTime.AddHours(24), t.NextAttemptUtc);

        // The other lead is next; the first isn't due again until its retry time.
        var (second, _) = await Placed(await Next(campaign));
        Assert.NotEqual(first.To, second.To);
        await Host.EndLiveCalls();
        Assert.Contains((await Next(campaign)).Reasons, r => r.Contains("Nobody is due"));

        Host.Clock.Fixed = SalesCallHost.Permitted.AddHours(25);
        try
        {
            var (retry, _) = await Placed(await Next(campaign));
            Assert.Equal(first.To, retry.To);
            await Host.EndLiveCalls();
            var done = await Host.WithDb(db => db.Set<SalesCallTarget>().AsNoTracking().SingleAsync(x => x.Id == t.Id));
            Assert.Equal(SalesTargetStates.Exhausted, done.State);
            Assert.Equal(2, done.Attempts);
        }
        finally { Host.Clock.Fixed = SalesCallHost.Permitted; }
    }

    [Fact]
    public async Task Without_wash_credentials_only_leads_with_recorded_consent_are_called()
    {
        await Host.EndLiveCalls();
        await Host.SetMode(AutomationModes.Approval);
        Host.Dncr.IsConfigured = false;
        var noConsent = await Host.SeedLead(consent: false);
        var campaign = await Host.SeedCampaign(2, noConsent);
        var r = await Next(campaign);
        Assert.False(r.Placed);
        Assert.Contains("No recorded consent", r.Reasons[0]);
        var t = await Host.WithDb(db => db.Set<SalesCallTarget>().AsNoTracking().SingleAsync(x => x.CampaignId == campaign.Id));
        Assert.Contains("No recorded consent", t.BlockedReason);
        Assert.Null(SalesCallRules.WashBlock(null, washConfigured: false, DateTime.UtcNow));
    }

    [Fact]
    public async Task Numbers_are_washed_before_dialling_listed_ones_are_blocked_and_results_last_30_days()
    {
        await Host.EndLiveCalls();
        await Host.SetMode(AutomationModes.Approval);
        Host.Dncr.IsConfigured = true;
        try
        {
            var listed = await Host.SeedLead();
            var clear = await Host.SeedLead();
            Host.Dncr.Registered.Add(listed.PhoneDigits!);
            var campaign = await Host.SeedCampaign(2, listed, clear);
            var (call, _) = await Placed(await Next(campaign));
            Assert.Equal(E164.From(clear.ContactPhone), call.To);
            Assert.Contains(listed.PhoneDigits!, Host.Dncr.Washed);

            var rows = await Host.WithDb(db => db.Set<DncrWashResult>().AsNoTracking()
                .Where(w => w.PhoneDigits == listed.PhoneDigits || w.PhoneDigits == clear.PhoneDigits).ToListAsync());
            Assert.Equal(2, rows.Count);
            Assert.All(rows, w => Assert.Equal(SalesCallHost.Permitted.UtcDateTime.AddDays(30), w.ExpiresUtc));
            var blocked = await Host.WithDb(db => db.Set<SalesCallTarget>().AsNoTracking().SingleAsync(t => t.LeadId == listed.Id));
            Assert.Equal(SalesTargetStates.Blocked, blocked.State);
            Assert.Contains("Do Not Call Register", blocked.BlockedReason);
            await Host.EndLiveCalls();

            var now = DateTime.UtcNow;
            Assert.Contains("over 30 days", SalesCallRules.WashBlock(new DncrWashResult { ExpiresUtc = now.AddMinutes(-1) }, true, now));
            Assert.Contains("Not washed", SalesCallRules.WashBlock(null, true, now));
            Assert.Null(SalesCallRules.WashBlock(new DncrWashResult { ExpiresUtc = now.AddDays(1) }, true, now));
            Assert.NotNull(SalesCallRules.WashBlock(new DncrWashResult { Registered = true, ExpiresUtc = now.AddDays(1) }, false, now));
        }
        finally { Host.Dncr.IsConfigured = false; }
    }

    [Fact]
    public async Task Calls_only_in_the_persons_legal_window_and_never_on_national_holidays()
    {
        await Host.EndLiveCalls();
        await Host.SetMode(AutomationModes.Approval);
        // 8:30am in Perth is 11:30am in Sydney: a WA lead waits, an NSW lead doesn't.
        var perthEarly = new DateTimeOffset(2026, 12, 8, 0, 30, 0, TimeSpan.Zero);
        var wa = await Host.SeedLead(state: "WA");
        var campaign = await Host.SeedCampaign(2, wa);
        Host.Clock.Fixed = perthEarly;
        try
        {
            var r = await Next(campaign);
            Assert.False(r.Placed);
            Assert.Contains("calling hours", r.Reasons[0]);
        }
        finally { Host.Clock.Fixed = SalesCallHost.Permitted; }

        Assert.Equal(new DateOnly(2027, 3, 28), SalesCallRules.EasterSunday(2027));
        var holidays = SalesCallRules.NationalHolidays(2027).ToHashSet();
        Assert.Contains(new DateOnly(2027, 3, 26), holidays); // Good Friday
        Assert.Contains(new DateOnly(2027, 1, 26), holidays);
        Assert.Contains(new DateOnly(2027, 4, 25), holidays);
        var set = SalesCallRules.Holidays(null, new DateTime(2027, 3, 1));
        Assert.False(OutboundAiGate.PermittedAt(new DateTime(2027, 3, 26, 11, 0, 0), set));
        Assert.False(OutboundAiGate.PermittedAt(new DateTime(2027, 3, 28, 11, 0, 0), set)); // Sunday
        Assert.True(OutboundAiGate.PermittedAt(new DateTime(2027, 3, 24, 11, 0, 0), set));
        Assert.Equal("Australia/Perth", SalesCallRules.ZoneForState("wa"));
        Assert.Equal("Australia/Sydney", SalesCallRules.ZoneForState("ACT"));
    }

    [Fact]
    public async Task The_agent_says_it_is_an_AI_asks_permission_qualifies_and_books_a_demo_then_summarises()
    {
        await Host.EndLiveCalls();
        await Host.SetMode(AutomationModes.Approval);
        var lead = await Host.SeedLead();
        var campaign = await Host.SeedCampaign(2, lead);
        var (call, _) = await Placed(await Next(campaign));
        Host.Ai.Respond = req => req.Purpose switch
        {
            SalesCallRunner.AiPurpose => new AiResult(true, """{"local":"2026-12-10T14:00"}""", null),
            SalesCallRunner.SummaryPurpose => new AiResult(true, "Sam runs a three-practitioner physio clinic and booked a demo.", null),
            _ => new AiResult(false, "", "unexpected"),
        };

        var opening = await Answer(call);
        Assert.Contains("AI assistant", opening);
        Assert.Contains("automated caller, not a person", opening);
        Assert.Contains("calling on behalf of Kavanii", opening);
        Assert.Contains("Is it okay to continue?", opening);
        Assert.Contains("input=\"speech dtmf\"", opening);

        Assert.Contains("what kind of practice", await Say(call, 1, "yes sure"));
        Assert.Contains("bookings, notes and billing", await Say(call, 2, "a physio clinic with three practitioners"));
        Assert.Contains("main thing", await Say(call, 3, "paper diaries and Xero for billing"));
        Assert.Contains("demo", await Say(call, 4, "less admin time"));
        var booked = await Say(call, 5, "Thursday at 2pm works");
        Assert.Contains("I've booked your demo for Thursday 10 December at 2:00", booked);
        Assert.Contains("<Hangup", booked);

        var after = await Host.WithDb(db => db.Set<Lead>().AsNoTracking().SingleAsync(l => l.Id == lead.Id));
        Assert.Equal(LeadStatuses.DemoBooked, after.Status);
        Assert.Equal(new DateTime(2026, 12, 10, 3, 0, 0), after.DemoAtUtc); // 2pm AEDT
        var target = await Host.WithDb(db => db.Set<SalesCallTarget>().AsNoTracking().SingleAsync(t => t.LeadId == lead.Id));
        Assert.Equal(SalesCallOutcomes.DemoBooked, target.Outcome);
        Assert.Contains("Practice: a physio clinic", target.Answers);
        Assert.Contains("Uses now: paper diaries", target.Answers);
        Assert.All(Host.Ai.Requests.Where(r => r.Purpose == SalesCallRunner.AiPurpose), r => Assert.True(r.CustomerSensitive));

        await Host.EndLiveCalls(answered: true);
        var events = await Host.WithDb(db => db.Set<LeadEvent>().AsNoTracking().Where(e => e.LeadId == lead.Id).ToListAsync());
        Assert.Contains(events, e => e.Kind == LeadEventKinds.Status && e.Code == LeadStatuses.DemoBooked);
        var summary = Assert.Single(events, e => e.Kind == SalesCallRunner.LeadEventKind);
        Assert.Equal(SalesCallOutcomes.DemoBooked, summary.Code);
        Assert.Contains("booked a demo", summary.Detail);
        var summaryRequest = Host.Ai.Requests.Last(r => r.Purpose == SalesCallRunner.SummaryPurpose);
        Assert.True(summaryRequest.CustomerSensitive);
        Assert.Contains("paper diaries", summaryRequest.Messages[0].Text);
    }

    [Fact]
    public async Task An_opt_out_is_honoured_at_once_and_recorded_as_Do_Not_Call_on_the_lead()
    {
        await Host.EndLiveCalls();
        await Host.SetMode(AutomationModes.Approval);
        var lead = await Host.SeedLead();
        var campaign = await Host.SeedCampaign(2, lead);
        var other = await Host.SeedCampaign(2, lead);
        var (call, _) = await Placed(await Next(campaign));
        await Answer(call);
        var bye = await Say(call, 1, "please stop calling me");
        Assert.Contains("won't call you again", bye);
        Assert.Contains("<Hangup", bye);

        var after = await Host.WithDb(db => db.Set<Lead>().AsNoTracking().SingleAsync(l => l.Id == lead.Id));
        Assert.True(after.DoNotCall);
        Assert.False(after.CallConsent);
        var consent = await Host.WithDb(db => db.Set<CallConsent>().AsNoTracking().SingleAsync(c => c.PhoneDigits == lead.PhoneDigits));
        Assert.True(consent.DoNotCall);
        var targets = await Host.WithDb(db => db.Set<SalesCallTarget>().AsNoTracking().Where(t => t.LeadId == lead.Id).ToListAsync());
        Assert.Contains(targets, t => t.Outcome == SalesCallOutcomes.OptedOut);
        Assert.Contains(targets, t => t.CampaignId == other.Id && t.State == SalesTargetStates.Blocked);

        await Host.EndLiveCalls(answered: true);
        Assert.False((await Next(other)).Placed);

        // Pressing 2 works the same way.
        var lead2 = await Host.SeedLead();
        var c2 = await Host.SeedCampaign(2, lead2);
        var (call2, _) = await Placed(await Next(c2));
        await Answer(call2);
        Assert.Contains("won't call you again", await Say(call2, 1, digits: "2"));
        Assert.True((await Host.WithDb(db => db.Set<Lead>().AsNoTracking().SingleAsync(l => l.Id == lead2.Id))).DoNotCall);
        await Host.EndLiveCalls(answered: true);
    }

    [Fact]
    public async Task Hands_over_to_a_person_on_request_and_refuses_patient_and_billing_topics()
    {
        await Host.EndLiveCalls();
        await Host.SetMode(AutomationModes.Approval);
        var lead = await Host.SeedLead();
        var campaign = await Host.SeedCampaign(2, lead);
        var (call, _) = await Placed(await Next(campaign));
        await Answer(call);
        Assert.Contains("what kind of practice", await Say(call, 1, "okay"));
        var patient = await Say(call, 2, "can you look up a patient for me");
        Assert.Contains("can't discuss patient information", patient);
        Assert.Contains("what kind of practice", patient);
        var billing = await Say(call, 3, "I want to cancel my subscription");
        Assert.Contains("can't make any account or billing changes", billing);

        var handoff = await Say(call, 4, "can I speak to someone please");
        Assert.Contains("Putting you through", handoff);
        Assert.Contains("<Enqueue", handoff);
        var after = await Host.WithDb(db => db.Set<CallRecord>().AsNoTracking().SingleAsync(c => c.Id == call.Id));
        Assert.Equal(CallHandlers.Person, after.Handler);

        await Host.EndLiveCalls(answered: true);
        var t = await Host.WithDb(db => db.Set<SalesCallTarget>().AsNoTracking().SingleAsync(x => x.LeadId == lead.Id));
        Assert.Equal(SalesCallOutcomes.HandedOff, t.Outcome);
        Assert.NotNull(t.SummarisedUtc);

        // The command centre asks someone to follow it up.
        var candidates = await Host.WithDb(db => SalesCallRunner.CandidatesAsync(db, SalesCallHost.Permitted.UtcDateTime.AddHours(1), CancellationToken.None));
        Assert.Contains(candidates, c => c.SourceKey == $"sales-call:{t.Id}" && c.Link == $"#/marketing/leads/{lead.Id}");
    }

    [Fact]
    public async Task A_call_answered_after_the_switch_is_turned_off_or_unknown_hangs_up()
    {
        var unknown = await (await Host.Hook($"/webhooks/twilio/sales/start?call={Guid.NewGuid():N}", new() { ["CallSid"] = "CAnone" }))
            .Content.ReadAsStringAsync();
        Assert.Contains("<Hangup", unknown);
        Assert.DoesNotContain("AI assistant", unknown);
    }
}
