using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

public sealed class AuthTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task Wrong_password_gives_401_with_one_generic_message_and_is_audited()
    {
        var staff = await factory.SeedStaff(StaffRole.Support);
        var client = factory.Client();

        var response = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = "wrong-password-123" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("That email or password isn't right.", (await Json(response)).GetProperty("title").GetString());

        var user = await factory.WithDb(db => db.StaffUsers.SingleAsync(u => u.Id == staff.Id));
        Assert.Equal(1, user.FailedSignIns);

        var audit = await factory.WithDb(db => db.AuditEvents.Where(e => e.Target == staff.Email).ToListAsync());
        var row = Assert.Single(audit);
        Assert.Equal("sign-in.password", row.Action);
        Assert.Equal("failure", row.Status);
        Assert.DoesNotContain("wrong-password-123", row.Detail ?? "");
    }

    [Fact]
    public async Task Unknown_email_gives_the_same_401_message()
    {
        var response = await factory.Client().PostAsJsonAsync("/api/auth/sign-in",
            new { email = "nobody@kavanii.test", password = "whatever-password" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("That email or password isn't right.", (await Json(response)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_with_423_even_for_the_right_password()
    {
        var staff = await factory.SeedStaff(StaffRole.Billing);
        var client = factory.Client();

        for (var i = 1; i <= 4; i++)
        {
            var r = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = "nope-nope-nope" });
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        var fifth = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = "nope-nope-nope" });
        Assert.Equal((HttpStatusCode)423, fifth.StatusCode);

        var right = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = staff.Password });
        Assert.Equal((HttpStatusCode)423, right.StatusCode);
        Assert.Contains("locked", (await Json(right)).GetProperty("title").GetString());

        var user = await factory.WithDb(db => db.StaffUsers.SingleAsync(u => u.Id == staff.Id));
        Assert.NotNull(user.LockedUntilUtc);
        Assert.True(user.LockedUntilUtc > DateTime.UtcNow.AddMinutes(14));

        var statuses = await factory.WithDb(db => db.AuditEvents.Where(e => e.Target == staff.Email)
            .Select(e => e.Status).ToListAsync());
        Assert.Equal(2, statuses.Count(s => s == "locked"));
    }

    [Fact]
    public async Task First_sign_in_enrols_mfa_end_to_end_and_the_cookie_works_on_me()
    {
        var staff = await factory.SeedStaff(StaffRole.Support, mfa: false);
        var client = factory.Client();

        var signIn = await Json(await client.PostAsJsonAsync("/api/auth/sign-in",
            new { email = staff.Email.ToUpperInvariant(), password = staff.Password })); // email is case-insensitive
        Assert.Equal("enrol", signIn.GetProperty("step").GetString());
        var mfaToken = signIn.GetProperty("mfaToken").GetString();

        // The /mfa (verify) step must refuse an enrol token.
        var wrongStep = await client.PostAsJsonAsync("/api/auth/mfa", new { mfaToken, code = "000000" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongStep.StatusCode);

        var start = await Json(await client.PostAsJsonAsync("/api/auth/mfa/enrol/start", new { mfaToken }));
        var secret = start.GetProperty("secret").GetString()!;
        var uri = start.GetProperty("otpauthUri").GetString()!;
        Assert.StartsWith("otpauth://totp/", uri);
        Assert.Contains("issuer=Kavanii%20Back%20Office", uri);
        Assert.Contains($"secret={secret}", uri);

        var code = Totp.ComputeAt(Base32.Decode(secret), DateTimeOffset.UtcNow);
        var confirm = await client.PostAsJsonAsync("/api/auth/mfa/enrol/confirm", new { mfaToken, code });
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);

        var cookie = Assert.Single(confirm.Headers.GetValues("Set-Cookie"));
        Assert.Contains("kbo_session=", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);

        var me = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var body = await Json(me);
        Assert.Equal(staff.Email, body.GetProperty("email").GetString());
        Assert.Equal("Support", body.GetProperty("role").GetString());

        var user = await factory.WithDb(db => db.StaffUsers.SingleAsync(u => u.Id == staff.Id));
        Assert.True(user.MfaEnabled);
        Assert.NotNull(user.LastSignInUtc);
        Assert.DoesNotContain(secret, user.MfaSecret); // stored encrypted, not as plain base32

        var actions = await factory.WithDb(db => db.AuditEvents.Where(e => e.Target == staff.Email)
            .Select(e => e.Action).ToListAsync());
        Assert.Contains("mfa.enrol", actions);
        Assert.Contains("sign-in", actions);

        // Sign-out ends the session, including any copy of the cookie.
        var stolenCookie = cookie.Split(';')[0];
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/sign-out", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);

        var replay = factory.Client();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Add("Cookie", stolenCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, (await replay.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Wrong_mfa_code_gives_401_and_counts_as_a_failed_sign_in()
    {
        var staff = await factory.SeedStaff(StaffRole.Admin);
        var client = factory.Client();
        var signIn = await Json(await client.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = staff.Password }));
        Assert.Equal("mfa", signIn.GetProperty("step").GetString());
        var mfaToken = signIn.GetProperty("mfaToken").GetString();

        var rightCode = Totp.ComputeAt(staff.Secret, DateTimeOffset.UtcNow);
        var wrongCode = rightCode == "123456" ? "654321" : "123456";
        var response = await client.PostAsJsonAsync("/api/auth/mfa", new { mfaToken, code = wrongCode });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        var user = await factory.WithDb(db => db.StaffUsers.SingleAsync(u => u.Id == staff.Id));
        Assert.Equal(1, user.FailedSignIns);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);

        // The right code still works and clears the failure count.
        var ok = await client.PostAsJsonAsync("/api/auth/mfa", new { mfaToken, code = rightCode });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        user = await factory.WithDb(db => db.StaffUsers.SingleAsync(u => u.Id == staff.Id));
        Assert.Equal(0, user.FailedSignIns);
    }

    [Fact]
    public async Task A_tampered_mfa_token_is_refused()
    {
        var response = await factory.Client().PostAsJsonAsync("/api/auth/mfa", new { mfaToken = "not-a-token", code = "123456" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task State_changing_staff_calls_need_the_back_office_header()
    {
        var staff = await factory.SeedStaff(StaffRole.Support);
        var response = await factory.Client(withHeader: false).PostAsJsonAsync("/api/auth/sign-in",
            new { email = staff.Email, password = staff.Password });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
