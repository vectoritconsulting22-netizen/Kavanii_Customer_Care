using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.ContactCentre;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Knowledge;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Stands in for Twilio's REST API: records what would have been sent.</summary>
public sealed class ContactCentreFakeTwilio : ITwilioGateway
{
    public List<(string To, string Body)> Sms { get; } = [];
    public List<(string CallSid, string Twiml)> Updates { get; } = [];
    public List<(string To, string From, string Url)> Calls { get; } = [];

    public Task<string> SendSmsAsync(string to, string body, CancellationToken ct)
    {
        lock (Sms) Sms.Add((to, body));
        return Task.FromResult("SM" + Guid.NewGuid().ToString("N"));
    }

    public Task UpdateCallAsync(string callSid, string twiml, CancellationToken ct)
    {
        lock (Updates) Updates.Add((callSid, twiml));
        return Task.CompletedTask;
    }

    public Task<string> CreateCallAsync(string to, string from, string url, string statusCallback, CancellationToken ct)
    {
        lock (Calls) Calls.Add((to, from, url));
        return Task.FromResult("CA" + Guid.NewGuid().ToString("N"));
    }
}

/// <summary>A fake AI service: answers with whatever the test sets. Nothing leaves the test.</summary>
public sealed class ContactCentreFakeAi : IAiClient
{
    public bool IsConfigured { get; set; }
    public Func<AiRequest, AiResult> Respond { get; set; } = _ => new AiResult(true, """{"answer":"","confident":false,"handover":false}""", null);
    public List<AiRequest> Requests { get; } = [];

    public Task<AiResult> CompleteAsync(AiRequest request, CancellationToken ct)
    {
        lock (Requests) Requests.Add(request);
        return Task.FromResult(IsConfigured ? Respond(request) : AiResult.NotConnected);
    }
}

/// <summary>
/// The app with Twilio settings (or none), a fake Twilio gateway and a fake AI client. Built on BackOfficeFactory's
/// settings through WithWebHostBuilder, so only this derived app is started.
/// </summary>
public sealed class ContactCentreHost : IDisposable
{
    public const string AuthToken = "test-only-twilio-auth-token";
    public const string BaseUrl = "https://backoffice.kavanii.test";
    public const string SupportNumber = "+61290000000";
    public const string SalesNumber = "+61290000001";

    private readonly BackOfficeFactory _base = new();
    public WebApplicationFactory<Program> App { get; }
    public ContactCentreFakeTwilio Twilio { get; } = new();
    public ContactCentreFakeAi Ai { get; } = new();

    public ContactCentreHost(bool configured = true, bool open = true, bool aiFirst = false, bool aiConfigured = false,
        bool transcribe = false)
    {
        if (configured)
        {
            _base.Settings["Twilio:AccountSid"] = "ACtest00000000000000000000000000";
            _base.Settings["Twilio:AuthToken"] = AuthToken;
            _base.Settings["Twilio:ApiKeySid"] = "SKtest00000000000000000000000000";
            _base.Settings["Twilio:ApiKeySecret"] = "test-only-twilio-api-key-secret";
            _base.Settings["Twilio:TwimlAppSid"] = "APtest00000000000000000000000000";
            _base.Settings["Twilio:SupportNumber"] = SupportNumber;
            _base.Settings["Twilio:SalesNumber"] = SalesNumber;
            _base.Settings["Twilio:PublicBaseUrl"] = BaseUrl;
            _base.Settings["Twilio:Transcribe"] = transcribe ? "true" : "false";
        }
        if (!open)
        {
            // Open only on a day three days from now: never today.
            var day = DateTime.UtcNow.AddDays(3).DayOfWeek.ToString()[..3];
            _base.Settings["ContactCentre:Hours"] = $"{day} 00:00-24:00 UTC";
        }
        _base.Settings["ContactCentre:AiFirst"] = aiFirst ? "true" : "false";
        Ai.IsConfigured = aiConfigured;
        App = _base.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<ITwilioGateway>(Twilio);
            s.AddSingleton<IAiClient>(Ai);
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

    public async Task<(HttpClient Client, Guid Id)> SignedIn(StaffRole role)
    {
        Guid id;
        string email;
        const string password = "correct-horse-battery-1";
        var secret = Totp.NewSecret();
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
            id = user.Id;
            email = user.Email;
        }
        var client = Client();
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email, password });
        step.EnsureSuccessStatusCode();
        var token = (await step.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mfaToken").GetString();
        (await client.PostAsJsonAsync("/api/auth/mfa", new { mfaToken = token, code = Totp.ComputeAt(secret, DateTimeOffset.UtcNow) }))
            .EnsureSuccessStatusCode();
        return (client, id);
    }

    /// <summary>A webhook from "Twilio", signed with the test auth token (or not, or wrongly).</summary>
    public Task<HttpResponseMessage> Hook(string pathAndQuery, Dictionary<string, string> form, string? signature = null,
        bool sign = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, pathAndQuery) { Content = new FormUrlEncodedContent(form) };
        if (sign) request.Headers.Add(TwilioSignature.Header, signature ?? TwilioSignature.Compute(AuthToken, BaseUrl + pathAndQuery, form));
        return Client(withHeader: false).SendAsync(request);
    }

    public static string NewMobile() => "+614" + Random.Shared.Next(10_000_000, 99_999_999);

    /// <summary>A customer with a business contact on <paramref name="phone"/>.</summary>
    public async Task<BillingAccount> SeedCustomer(string phone, string? ownerEmail = null)
    {
        var now = DateTime.UtcNow;
        var account = new BillingAccount
        {
            PracticeId = Guid.NewGuid(), PracticeName = "City Physio " + Guid.NewGuid().ToString("N")[..6],
            Status = BillingStatuses.Active, PlanCode = "KAV102", Places = 5, CreatedUtc = now, UpdatedUtc = now,
        };
        await WithDb(async db =>
        {
            db.BillingAccounts.Add(account);
            db.Add(new CustomerContact
            {
                AccountId = account.Id, Name = "Ada Lovelace", Phone = phone, PhoneDigits = PhoneNumbers.Normalise(phone),
                Email = ownerEmail, Role = ContactRoles.Owner, IsPrimary = true, CreatedUtc = now, UpdatedUtc = now,
            });
            return await db.SaveChangesAsync();
        });
        return account;
    }

    public static Dictionary<string, string> Inbound(string callSid, string from, string to = SupportNumber) => new()
    {
        ["CallSid"] = callSid, ["From"] = from, ["To"] = to, ["CallStatus"] = "ringing", ["AccountSid"] = "ACtest",
    };

    public Task<CallRecord> Call(string sid) =>
        WithDb(db => db.Set<CallRecord>().AsNoTracking().SingleAsync(c => c.TwilioCallSid == sid));

    public void Dispose()
    {
        App.Dispose();
        _base.Dispose();
    }
}

public sealed class ContactCentreConfiguredFixture : IDisposable
{
    public ContactCentreHost Host { get; } = new(configured: true, open: true, transcribe: true, aiConfigured: true);
    public void Dispose() => Host.Dispose();
}

/// <summary>Twilio connected, within hours: signatures, routing, screen pop, tickets and SMS, verification, roles.</summary>
public sealed class ContactCentreTests(ContactCentreConfiguredFixture fixture) : IClassFixture<ContactCentreConfiguredFixture>
{
    private ContactCentreHost Host => fixture.Host;

    private static string Sid() => "CA" + Guid.NewGuid().ToString("N");

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public void Signature_matches_Twilio_algorithm_and_ignores_parameter_order()
    {
        var form = new Dictionary<string, string> { ["To"] = "+61290000000", ["CallSid"] = "CA1", ["From"] = "+61412345678" };
        var a = TwilioSignature.Compute("secret", "https://x.test/webhooks/twilio/voice", form);
        var b = TwilioSignature.Compute("secret", "https://x.test/webhooks/twilio/voice", form.Reverse());
        Assert.Equal(a, b);

        // URL then each name+value, sorted by name, HMAC-SHA1 with the auth token, Base64.
        var data = "https://x.test/webhooks/twilio/voiceCallSidCA1From+61412345678To+61290000000";
        using var hmac = new System.Security.Cryptography.HMACSHA1(Encoding.UTF8.GetBytes("secret"));
        Assert.Equal(Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(data))), a);
        Assert.True(TwilioSignature.IsValid("secret", "https://x.test/webhooks/twilio/voice", form, a));
        Assert.False(TwilioSignature.IsValid("other", "https://x.test/webhooks/twilio/voice", form, a));
    }

    [Fact]
    public async Task Webhooks_accept_a_valid_signature_and_refuse_invalid_or_missing_ones()
    {
        var from = ContactCentreHost.NewMobile();
        var ok = await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(Sid(), from));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("<Response>", await ok.Content.ReadAsStringAsync());

        var sid = Sid();
        var bad = await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid, from), signature: "bm90IHJpZ2h0");
        Assert.Equal(HttpStatusCode.Forbidden, bad.StatusCode);
        var missing = await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid, from), sign: false);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);

        // A signature for other parameters (tampered body) fails too.
        var tampered = ContactCentreHost.Inbound(sid, from);
        var sig = TwilioSignature.Compute(ContactCentreHost.AuthToken, ContactCentreHost.BaseUrl + "/webhooks/twilio/voice", tampered);
        tampered["From"] = "+61400000000";
        Assert.Equal(HttpStatusCode.Forbidden, (await Host.Hook("/webhooks/twilio/voice", tampered, signature: sig)).StatusCode);
        Assert.False(await Host.WithDb(db => db.Set<CallRecord>().AnyAsync(c => c.TwilioCallSid == sid)));
    }

    [Fact]
    public async Task Inbound_call_in_hours_is_matched_by_number_and_queued_for_support()
    {
        var from = ContactCentreHost.NewMobile();
        var account = await Host.SeedCustomer("0" + from[3..]);
        var sid = Sid();
        var r = await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid, from));
        var xml = await r.Content.ReadAsStringAsync();
        Assert.Contains(">support</Enqueue>", xml);
        Assert.DoesNotContain("<Record", xml);
        Assert.Equal("application/xml", r.Content.Headers.ContentType?.MediaType);

        var call = await Host.Call(sid);
        Assert.Equal(CallStates.Queued, call.State);
        Assert.Equal(account.Id, call.AccountId);
        Assert.Equal(from, call.From);
        Assert.False(call.Verified);

        // The same webhook again (Twilio retry) doesn't make a second call.
        await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid, from));
        Assert.Equal(1, await Host.WithDb(db => db.Set<CallRecord>().CountAsync(c => c.TwilioCallSid == sid)));

        // A call to the sales number goes to the sales queue.
        var salesSid = Sid();
        var sales = await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(salesSid, from, ContactCentreHost.SalesNumber));
        Assert.Contains(">sales</Enqueue>", await sales.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Agent_answer_puts_the_call_on_the_timeline_and_hangup_before_answer_is_missed()
    {
        var from = ContactCentreHost.NewMobile();
        var account = await Host.SeedCustomer("0" + from[3..]);
        var (_, staffId) = await Host.SignedIn(StaffRole.Support);

        var sid = Sid();
        await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid, from));
        var client = await Host.Hook("/webhooks/twilio/client", new()
        {
            ["CallSid"] = Sid(), ["From"] = "client:" + TwilioAccessToken.Identity(staffId), ["To"] = "queue:support",
        });
        var clientXml = await client.Content.ReadAsStringAsync();
        Assert.Contains("<Queue", clientXml);
        Assert.Contains($"staff={staffId:N}", clientXml);

        await Host.Hook($"/webhooks/twilio/queue/answered?staff={staffId:N}", new() { ["CallSid"] = sid, ["DequeingCallSid"] = Sid() });
        var call = await Host.Call(sid);
        Assert.Equal(CallStates.InProgress, call.State);
        Assert.Equal(staffId, call.StaffId);

        var missedSid = Sid();
        await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(missedSid, from));
        var missedCall = await Host.Call(missedSid);
        await Host.Hook($"/webhooks/twilio/queue/done?call={missedCall.Id:N}", new() { ["CallSid"] = missedSid, ["QueueResult"] = "hangup" });
        Assert.Equal(CallStates.Missed, (await Host.Call(missedSid)).State);

        var target = $"{OrgNumbers.Format((await Host.WithDb(db => db.BillingAccounts.SingleAsync(a => a.Id == account.Id))).OrgNumber)} ({account.Id})";
        var actions = await Host.WithDb(db => db.AuditEvents.Where(e => e.Target == target).Select(e => e.Action).ToListAsync());
        Assert.Contains(CallAuditActions.Answered, actions);
        Assert.Contains(CallAuditActions.Missed, actions);
    }

    [Fact]
    public async Task Screen_pop_says_matched_by_number_not_verified()
    {
        var from = ContactCentreHost.NewMobile();
        var account = await Host.SeedCustomer("0" + from[3..]);
        var sid = Sid();
        await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid, from));
        var call = await Host.Call(sid);
        var (staff, _) = await Host.SignedIn(StaffRole.Support);

        var pop = await staff.GetAsync($"/api/calls/{call.Id}/pop");
        Assert.Equal(HttpStatusCode.OK, pop.StatusCode);
        var body = await Json(pop);
        Assert.Contains("not verified", body.GetProperty("matchNote").GetString());
        var match = body.GetProperty("matches")[0];
        Assert.Equal(account.Id, match.GetProperty("accountId").GetGuid());
        Assert.Equal("matched by number, not verified", match.GetProperty("matchLabel").GetString());
        Assert.False(match.GetProperty("verified").GetBoolean());
        Assert.StartsWith("ORG-", match.GetProperty("orgNumberText").GetString());

        // The live list shows it waiting, with the same label.
        var live = await Json(await staff.GetAsync("/api/calls/live"));
        var row = live.GetProperty("incoming").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == call.Id);
        Assert.Equal("matched by number, not verified", row.GetProperty("matchLabel").GetString());
        Assert.True(live.GetProperty("queues").EnumerateArray().First(q => q.GetProperty("name").GetString() == "support")
            .GetProperty("waiting").GetInt32() >= 1);
    }

    [Fact]
    public async Task Verify_caller_needs_the_name_and_the_emailed_code_then_marks_the_call_verified()
    {
        var from = ContactCentreHost.NewMobile();
        var ownerEmail = $"owner-{Guid.NewGuid():N}@example.test";
        var account = await Host.SeedCustomer("0" + from[3..], ownerEmail);
        var sid = Sid();
        await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid, from));
        var call = await Host.Call(sid);
        var (staff, _) = await Host.SignedIn(StaffRole.Support);
        var url = $"/api/calls/{call.Id}/verify";

        Assert.Equal(HttpStatusCode.Conflict, (await staff.PostAsJsonAsync($"{url}/send-code", new { accountId = account.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.PostAsJsonAsync(url, new { accountId = account.Id, nameOnAccount = true })).StatusCode);
        var sent = await staff.PostAsJsonAsync($"{url}/send-code", new { accountId = account.Id });
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.DoesNotContain(ownerEmail, await sent.Content.ReadAsStringAsync());

        var emails = Host.App.Services.GetRequiredService<LoggingEmailSender>();
        var code = System.Text.RegularExpressions.Regex.Match(emails.Sent.Last(e => e.To == ownerEmail).Text, @"to us: (\d{6})").Groups[1].Value;
        Assert.Equal(HttpStatusCode.BadRequest,
            (await staff.PostAsJsonAsync($"{url}/code", new { accountId = account.Id, code = code == "000000" ? "111111" : "000000" })).StatusCode);
        var ok = await staff.PostAsJsonAsync($"{url}/code", new { accountId = account.Id, code });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.True((await Json(ok)).GetProperty("verified").GetBoolean());

        var after = await Host.Call(sid);
        Assert.True(after.Verified);
        var pop = await Json(await staff.GetAsync($"/api/calls/{call.Id}/pop"));
        Assert.True(pop.GetProperty("matches")[0].GetProperty("verified").GetBoolean());
        // The code is never stored or logged in clear.
        Assert.False(await Host.WithDb(db => db.AuditEvents.AnyAsync(e => e.Detail != null && e.Detail.Contains(code))));
    }

    [Fact]
    public async Task Ticket_from_a_call_is_a_phone_ticket_assigned_and_the_reference_is_texted_when_connected()
    {
        var from = ContactCentreHost.NewMobile();
        var account = await Host.SeedCustomer("0" + from[3..]);
        var sid = Sid();
        await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid, from));
        var call = await Host.Call(sid);
        var (staff, _) = await Host.SignedIn(StaffRole.Support);

        var r = await staff.PostAsJsonAsync($"/api/calls/{call.Id}/ticket",
            new { module = "Appointments", summary = "Can't see tomorrow's bookings\nAfter the update." });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var body = await Json(r);
        var reference = body.GetProperty("reference").GetString()!;
        Assert.Equal("sent", body.GetProperty("smsState").GetString());

        var ticket = await Host.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(t => t.Reference == reference));
        Assert.Equal(TicketSources.Phone, ticket.Source);
        Assert.Equal("chat", TicketSources.ForKavanii(ticket.Source));
        Assert.Equal(account.PracticeId, ticket.PracticeId);
        Assert.Equal("Appointments", ticket.Module);
        var history = await Host.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == SupportAuditActions.AutoAssign && e.Target!.Contains(ticket.Id.ToString())));
        Assert.True(history);

        Assert.Contains(Host.Twilio.Sms, s => s.To == from && s.Body.Contains(reference));
        var sms = await Host.WithDb(db => db.Set<CallSms>().AsNoTracking().SingleAsync(s => s.CallId == call.Id));
        Assert.Equal("sent", sms.State);
        Assert.Equal(ticket.Id, (await Host.Call(sid)).TicketId);
        Assert.True(await Host.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == CallAuditActions.Ticket && e.Target!.Contains(account.Id.ToString()))));

        Assert.Equal(HttpStatusCode.Conflict,
            (await staff.PostAsJsonAsync($"/api/calls/{call.Id}/ticket", new { summary = "Again" })).StatusCode);
    }

    [Fact]
    public async Task Transcript_gets_an_AI_call_summary_saved_on_the_call_and_the_ticket()
    {
        var from = ContactCentreHost.NewMobile();
        await Host.SeedCustomer("0" + from[3..]);
        var sid = Sid();
        await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid, from));
        var call = await Host.Call(sid);
        var (staff, _) = await Host.SignedIn(StaffRole.Support);
        (await staff.PostAsJsonAsync($"/api/calls/{call.Id}/ticket", new { summary = "SMS reminders" })).EnsureSuccessStatusCode();

        Host.Ai.Respond = req => req.Purpose == "call-summary"
            ? new AiResult(true, "- Caller's SMS reminders stopped.\n- Follow up tomorrow.", null)
            : new AiResult(false, "", "unexpected");
        await Host.Hook($"/webhooks/twilio/transcription?call={call.Id:N}", new()
        {
            ["CallSid"] = sid, ["TranscriptionText"] = "Hi our SMS reminders stopped yesterday", ["TranscriptionStatus"] = "completed",
        });
        var after = await Host.Call(sid);
        Assert.Contains("SMS reminders stopped", after.AiSummary);
        Assert.NotNull(after.TranscriptText);
        var request = Host.Ai.Requests.Last(x => x.Purpose == "call-summary");
        Assert.True(request.CustomerSensitive);
        Assert.True(await Host.WithDb(db => db.SupportMessages.AnyAsync(m => m.TicketId == after.TicketId &&
            m.Visibility == MessageVisibility.Internal && m.Text.Contains("AI call summary"))));
    }

    [Theory]
    [InlineData(StaffRole.Billing)]
    [InlineData(StaffRole.Technical)]
    [InlineData(StaffRole.Marketing)]
    public async Task Token_is_refused_for_roles_without_calls(StaffRole role)
    {
        var (client, _) = await Host.SignedIn(role);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/calls/token")).StatusCode);
    }

    [Theory]
    [InlineData(StaffRole.Support)]
    [InlineData(StaffRole.Sales)]
    [InlineData(StaffRole.Admin)]
    [InlineData(StaffRole.PlatformOwner)]
    public async Task Token_is_a_Twilio_voice_JWT_for_the_staff_identity(StaffRole role)
    {
        var (client, id) = await Host.SignedIn(role);
        var r = await client.GetAsync("/api/calls/token");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        var parts = body.GetProperty("token").GetString()!.Split('.');
        Assert.Equal(3, parts.Length);
        static JsonElement Part(string p) => JsonDocument.Parse(Convert.FromBase64String(
            p.Replace('-', '+').Replace('_', '/').PadRight(p.Length + (4 - p.Length % 4) % 4, '='))).RootElement;
        var header = Part(parts[0]);
        Assert.Equal("twilio-fpa;v=1", header.GetProperty("cty").GetString());
        Assert.Equal("HS256", header.GetProperty("alg").GetString());
        var payload = Part(parts[1]);
        Assert.Equal("SKtest00000000000000000000000000", payload.GetProperty("iss").GetString());
        Assert.Equal("ACtest00000000000000000000000000", payload.GetProperty("sub").GetString());
        var grants = payload.GetProperty("grants");
        Assert.Equal(TwilioAccessToken.Identity(id), grants.GetProperty("identity").GetString());
        Assert.True(grants.GetProperty("voice").GetProperty("incoming").GetProperty("allow").GetBoolean());
        Assert.Equal("APtest00000000000000000000000000",
            grants.GetProperty("voice").GetProperty("outgoing").GetProperty("application_sid").GetString());

        var signature = System.Security.Cryptography.HMACSHA256.HashData(Encoding.UTF8.GetBytes("test-only-twilio-api-key-secret"),
            Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]));
        Assert.Equal(Convert.ToBase64String(signature).TrimEnd('=').Replace('+', '-').Replace('/', '_'), parts[2]);
    }

    [Fact]
    public async Task Click_to_call_links_the_record_and_dials_from_the_sales_number()
    {
        var (sales, staffId) = await Host.SignedIn(StaffRole.Sales);
        var account = await Host.SeedCustomer(ContactCentreHost.NewMobile());
        var dial = await sales.PostAsJsonAsync("/api/calls/dial",
            new { phone = "0412 000 111", relatedType = "customer", relatedId = account.Id.ToString() });
        Assert.Equal(HttpStatusCode.Created, dial.StatusCode);
        var body = await Json(dial);
        Assert.Equal("+61412000111", body.GetProperty("to").GetString());
        Assert.Equal(ContactCentreHost.SalesNumber, body.GetProperty("callerId").GetString());
        var callId = body.GetProperty("callId").GetGuid();

        var agentSid = Sid();
        var twiml = await (await Host.Hook("/webhooks/twilio/client", new()
        {
            ["CallSid"] = agentSid, ["From"] = "client:" + TwilioAccessToken.Identity(staffId), ["To"] = "+61412000111",
            ["CallRecordId"] = callId.ToString(),
        })).Content.ReadAsStringAsync();
        Assert.Contains($"callerId=\"{ContactCentreHost.SalesNumber}\"", twiml);
        Assert.Contains("<Number>+61412000111</Number>", twiml);
        var call = await Host.WithDb(db => db.Set<CallRecord>().AsNoTracking().SingleAsync(c => c.Id == callId));
        Assert.Equal(account.Id, call.AccountId);
        Assert.Equal("customer", call.RelatedType);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await sales.PostAsJsonAsync("/api/calls/dial", new { phone = "0412", relatedType = "customer" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await sales.PostAsJsonAsync("/api/calls/dial", new { phone = "0412 000 111", relatedType = "planet" })).StatusCode);
    }

    [Fact]
    public async Task Outbound_AI_call_is_refused_without_consent_or_when_switched_off()
    {
        var (sales, _) = await Host.SignedIn(StaffRole.Sales);
        var r = await sales.PostAsJsonAsync("/api/calls/ai-outbound", new { phone = "02 9000 1234", relatedType = "lead", relatedId = "L-1" });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        var reasons = (await Json(r)).GetProperty("reasons").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains(reasons, x => x!.Contains("switched off"));
        Assert.Contains(reasons, x => x!.Contains("consent"));
        Assert.Empty(Host.Twilio.Calls);

        var (support, _) = await Host.SignedIn(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await support.PostAsJsonAsync("/api/calls/ai-outbound", new { phone = "02 9000 1234" })).StatusCode);
    }

    [Fact]
    public async Task Outcome_is_recorded_without_putting_the_notes_in_the_audit_log()
    {
        var sid = Sid();
        await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid, ContactCentreHost.NewMobile()));
        var call = await Host.Call(sid);
        var (staff, _) = await Host.SignedIn(StaffRole.Support);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await staff.PostAsJsonAsync($"/api/calls/{call.Id}/outcome", new { outcome = "maybe" })).StatusCode);
        var ok = await staff.PostAsJsonAsync($"/api/calls/{call.Id}/outcome", new { outcome = "follow-up", notes = "Secret plan details" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("follow-up", (await Host.Call(sid)).Outcome);
        Assert.False(await Host.WithDb(db => db.AuditEvents.AnyAsync(e => e.Detail != null && e.Detail.Contains("Secret plan"))));

        var list = await Json(await staff.GetAsync("/api/calls?outcome=follow-up"));
        Assert.Contains(list.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetGuid() == call.Id);
    }
}

public sealed class ContactCentreClosedFixture : IDisposable
{
    public ContactCentreHost Host { get; } = new(configured: true, open: false);
    public void Dispose() => Host.Dispose();
}

/// <summary>Out of hours: voicemail or press 1 for a call-back.</summary>
public sealed class ContactCentreOutOfHoursTests(ContactCentreClosedFixture fixture) : IClassFixture<ContactCentreClosedFixture>
{
    private ContactCentreHost Host => fixture.Host;

    [Fact]
    public async Task Out_of_hours_offers_a_callback_or_voicemail_without_transcription_when_off()
    {
        var from = ContactCentreHost.NewMobile();
        await Host.SeedCustomer("0" + from[3..]);
        var sid = "CA" + Guid.NewGuid().ToString("N");
        var xml = await (await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid, from))).Content.ReadAsStringAsync();
        Assert.DoesNotContain("<Enqueue", xml);
        Assert.Contains("input=\"dtmf\"", xml);
        Assert.Contains("Press 1", xml);
        Assert.Contains("<Record", xml);
        Assert.DoesNotContain("transcribe", xml);

        var call = await Host.Call(sid);
        var menu = await (await Host.Hook($"/webhooks/twilio/voice/menu?call={call.Id:N}", new() { ["CallSid"] = sid, ["Digits"] = "1" }))
            .Content.ReadAsStringAsync();
        Assert.Contains("call you back", menu);

        var after = await Host.Call(sid);
        Assert.NotNull(after.TicketId);
        var callback = await Host.WithDb(db => db.Set<CallbackRequest>().AsNoTracking().SingleAsync(c => c.TicketId == after.TicketId));
        Assert.Equal(ContactCentreService.PhoneLine, callback.RequestedBy);
        var ticket = await Host.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(t => t.Id == after.TicketId));
        Assert.Equal(TicketSources.Phone, ticket.Source);
        Assert.Contains(AiPhoneAgent.Spoken(ticket.NumberText), menu);

        // Voicemail: the recording's SID and address are kept, not the audio.
        var sid2 = "CA" + Guid.NewGuid().ToString("N");
        await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid2, from));
        var call2 = await Host.Call(sid2);
        await Host.Hook($"/webhooks/twilio/voice/voicemail?call={call2.Id:N}", new()
        {
            ["CallSid"] = sid2, ["RecordingSid"] = "RE123", ["RecordingUrl"] = "https://api.twilio.com/recordings/RE123",
        });
        var vm = await Host.Call(sid2);
        Assert.Equal(CallStates.Voicemail, vm.State);
        Assert.Equal("RE123", vm.RecordingSid);

        // Transcription is off here, so a transcript isn't kept.
        await Host.Hook($"/webhooks/twilio/transcription?call={call2.Id:N}", new() { ["CallSid"] = sid2, ["TranscriptionText"] = "hello" });
        Assert.Null((await Host.Call(sid2)).TranscriptText);
    }
}

public sealed class ContactCentreAiFixture : IDisposable
{
    public ContactCentreHost Host { get; } = new(configured: true, open: true, aiFirst: true, aiConfigured: true);
    public void Dispose() => Host.Dispose();
}

/// <summary>The AI phone agent: says it's an AI, answers only from knowledge, hands over, guards ticket status.</summary>
public sealed class ContactCentreAiAgentTests(ContactCentreAiFixture fixture) : IClassFixture<ContactCentreAiFixture>
{
    private ContactCentreHost Host => fixture.Host;

    private async Task<CallRecord> Answered(string from)
    {
        var sid = "CA" + Guid.NewGuid().ToString("N");
        var xml = await (await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound(sid, from))).Content.ReadAsStringAsync();
        Assert.Contains("input=\"speech\"", xml);
        Assert.Contains("language=\"en-AU\"", xml);
        Assert.Contains("AI assistant", xml);
        return await Host.Call(sid);
    }

    private async Task<string> Say(CallRecord call, string speech, int turn = 1) =>
        await (await Host.Hook($"/webhooks/twilio/ai/turn?call={call.Id:N}&turn={turn}",
            new() { ["CallSid"] = call.TwilioCallSid!, ["SpeechResult"] = speech })).Content.ReadAsStringAsync();

    private async Task SeedArticle(string title, string body)
    {
        await Host.WithDb(async db =>
        {
            var now = DateTime.UtcNow;
            var a = new KbArticle
            {
                Slug = "a-" + Guid.NewGuid().ToString("N"), Title = title, PublishedTitle = title, Kind = KbKinds.Guide,
                Audience = KbAudiences.Customers, Status = KbStatuses.Published, CurrentVersion = 1, PublishedVersion = 1,
                UsableByAi = true, CreatedUtc = now, UpdatedUtc = now,
            };
            db.Add(a);
            db.Add(new KbArticleVersion
            {
                ArticleId = a.Id, Version = 1, Title = title, Body = body, AuthorId = Guid.NewGuid(), AuthorName = "Author",
                CreatedUtc = now,
            });
            return await db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Hands_over_when_not_confident_or_nothing_fits_and_logs_each_turn()
    {
        var call = await Answered(ContactCentreHost.NewMobile());
        var none = await Say(call, "my zebra crossing widget is purple");
        Assert.Contains(">support</Enqueue>", none);

        var call2 = await Answered(ContactCentreHost.NewMobile());
        await SeedArticle("Invoice templates for receipts", "Open Settings, Invoice templates to change the receipt layout.");
        Host.Ai.Respond = _ => new AiResult(true, """{"answer":"Maybe try restarting.","confident":false,"handover":false}""", null);
        var unsure = await Say(call2, "how do I change receipt templates");
        Assert.Contains(">support</Enqueue>", unsure);
        Assert.DoesNotContain("Maybe try restarting", unsure);

        var turns = await Host.WithDb(db => db.Set<CallAiTurn>().AsNoTracking().Where(t => t.CallId == call2.Id).ToListAsync());
        Assert.Single(turns);
        Assert.Equal("transfer", turns[0].Action);
        Assert.Equal("Not confident.", turns[0].Reason);

        // The article text went in the prompt, and the request is customer sensitive.
        var req = Host.Ai.Requests.Last(r => r.Purpose == "phone-agent");
        Assert.Contains("Invoice templates", req.System);
        Assert.Contains("Never invent features", req.System);
        Assert.True(req.CustomerSensitive);
    }

    [Fact]
    public async Task Answers_from_knowledge_when_confident_and_hands_over_on_request_urgency_or_after_the_turn_limit()
    {
        await SeedArticle("Waitlist reminders setup", "Turn on waitlist reminders in Settings, Waitlist.");
        Host.Ai.Respond = _ => new AiResult(true, """{"answer":"Go to Settings, then Waitlist, and turn reminders on.","confident":true,"handover":false}""", null);
        var call = await Answered(ContactCentreHost.NewMobile());
        var answer = await Say(call, "how do waitlist reminders work");
        Assert.Contains("Settings, then Waitlist", answer);
        Assert.Contains("turn=2", answer);

        Assert.Contains("<Enqueue", await Say(call, "can I talk to a person please", 2));
        var urgent = await Answered(ContactCentreHost.NewMobile());
        Assert.Contains("<Enqueue", await Say(urgent, "this is urgent nobody can log in"));
        var limit = await Answered(ContactCentreHost.NewMobile());
        Assert.Contains("<Enqueue", await Say(limit, "how do waitlist reminders work", 4));
    }

    [Fact]
    public async Task Never_reveals_ticket_status_without_the_reference_and_a_matching_number()
    {
        var ownerPhone = ContactCentreHost.NewMobile();
        var account = await Host.SeedCustomer("0" + ownerPhone[3..]);
        var reference = $"KAV-2031-{Random.Shared.Next(100000, 999999):D6}";
        await Host.WithDb(async db =>
        {
            db.SupportTickets.Add(new SupportTicket
            {
                Number = Random.Shared.Next(500_000, 900_000), Reference = reference, Subject = "Secret subject",
                Status = TicketStatuses.PendingTechnical, PracticeId = account.PracticeId, CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });
        var spoken = "what's the status of " + reference.Replace("-", " ");

        // A stranger's number with the right reference: no status.
        var stranger = await Answered(ContactCentreHost.NewMobile());
        var refused = await Say(stranger, spoken);
        Assert.DoesNotContain("pending technical", refused, StringComparison.OrdinalIgnoreCase);
        Assert.True(refused.Contains("share ticket details"), refused);

        // The right number without a reference: asked for it, no status.
        var owner = await Answered(ownerPhone);
        var noRef = await Say(owner, "what's the status of my ticket");
        Assert.DoesNotContain("pending technical", noRef, StringComparison.OrdinalIgnoreCase);

        // The right number and the reference: the status.
        var ok = await Say(owner, spoken, 2);
        Assert.True(ok.Contains("pending technical team", StringComparison.OrdinalIgnoreCase), ok);
        Assert.DoesNotContain("Secret subject", ok);

        // The model was never asked about ticket status.
        Assert.DoesNotContain(Host.Ai.Requests, r => r.Messages.Any(m => m.Text.Contains(reference.Replace("-", " "))));
    }

    [Fact]
    public async Task Can_log_a_ticket_and_arrange_a_callback_with_the_reference()
    {
        var call = await Answered(ContactCentreHost.NewMobile());
        var logged = await Say(call, "please log a ticket our SMS reminders stopped");
        Assert.Contains("ticket reference is", logged);
        var ticketId = (await Host.Call(call.TwilioCallSid!)).TicketId;
        Assert.NotNull(ticketId);
        var cb = await Say(call, "can you call me back later", 1);
        Assert.Contains("call you back", cb);
        Assert.Contains("<Hangup", cb);
        Assert.True(await Host.WithDb(db => db.Set<CallbackRequest>().AnyAsync(c => c.TicketId == ticketId)));
    }
}

public sealed class ContactCentreNotConnectedFixture : IDisposable
{
    public ContactCentreHost Host { get; } = new(configured: false);
    public void Dispose() => Host.Dispose();
}

/// <summary>Twilio not connected: the settings to add, no token, no webhooks, history still works, no SMS.</summary>
public sealed class ContactCentreNotConnectedTests(ContactCentreNotConnectedFixture fixture)
    : IClassFixture<ContactCentreNotConnectedFixture>
{
    private ContactCentreHost Host => fixture.Host;

    [Fact]
    public async Task Says_not_connected_and_lists_the_settings()
    {
        var (staff, _) = await Host.SignedIn(StaffRole.Support);
        var status = await (await staff.GetAsync("/api/calls/status")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(status.GetProperty("configured").GetBoolean());
        var missing = status.GetProperty("missing").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("Twilio:AccountSid", missing);
        Assert.Contains("Twilio:PublicBaseUrl", missing);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await staff.GetAsync("/api/calls/token")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/api/calls")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            (await Host.Hook("/webhooks/twilio/voice", ContactCentreHost.Inbound("CA1", "+61412345678"))).StatusCode);
    }

    [Fact]
    public async Task Ticket_from_a_call_sends_no_SMS_when_Twilio_isnt_connected()
    {
        var from = ContactCentreHost.NewMobile();
        var account = await Host.SeedCustomer("0" + from[3..]);
        var call = new CallRecord
        {
            TwilioCallSid = "CA" + Guid.NewGuid().ToString("N"), From = from, To = ContactCentreHost.SupportNumber,
            AccountId = account.Id, State = CallStates.Completed, StartedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
        };
        await Host.WithDb(async db =>
        {
            db.Add(call);
            return await db.SaveChangesAsync();
        });
        var (staff, _) = await Host.SignedIn(StaffRole.Support);
        var r = await staff.PostAsJsonAsync($"/api/calls/{call.Id}/ticket", new { summary = "Login trouble" });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.Equal("not-connected", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("smsState").GetString());
        Assert.Empty(Host.Twilio.Sms);
        Assert.False(await Host.WithDb(db => db.Set<CallSms>().AnyAsync()));
    }
}

/// <summary>Australian telemarketing hours and consent for outbound AI calls.</summary>
public sealed class ContactCentreOutboundGateTests
{
    private static readonly ConsentFacts Consented = new(true, DateTime.UtcNow.AddDays(-3), "web form", false);
    private static readonly IReadOnlySet<DateOnly> NoHolidays = new HashSet<DateOnly>();

    private static DateTime SydneyToUtc(int year, int month, int day, int hour) =>
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Unspecified),
            TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney"));

    [Fact]
    public void Allowed_only_with_consent_not_DNC_and_within_hours_where_the_callee_is()
    {
        var tuesday10 = SydneyToUtc(2026, 12, 8, 10);
        Assert.True(OutboundAiGate.Check(true, Consented, "+61290001234", null, tuesday10, NoHolidays).Allowed);
        Assert.False(OutboundAiGate.Check(false, Consented, "+61290001234", null, tuesday10, NoHolidays).Allowed);
        Assert.False(OutboundAiGate.Check(true, null, "+61290001234", null, tuesday10, NoHolidays).Allowed);
        Assert.False(OutboundAiGate.Check(true, Consented with { DoNotCall = true }, "+61290001234", null, tuesday10, NoHolidays).Allowed);
        Assert.False(OutboundAiGate.Check(true, Consented with { ConsentUtc = null }, "+61290001234", null, tuesday10, NoHolidays).Allowed);

        Assert.False(OutboundAiGate.Check(true, Consented, "+61290001234", null, SydneyToUtc(2026, 12, 8, 20), NoHolidays).Allowed);
        Assert.False(OutboundAiGate.Check(true, Consented, "+61290001234", null, SydneyToUtc(2026, 12, 8, 8), NoHolidays).Allowed);
        Assert.True(OutboundAiGate.Check(true, Consented, "+61290001234", null, SydneyToUtc(2026, 12, 12, 16), NoHolidays).Allowed);
        Assert.False(OutboundAiGate.Check(true, Consented, "+61290001234", null, SydneyToUtc(2026, 12, 12, 17), NoHolidays).Allowed);
        Assert.False(OutboundAiGate.Check(true, Consented, "+61290001234", null, SydneyToUtc(2026, 12, 13, 11), NoHolidays).Allowed);
        Assert.False(OutboundAiGate.Check(true, Consented, "+61290001234", null, tuesday10,
            OutboundAiGate.Holidays("2026-12-08")).Allowed);

        // 9:30am in Sydney is 6:30am in Perth: a mobile (any zone) or an 08 number can't be called yet.
        var sydney930 = TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 12, 8, 9, 30, 0),
            TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney"));
        Assert.False(OutboundAiGate.Check(true, Consented, "+61412345678", null, sydney930, NoHolidays).Allowed);
        Assert.False(OutboundAiGate.Check(true, Consented, "+61890001234", null, sydney930, NoHolidays).Allowed);
        Assert.True(OutboundAiGate.Check(true, Consented, "+61412345678", "Australia/Sydney", sydney930, NoHolidays).Allowed);
    }

    [Fact]
    public void Reads_spoken_ticket_references()
    {
        Assert.Equal("KAV-2026-000123", AiPhoneAgent.TicketReference("it's KAV 2026 000123 thanks"));
        Assert.Equal("KAV-2026-000123", AiPhoneAgent.TicketReference("k a v 2026 123"));
        Assert.Equal("KAV-1001", AiPhoneAgent.TicketReference("ticket kav-1001"));
        Assert.Null(AiPhoneAgent.TicketReference("my ticket about invoices"));
        Assert.Equal("+61412345678", E164.From("0412 345 678"));
        Assert.Equal("+61290001234", E164.From("(02) 9000 1234"));
        Assert.Equal("+61412345678", E164.From("+61 412 345 678"));
    }
}
