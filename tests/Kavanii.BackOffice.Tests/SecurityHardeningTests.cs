using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Auth;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Infrastructure;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Kavanii.BackOffice.Tests;

/// <summary>Email HTML is converted in linear time, and only the first 200 KB of it.</summary>
public sealed class HtmlToTextTests
{
    [Fact]
    public void A_one_megabyte_pathological_body_converts_quickly()
    {
        // Each of these made the old backtracking patterns go quadratic: unclosed tags, and scripts that never end.
        var bodies = new[]
        {
            new string('<', 1024 * 1024),
            string.Concat(Enumerable.Repeat("<script>", 1024 * 1024 / 8)),
            string.Concat(Enumerable.Repeat("<style a", 1024 * 1024 / 8)),
            "<p>" + string.Concat(Enumerable.Repeat("<br <br ", 1024 * 1024 / 8)),
        };
        foreach (var body in bodies)
        {
            var watch = Stopwatch.StartNew();
            SupportText.FromHtml(body);
            watch.Stop();
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"Took {watch.Elapsed.TotalMilliseconds} ms.");
        }
    }

    [Fact]
    public void Scripts_and_styles_go_tags_go_and_line_breaks_stay()
    {
        var text = SupportText.FromHtml(
            "<html><style type=\"text/css\">p { color: red }</style><p>Hello&nbsp;<b>there</b></p><SCRIPT>alert(1)</SCRIPT>" +
            "<div>Line two<br/>Line three</div>");
        Assert.Equal("Hello there\nLine two\nLine three", text);
    }

    [Fact]
    public void Only_the_first_200_kb_is_read_and_a_cut_tag_is_dropped()
    {
        var html = "<p>Start</p>" + new string('a', SupportText.MaxHtmlChars) + "<p>End</p>";
        var text = SupportText.FromHtml(html);
        Assert.StartsWith("Start", text);
        Assert.DoesNotContain("End", text);

        var cut = new string('b', SupportText.MaxHtmlChars - 5) + "<span class='x'>tail</span>";
        Assert.DoesNotContain("<", SupportText.FromHtml(cut));
    }
}

/// <summary>Email threading needs the right sender; a practice link needs an authenticated sender.</summary>
public sealed class EmailSenderChecksTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    private static string MessageId() => $"<{Guid.NewGuid():N}@mail.example.test>";

    private static string Address(string name) => $"{name}-{Guid.NewGuid():N}@clinic.test";

    private async Task<(Guid Id, string Number)> NewEmailTicket(string from)
    {
        var first = await Json(await EmailInboundTests.Send(factory.Client(withHeader: false),
            new { from, subject = "Login trouble", text = "I can't sign in.", messageId = MessageId() }));
        return (first.GetProperty("ticketId").GetGuid(), first.GetProperty("number").GetString()!);
    }

    [Fact]
    public async Task A_stranger_quoting_a_ticket_number_gets_a_new_ticket()
    {
        var (ticketId, number) = await NewEmailTicket(Address("owner"));

        var stranger = await Json(await EmailInboundTests.Send(factory.Client(withHeader: false), new
        {
            from = Address("stranger"), subject = $"Re: [{number}] Login trouble", text = "Let me in.", messageId = MessageId(),
        }));
        Assert.False(stranger.GetProperty("threaded").GetBoolean());
        Assert.NotEqual(ticketId, stranger.GetProperty("ticketId").GetGuid());
        Assert.Equal(1, await factory.WithDb(db => db.SupportMessages.CountAsync(m => m.TicketId == ticketId)));
    }

    [Fact]
    public async Task A_stranger_using_in_reply_to_gets_a_new_ticket()
    {
        var owner = Address("owner");
        var (ticketId, _) = await NewEmailTicket(owner);
        var agent = await factory.SignedInClient(StaffRole.Support);
        await agent.PostAsJsonAsync($"/api/support/tickets/{ticketId}/replies", new { text = "Try resetting your password." });
        var sentId = await factory.WithDb(db => db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == ticketId && m.From == MessageFrom.Support).Select(m => m.EmailMessageId).SingleAsync());

        var stranger = await Json(await EmailInboundTests.Send(factory.Client(withHeader: false), new
        {
            from = Address("stranger"), subject = "Re: Login trouble", text = "Me too.", messageId = MessageId(), inReplyTo = sentId,
        }));
        Assert.False(stranger.GetProperty("threaded").GetBoolean());
        Assert.NotEqual(ticketId, stranger.GetProperty("ticketId").GetGuid());

        var requester = await Json(await EmailInboundTests.Send(factory.Client(withHeader: false), new
        {
            from = owner.ToUpperInvariant(), subject = "Re: Login trouble", text = "Thanks.", messageId = MessageId(), inReplyTo = sentId,
        }));
        Assert.True(requester.GetProperty("threaded").GetBoolean());
        Assert.Equal(ticketId, requester.GetProperty("ticketId").GetGuid());
    }

    [Fact]
    public async Task Someone_who_already_emailed_onto_the_ticket_can_thread()
    {
        var (ticketId, number) = await NewEmailTicket(Address("owner"));
        var colleague = Address("colleague");
        await factory.WithDb(async db =>
        {
            db.SupportMessages.Add(new SupportMessage
            {
                TicketId = ticketId, From = MessageFrom.Customer, AuthorName = "Colleague", Text = "Same here.",
                Channel = MessageChannels.Email, FromEmail = colleague, CreatedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });

        var reply = await Json(await EmailInboundTests.Send(factory.Client(withHeader: false), new
        {
            from = colleague, subject = $"Re: [{number}] Login trouble", text = "Any news?", messageId = MessageId(),
        }));
        Assert.True(reply.GetProperty("threaded").GetBoolean());
        Assert.Equal(ticketId, reply.GetProperty("ticketId").GetGuid());
        var saved = await factory.WithDb(db => db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == ticketId).OrderByDescending(m => m.Id).FirstAsync());
        Assert.Equal(colleague, saved.FromEmail);
    }

    [Fact]
    public async Task A_new_ticket_is_linked_to_the_senders_practice_only_when_the_sender_is_authenticated()
    {
        var from = Address("known");
        var practiceId = Guid.NewGuid();
        await factory.WithDb(async db =>
        {
            db.SupportTickets.Add(new SupportTicket
            {
                Number = (await db.SupportTickets.MaxAsync(t => (long?)t.Number) ?? 1000) + 1, Subject = "Earlier", Source = TicketSources.Email,
                RequesterEmail = from, PracticeId = practiceId, PracticeName = "City Physio",
                CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });

        var unverified = await Json(await EmailInboundTests.Send(factory.Client(withHeader: false),
            new { from, subject = "New question", text = "Hello", messageId = MessageId() }));
        var spoofed = await factory.WithDb(db => db.SupportTickets.AsNoTracking()
            .SingleAsync(t => t.Id == unverified.GetProperty("ticketId").GetGuid()));
        Assert.Null(spoofed.PracticeId);

        var verified = await Json(await EmailInboundTests.Send(factory.Client(withHeader: false),
            new { from, subject = "Another question", text = "Hello again", messageId = MessageId(), authenticated = true }));
        var linked = await factory.WithDb(db => db.SupportTickets.AsNoTracking()
            .SingleAsync(t => t.Id == verified.GetProperty("ticketId").GetGuid()));
        Assert.Equal(practiceId, linked.PracticeId);
        Assert.Equal("City Physio", linked.PracticeName);
    }

    [Fact]
    public async Task Repeated_wrong_keys_are_audited_once()
    {
        using var isolated = new BackOfficeFactory();
        var client = isolated.Client(withHeader: false);
        for (var i = 0; i < 4; i++)
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await EmailInboundTests.Send(client, new { from = "a@b.test", subject = "x", text = "y" }, key: "wrong")).StatusCode);
        Assert.Equal(1, await isolated.WithDb(db => db.AuditEvents.CountAsync(e => e.Action == SupportAuditActions.EmailIn)));
    }
}

/// <summary>Forwarded headers, Data Protection key encryption and the startup warnings.</summary>
public sealed class StartupConfigTests
{
    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Kavanii.BackOffice.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void Known_networks_and_proxies_are_read_from_config_and_added_to_the_defaults()
    {
        var options = new ForwardedHeadersOptions();
        var defaultNetworks = options.KnownIPNetworks.Count;
        var defaultProxies = options.KnownProxies.Count;
        ForwardedHeadersSetup.Configure(options, Config(new()
        {
            [ConfigKeys.ForwardedKnownNetworks] = " 10.0.0.0/8, 172.16.0.0/12 ,fd00::/8",
            [ConfigKeys.ForwardedKnownProxies] = "10.1.2.3;  192.168.0.9",
        }));

        Assert.Equal(defaultNetworks + 3, options.KnownIPNetworks.Count);
        Assert.Equal(defaultProxies + 2, options.KnownProxies.Count);
        Assert.Contains(options.KnownIPNetworks, n => n.ToString() == "172.16.0.0/12");
        Assert.Contains(options.KnownProxies, p => p.ToString() == "192.168.0.9");
        Assert.Equal(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, options.ForwardedHeaders);
    }

    [Fact]
    public void Nothing_set_adds_nothing_and_a_bad_entry_is_refused()
    {
        Assert.Empty(ForwardedHeadersSetup.ParseNetworks(null));
        Assert.Empty(ForwardedHeadersSetup.ParseProxies(" "));
        Assert.Throws<InvalidOperationException>(() => ForwardedHeadersSetup.ParseNetworks("10.0.0.0/8, everyone"));
        Assert.Throws<InvalidOperationException>(() => ForwardedHeadersSetup.ParseNetworks("10.0.0.1"));
        Assert.Throws<InvalidOperationException>(() => ForwardedHeadersSetup.ParseProxies("10.0.0.0/8"));
    }

    [Fact]
    public void Production_warns_about_proxies_key_encryption_and_smtp_and_development_doesnt()
    {
        var empty = Config(new());
        var warnings = StartupWarnings.For(empty, new Env("Production"));
        Assert.Equal(3, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("ForwardedHeaders:KnownNetworks"));
        Assert.Contains(warnings, w => w.Contains("DataProtection:CertificatePath"));
        Assert.Contains(warnings, w => w.Contains("Email:Smtp:Host"));

        Assert.Empty(StartupWarnings.For(empty, new Env("Development")));

        var ready = Config(new()
        {
            [ConfigKeys.ForwardedKnownProxies] = "10.0.0.5",
            [ConfigKeys.DataProtectionCertificatePath] = "keys.pfx",
            [ConfigKeys.SmtpHost] = "smtp.example.test",
        });
        Assert.Empty(StartupWarnings.For(ready, new Env("Production")));
    }

    [Fact]
    public void A_missing_certificate_file_stops_start_up()
    {
        var config = Config(new() { [ConfigKeys.DataProtectionCertificatePath] = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".pfx") });
        Assert.Throws<InvalidOperationException>(() => DataProtectionCertificate.Load(config, new Env("Production")));
        Assert.Null(DataProtectionCertificate.Load(Config(new()), new Env("Production")));
    }

    [Fact]
    public async Task With_a_certificate_the_data_protection_keys_are_encrypted_at_rest()
    {
        var folder = Path.Combine(Path.GetTempPath(), "kbo-cert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=Kavanii Back Office test keys", rsa, HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            var password = "test-only-" + Guid.NewGuid().ToString("N");
            var pfx = Path.Combine(folder, "keys.pfx");
            await File.WriteAllBytesAsync(pfx, certificate.Export(X509ContentType.Pkcs12, password));
            var keys = Path.Combine(folder, "keys");

            using var factory = new BackOfficeFactory();
            factory.Settings["DataProtection:KeysPath"] = keys;
            factory.HostSettings["DataProtection:CertificatePath"] = pfx;
            factory.HostSettings["DataProtection:CertificatePassword"] = password;

            // Signing in makes an MFA token, which makes the first key; reading it back proves decryption works too.
            var client = await factory.SignedInClient(StaffRole.Support);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);

            var files = Directory.GetFiles(keys, "*.xml");
            Assert.NotEmpty(files);
            foreach (var file in files)
            {
                var xml = await File.ReadAllTextAsync(file);
                Assert.Contains("encryptedSecret", xml);
                Assert.DoesNotContain("<masterKey", xml.Replace("<encryptedSecret", ""));
            }
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task With_the_database_store_keys_live_in_the_database_encrypted_by_a_base64_certificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Kavanii Back Office test keys", rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var password = "test-only-" + Guid.NewGuid().ToString("N");

        using var factory = new BackOfficeFactory();
        factory.HostSettings["DataProtection:Store"] = "Database";
        factory.HostSettings["DataProtection:CertificateBase64"] =
            Convert.ToBase64String(certificate.Export(X509ContentType.Pkcs12, password));
        factory.HostSettings["DataProtection:CertificatePassword"] = password;

        // Signing in makes an MFA token, which makes the first key; reading it back proves decryption works too.
        var client = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        var keys = await db.DataProtectionKeys.AsNoTracking().ToListAsync();
        Assert.NotEmpty(keys);
        Assert.All(keys, k => Assert.Contains("encryptedSecret", k.Xml));
    }

    [Fact]
    public void The_key_store_setting_must_be_folder_or_database()
    {
        Assert.False(DataProtectionStore.UsesDatabase(Config(new())));
        Assert.False(DataProtectionStore.UsesDatabase(Config(new() { [ConfigKeys.DataProtectionStore] = "folder" })));
        Assert.True(DataProtectionStore.UsesDatabase(Config(new() { [ConfigKeys.DataProtectionStore] = "Database" })));
        Assert.Throws<InvalidOperationException>(() =>
            DataProtectionStore.UsesDatabase(Config(new() { [ConfigKeys.DataProtectionStore] = "Redis" })));
        Assert.Throws<InvalidOperationException>(() => DataProtectionCertificate.Load(
            Config(new() { [ConfigKeys.DataProtectionCertificateBase64] = "not base64!" }), new Env("Production")));
    }
}

/// <summary>Temporary passwords expire and must be changed; codes and MFA tokens work once.</summary>
public sealed class PasswordAndCodeTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static string NextStepCode(byte[] secret) =>
        Totp.Compute(secret, Totp.CounterAt(DateTimeOffset.UtcNow) + 1);

    /// <summary>An Admin adds an Admin; the new person signs in with the temporary password and sets up MFA.</summary>
    private async Task<(HttpClient Client, string Email, string Password, byte[] Secret, Guid Id)> NewPersonSignedIn()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var email = $"temp-{Guid.NewGuid():N}@kavanii.test";
        var created = await Json(await admin.PostAsJsonAsync("/api/staff", new { email, name = "Tess Temp", role = "Admin" }));
        var password = created.GetProperty("temporaryPassword").GetString()!;
        Assert.True(created.GetProperty("staff").GetProperty("mustChangePassword").GetBoolean());

        var client = factory.Client();
        var signIn = await Json(await client.PostAsJsonAsync("/api/auth/sign-in", new { email, password }));
        var mfaToken = signIn.GetProperty("mfaToken").GetString();
        var start = await Json(await client.PostAsJsonAsync("/api/auth/mfa/enrol/start", new { mfaToken }));
        var secret = Base32.Decode(start.GetProperty("secret").GetString()!);
        var confirm = await client.PostAsJsonAsync("/api/auth/mfa/enrol/confirm",
            new { mfaToken, code = Totp.ComputeAt(secret, DateTimeOffset.UtcNow) });
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.True((await Json(confirm)).GetProperty("mustChangePassword").GetBoolean());
        return (client, email, password, secret, created.GetProperty("staff").GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_temporary_password_must_be_changed_before_anything_else_works()
    {
        var (client, email, password, secret, _) = await NewPersonSignedIn();

        var blocked = await client.GetAsync("/api/staff");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal(PasswordChangeGate.Code, (await Json(blocked)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/support/tickets")).StatusCode);
        var me = await Json(await client.GetAsync("/api/auth/me"));
        Assert.True(me.GetProperty("mustChangePassword").GetBoolean());

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/auth/change-password",
            new { currentPassword = password, newPassword = "too-short" })).StatusCode);
        var wrong = await client.PostAsJsonAsync("/api/auth/change-password",
            new { currentPassword = "not-the-password", newPassword = "a-brand-new-password-1" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("Your current password isn't right.", (await Json(wrong)).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/auth/change-password",
            new { currentPassword = password, newPassword = password })).StatusCode);

        // A second session of the same person, made before the change.
        var other = factory.Client();
        var otherToken = (await Json(await other.PostAsJsonAsync("/api/auth/sign-in", new { email, password })))
            .GetProperty("mfaToken").GetString();
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsJsonAsync("/api/auth/mfa",
            new { mfaToken = otherToken, code = NextStepCode(secret) })).StatusCode);

        var stampBefore = await factory.WithDb(db => db.StaffUsers.Where(u => u.Email == email).Select(u => u.SecurityStamp).SingleAsync());
        var changed = await client.PostAsJsonAsync("/api/auth/change-password",
            new { currentPassword = password, newPassword = "a-brand-new-password-1" });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.False((await Json(changed)).GetProperty("mustChangePassword").GetBoolean());

        // This session carries on with its fresh cookie; the other one has ended.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/staff")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/api/auth/me")).StatusCode);

        var user = await factory.WithDb(db => db.StaffUsers.AsNoTracking().SingleAsync(u => u.Email == email));
        Assert.False(user.MustChangePassword);
        Assert.Null(user.TemporaryPasswordExpiresUtc);
        Assert.NotEqual(stampBefore, user.SecurityStamp);
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Target == email && e.Action == "password.change" && e.Status == "success")));

        // The old password no longer works; the new one does.
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.Client().PostAsJsonAsync("/api/auth/sign-in", new { email, password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.Client().PostAsJsonAsync("/api/auth/sign-in",
            new { email, password = "a-brand-new-password-1" })).StatusCode);
    }

    [Fact]
    public async Task An_expired_temporary_password_is_refused_with_a_plain_message()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var email = $"late-{Guid.NewGuid():N}@kavanii.test";
        var created = await Json(await admin.PostAsJsonAsync("/api/staff", new { email, name = "Lee Late", role = "Support" }));
        var password = created.GetProperty("temporaryPassword").GetString()!;
        var expires = await factory.WithDb(db => db.StaffUsers.Where(u => u.Email == email).Select(u => u.TemporaryPasswordExpiresUtc).SingleAsync());
        Assert.NotNull(expires);
        Assert.InRange(expires!.Value, DateTime.UtcNow.AddHours(71), DateTime.UtcNow.AddHours(73));

        await factory.WithDb(async db =>
        {
            (await db.StaffUsers.SingleAsync(u => u.Email == email)).TemporaryPasswordExpiresUtc = DateTime.UtcNow.AddMinutes(-1);
            return await db.SaveChangesAsync();
        });
        var refused = await factory.Client().PostAsJsonAsync("/api/auth/sign-in", new { email, password });
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("This temporary password has expired. Ask an Admin for a new one.",
            (await Json(refused)).GetProperty("title").GetString());

        // An Admin issues a new one, which works.
        var id = created.GetProperty("staff").GetProperty("id").GetString();
        var reset = await Json(await admin.PostAsync($"/api/staff/{id}/reset-password", null));
        var fresh = reset.GetProperty("temporaryPassword").GetString()!;
        Assert.NotEqual(password, fresh);
        Assert.Equal(HttpStatusCode.OK, (await factory.Client().PostAsJsonAsync("/api/auth/sign-in", new { email, password = fresh })).StatusCode);
    }

    [Fact]
    public void A_code_from_the_last_accepted_step_or_earlier_is_refused()
    {
        var key = Totp.NewSecret();
        var now = DateTimeOffset.UtcNow;
        var step = Totp.CounterAt(now);
        var code = Totp.Compute(key, step);
        Assert.Equal(step, Totp.MatchStep(key, code, now));
        Assert.Null(Totp.MatchStep(key, code, now, lastAcceptedStep: step));
        Assert.Null(Totp.MatchStep(key, code, now, lastAcceptedStep: step + 1));
        Assert.Equal(step, Totp.MatchStep(key, code, now, lastAcceptedStep: step - 1));
        Assert.Equal(step + 1, Totp.MatchStep(key, Totp.Compute(key, step + 1), now, lastAcceptedStep: step));
    }

    [Fact]
    public async Task The_same_code_cant_sign_in_twice_and_an_mfa_token_works_once()
    {
        var staff = await factory.SeedStaff(StaffRole.Support);
        var code = Totp.ComputeAt(staff.Secret, DateTimeOffset.UtcNow);

        async Task<string> Token(HttpClient c) =>
            (await Json(await c.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = staff.Password })))
            .GetProperty("mfaToken").GetString()!;

        var first = factory.Client();
        var firstToken = await Token(first);
        Assert.Equal(HttpStatusCode.OK, (await first.PostAsJsonAsync("/api/auth/mfa", new { mfaToken = firstToken, code })).StatusCode);

        // Someone who saw the code (and knows the password) can't reuse it.
        var second = factory.Client();
        var replay = await second.PostAsJsonAsync("/api/auth/mfa", new { mfaToken = await Token(second), code });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.False(replay.Headers.Contains("Set-Cookie"));

        // The first mfaToken is spent, even with a new code.
        var reused = await factory.Client().PostAsJsonAsync("/api/auth/mfa",
            new { mfaToken = firstToken, code = NextStepCode(staff.Secret) });
        Assert.Equal(HttpStatusCode.Unauthorized, reused.StatusCode);
        Assert.Equal(AuthEndpoints.ExpiredMessage, (await Json(reused)).GetProperty("title").GetString());

        // A later code still works.
        var third = factory.Client();
        Assert.Equal(HttpStatusCode.OK, (await third.PostAsJsonAsync("/api/auth/mfa",
            new { mfaToken = await Token(third), code = NextStepCode(staff.Secret) })).StatusCode);
    }
}

/// <summary>An Idempotency-Key never hands one person's ticket or chat to another.</summary>
public sealed class IdempotencyScopeTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    private static HttpRequestMessage Post(string path, object body, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key);
        return request;
    }

    [Fact]
    public async Task The_same_key_from_another_person_is_refused_not_answered_with_the_first_ticket()
    {
        var practice = Guid.NewGuid();
        var ada = await factory.SupportServiceClient(Guid.NewGuid());
        var grace = await factory.SupportServiceClient(Guid.NewGuid());
        var key = Guid.NewGuid().ToString();

        var created = await ada.SendAsync(Post($"/api/v1/practices/{practice}/tickets",
            SupportServiceApiTests.NewTicket("Ada's private question"), key));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ticketId = (await Json(created)).GetProperty("id").GetString()!;

        var other = await grace.SendAsync(Post($"/api/v1/practices/{practice}/tickets", SupportServiceApiTests.NewTicket(), key));
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        var body = await other.Content.ReadAsStringAsync();
        Assert.Contains("idempotency_key_in_use", body);
        Assert.DoesNotContain(ticketId, body);
        Assert.DoesNotContain("Ada's private question", body);

        var chat = await grace.SendAsync(Post($"/api/v1/practices/{practice}/chats", new { text = "Hi", leaveMessage = true }, key));
        Assert.Equal(HttpStatusCode.Conflict, chat.StatusCode);

        // Ada's own retry still gets her ticket back.
        var retry = await ada.SendAsync(Post($"/api/v1/practices/{practice}/tickets", SupportServiceApiTests.NewTicket(), key));
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(ticketId, (await Json(retry)).GetProperty("id").GetString());
        Assert.Equal(1, await factory.WithDb(db => db.SupportTickets.CountAsync(t => t.PracticeId == practice)));
    }
}
