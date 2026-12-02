using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.PracticeAccess;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

public sealed class PracticeAccessFixture : IDisposable
{
    public StubKavanii Kavanii { get; } = new();

    public BackOfficeFactory Factory { get; }

    public PracticeAccessFixture()
    {
        Factory = new BackOfficeFactory { KavaniiHandler = Kavanii };
        Factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        Factory.Settings["Kavanii:ClientId"] = "backoffice";
        Factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
    }

    public void Dispose() => Factory.Dispose();
}

/// <summary>Practice master password reset run by support: checks, email code, approval, Kavanii calls and audit.</summary>
public sealed class PracticeAccessTests(PracticeAccessFixture fixture) : IClassFixture<PracticeAccessFixture>
{
    private BackOfficeFactory Factory => fixture.Factory;
    private StubKavanii Kavanii => fixture.Kavanii;

    private const string Abn = "12 345 678 901";

    private sealed record Seeded(BillingAccount Account, Guid UserId, string Email);

    private static async Task<JsonElement> Json(HttpResponseMessage r) =>
        await r.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<Seeded> Seed(int failedLogins = 0, string? contactPhone = null)
    {
        var account = await Factory.SeedAccount();
        var userId = Guid.NewGuid();
        var email = $"ada-{Guid.NewGuid():N}@example.test";
        Kavanii.Practices.Add(new StubKavanii.Practice(account.PracticeId, account.PracticeName, "trial"));
        Kavanii.Abns[account.PracticeId] = Abn;
        Kavanii.Owners[account.PracticeId] =
        [
            new StubKavanii.Owner(Guid.NewGuid(), "Other Owner", "other@example.test", IsMaster: false),
            new StubKavanii.Owner(userId, "Ada Lovelace", email, FailedLoginsToday: failedLogins),
        ];
        if (contactPhone is not null)
            await Factory.WithDb(async db =>
            {
                db.Add(new CustomerContact
                {
                    AccountId = account.Id, Name = "Ada Lovelace", Phone = contactPhone,
                    PhoneDigits = PhoneNumbers.Normalise(contactPhone), Role = ContactRoles.Owner,
                    CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
                });
                return await db.SaveChangesAsync();
            });
        return new Seeded(account, userId, email);
    }

    // The code follows "support person:"; the practice name, earlier in the email, can be six digits too.
    private string LastCode(string email) =>
        Regex.Match(Factory.Emails.Sent.Last(e => e.To == email).Text, @"support person: (\d{6})\b").Groups[1].Value;

    private static async Task<Guid> Start(HttpClient staff, Seeded s, string? callerPhone = null, string? callRef = null)
    {
        var r = await staff.PostAsJsonAsync("/api/practice-access/requests",
            new { accountId = s.Account.Id, ticketId = Guid.NewGuid(), callRef, callerPhone });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await Json(r)).GetProperty("id").GetGuid();
    }

    /// <summary>Start, both ticks, send the code and verify it: the request is ready.</summary>
    private async Task<Guid> Verified(HttpClient staff, Seeded s, string? callerPhone = null, string? callRef = null)
    {
        var id = await Start(staff, s, callerPhone, callRef);
        var url = $"/api/practice-access/requests/{id}";
        Assert.Equal(HttpStatusCode.OK, (await staff.PostAsJsonAsync($"{url}/checks", new { nameOnAccount = true, abnLast3 = "901" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.PostAsync($"{url}/send-code", null)).StatusCode);
        var ok = await staff.PostAsJsonAsync($"{url}/verify-code", new { code = LastCode(s.Email) });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("ready", (await Json(ok)).GetProperty("state").GetString());
        return id;
    }

    private Task<PasswordResetRequest> Row(Guid id) =>
        Factory.WithDb(db => db.Set<PasswordResetRequest>().AsNoTracking().SingleAsync(x => x.Id == id));

    [Fact]
    public async Task Full_reset_verifies_hashes_the_code_calls_Kavanii_with_the_request_id_and_audits_safely()
    {
        var s = await Seed();
        var staff = await Factory.SignedInClient(StaffRole.Support);

        var overview = await staff.GetAsync($"/api/practice-access/accounts/{s.Account.Id}");
        Assert.Equal(HttpStatusCode.OK, overview.StatusCode);
        var master = (await Json(overview)).GetProperty("master");
        Assert.Equal("Ada Lovelace", master.GetProperty("name").GetString());
        Assert.DoesNotContain(s.Email, master.GetProperty("emailMasked").GetString());

        var start = await staff.PostAsJsonAsync("/api/practice-access/requests", new { accountId = s.Account.Id });
        var started = await Json(start);
        var id = started.GetProperty("id").GetGuid();
        Assert.Equal("verifying", started.GetProperty("state").GetString());
        Assert.False(started.GetProperty("suggestTeamLeadApproval").GetBoolean());
        var url = $"/api/practice-access/requests/{id}";

        // The code can't be sent, nor the link, until the checks pass.
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PostAsync($"{url}/send-code", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PostAsJsonAsync($"{url}/reset", new { reason = "Locked out" })).StatusCode);

        // ABN compared on the server; the ABN never comes back.
        var wrong = await staff.PostAsJsonAsync($"{url}/checks", new { nameOnAccount = true, abnLast3 = "123" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var checks = await staff.PostAsJsonAsync($"{url}/checks", new { abnLast3 = "901" });
        var checksText = await checks.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, checks.StatusCode);
        Assert.DoesNotContain("345 678", checksText);
        Assert.DoesNotContain("12345678901", checksText);
        Assert.Contains("abn-last3", checksText);
        Assert.Contains("\"name\"", checksText);

        // Name and ABN alone aren't enough: the email code is required.
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PostAsJsonAsync($"{url}/reset", new { reason = "Locked out" })).StatusCode);

        var sent = await staff.PostAsync($"{url}/send-code", null);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        var code = LastCode(s.Email);
        Assert.Matches(@"^\d{6}$", code);
        Assert.DoesNotContain(code, await sent.Content.ReadAsStringAsync());
        var stored = await Row(id);
        Assert.NotNull(stored.EmailCodeHash);
        Assert.NotEqual(code, stored.EmailCodeHash);
        Assert.DoesNotContain(code, stored.EmailCodeHash!);
        Assert.Equal(PracticeAccessEndpoints.HashCode(id, code), stored.EmailCodeHash);
        Assert.InRange(stored.EmailCodeExpiresUtc!.Value, DateTime.UtcNow.AddMinutes(9), DateTime.UtcNow.AddMinutes(11));

        Assert.Equal(HttpStatusCode.OK, (await staff.PostAsJsonAsync($"{url}/verify-code", new { code })).StatusCode);
        Assert.Null((await Row(id)).EmailCodeHash);

        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync($"{url}/reset", new { reason = " " })).StatusCode);
        var reset = await staff.PostAsJsonAsync($"{url}/reset", new { reason = "Owner locked out, ticket raised", signOutAllSessions = true });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var result = await Json(reset);
        Assert.Equal("sent", result.GetProperty("state").GetString());
        Assert.True(result.GetProperty("ownerAlerted").GetBoolean());
        Assert.Equal(JsonValueKind.String, result.GetProperty("linkExpiresUtc").ValueKind);

        var call = Assert.Single(Kavanii.PasswordResets, x => x.Path.Contains(s.UserId.ToString()));
        Assert.Equal($"/service/v1/practices/{s.Account.PracticeId}/users/{s.UserId}/password-reset", call.Path);
        Assert.Equal(id, call.Body.GetProperty("requestId").GetGuid());
        Assert.True(call.Body.GetProperty("signOutAllSessions").GetBoolean());
        Assert.False(call.Body.GetProperty("resetMfa").GetBoolean());
        Assert.Equal("Test Support", call.Body.GetProperty("requestedBy").GetString());

        // Revoke calls Kavanii with the same request id.
        var revoke = await staff.PostAsJsonAsync($"{url}/revoke", new { reason = "Owner asked" });
        Assert.Equal("revoked", (await Json(revoke)).GetProperty("state").GetString());
        Assert.Contains(Kavanii.ResetRevokes, x => x.Path.EndsWith($"/users/{s.UserId}/password-reset/{id}/revoke"));

        // Audited against the customer (so it's on the timeline), never with codes, links or the full email.
        var events = await Factory.WithDb(db => db.AuditEvents.AsNoTracking()
            .Where(e => e.Action.StartsWith("practice-access.") && e.Target!.Contains(s.Account.Id.ToString())).ToListAsync());
        Assert.True(events.Count >= 6);
        Assert.All(events, e =>
        {
            Assert.Matches(@"^ORG-\d{6} \(" + s.Account.Id + @"\)$", e.Target);
            Assert.DoesNotContain(code, e.Detail ?? "");
            Assert.DoesNotContain(s.Email, e.Detail ?? "");
            Assert.DoesNotContain("http", e.Detail ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("12345678901", (e.Detail ?? "").Replace(" ", ""));
        });
        Assert.Contains(events, e => e.Action == PracticeAccessAuditActions.LinkSent && e.Detail!.Contains("checks passed: name, abn-last3, email-code"));

        var detail = await Json(await staff.GetAsync($"/api/customers/{s.Account.Id}"));
        Assert.Contains(detail.GetProperty("timeline").EnumerateArray(),
            t => t.GetProperty("title").GetString()!.StartsWith("Password reset link sent by Kavanii"));
    }

    [Fact]
    public async Task Three_wrong_codes_lock_the_request()
    {
        var s = await Seed();
        var staff = await Factory.SignedInClient(StaffRole.Support);
        var id = await Start(staff, s);
        var url = $"/api/practice-access/requests/{id}";
        await staff.PostAsJsonAsync($"{url}/checks", new { nameOnAccount = true, abnLast3 = "901" });
        await staff.PostAsync($"{url}/send-code", null);
        var code = LastCode(s.Email);
        var wrong = code == "000000" ? "111111" : "000000";

        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync($"{url}/verify-code", new { code = wrong })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync($"{url}/verify-code", new { code = wrong })).StatusCode);
        Assert.Equal(HttpStatusCode.Locked, (await staff.PostAsJsonAsync($"{url}/verify-code", new { code = wrong })).StatusCode);

        var row = await Row(id);
        Assert.Equal(ResetStates.Locked, row.State);
        Assert.Null(row.EmailCodeHash);
        // The right code no longer helps, and nothing can be sent.
        Assert.Equal(HttpStatusCode.Locked, (await staff.PostAsJsonAsync($"{url}/verify-code", new { code })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PostAsync($"{url}/send-code", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PostAsJsonAsync($"{url}/reset", new { reason = "x" })).StatusCode);
        Assert.DoesNotContain(Kavanii.PasswordResets, x => x.Path.Contains(s.UserId.ToString()));
    }

    [Fact]
    public async Task Mfa_reset_needs_a_second_approver_who_is_not_the_requester()
    {
        var s = await Seed();
        var requester = await Factory.SignedInClient(StaffRole.Admin);
        var id = await Verified(requester, s);
        var url = $"/api/practice-access/requests/{id}";

        var reset = await Json(await requester.PostAsJsonAsync($"{url}/reset", new { reason = "Lost phone", resetMfa = true }));
        Assert.Equal("needs-approval", reset.GetProperty("state").GetString());
        Assert.False(reset.GetProperty("canApprove").GetBoolean());
        Assert.DoesNotContain(Kavanii.PasswordResets, x => x.Path.Contains(s.UserId.ToString()));

        // The requester can't approve their own request, even as an Admin; plain Support can't approve.
        Assert.Equal(HttpStatusCode.Forbidden, (await requester.PostAsync($"{url}/approve", null)).StatusCode);
        var support = await Factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"{url}/approve", null)).StatusCode);

        var lead = await Factory.SignedInClient(StaffRole.PlatformOwner);
        var approved = await lead.PostAsync($"{url}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var body = await Json(approved);
        Assert.Equal("sent", body.GetProperty("state").GetString());
        Assert.Equal("Test PlatformOwner", body.GetProperty("approvedByName").GetString());
        var call = Assert.Single(Kavanii.PasswordResets, x => x.Path.Contains(s.UserId.ToString()));
        Assert.True(call.Body.GetProperty("resetMfa").GetBoolean());
        Assert.Equal(id, call.Body.GetProperty("requestId").GetGuid());
    }

    [Fact]
    public async Task Email_change_needs_approval()
    {
        var s = await Seed();
        var staff = await Factory.SignedInClient(StaffRole.Support);
        var id = await Verified(staff, s);
        var url = $"/api/practice-access/requests/{id}";

        Assert.Equal(HttpStatusCode.BadRequest,
            (await staff.PostAsJsonAsync($"{url}/reset", new { reason = "New email", emailChanged = true, newEmail = "nope" })).StatusCode);
        var reset = await Json(await staff.PostAsJsonAsync($"{url}/reset",
            new { reason = "Practice changed domain", emailChanged = true, newEmail = "ada@newdomain.test" }));
        Assert.Equal("needs-approval", reset.GetProperty("state").GetString());
        Assert.Contains("Email changed", reset.GetProperty("approvalReasons").EnumerateArray().Select(x => x.GetString()));
        Assert.DoesNotContain("ada@newdomain.test", reset.ToString());

        var admin = await Factory.SignedInClient(StaffRole.Admin);
        Assert.Equal("sent", (await Json(await admin.PostAsync($"{url}/approve", null))).GetProperty("state").GetString());
        var call = Assert.Single(Kavanii.PasswordResets, x => x.Path.Contains(s.UserId.ToString()));
        Assert.Equal("ada@newdomain.test", call.Body.GetProperty("newEmail").GetString());
    }

    [Fact]
    public async Task Risk_flags_force_approval()
    {
        // Kavanii reports 3 failed sign-ins today.
        var s = await Seed(failedLogins: 3);
        var staff = await Factory.SignedInClient(StaffRole.Support);
        var id = await Verified(staff, s);
        var row = await Json(await staff.GetAsync($"/api/practice-access/requests/{id}"));
        Assert.True(row.GetProperty("suggestTeamLeadApproval").GetBoolean());
        Assert.Contains("failed-logins", row.GetProperty("riskFlags").EnumerateArray().Select(x => x.GetString()));
        var reset = await Json(await staff.PostAsJsonAsync($"/api/practice-access/requests/{id}/reset", new { reason = "Locked out" }));
        Assert.Equal("needs-approval", reset.GetProperty("state").GetString());

        // A call from a number not on the customer's contacts.
        var known = await Seed(contactPhone: "0412 345 678");
        var unknown = await Json(await staff.PostAsJsonAsync("/api/practice-access/requests",
            new { accountId = known.Account.Id, callRef = "CALL-1", callerPhone = "0499 999 999" }));
        Assert.Contains("unknown-caller", unknown.GetProperty("riskFlags").EnumerateArray().Select(x => x.GetString()));

        // The contact's own number (in +61 form) is no risk, and goes straight through.
        var id2 = await Verified(staff, known, callerPhone: "+61 412 345 678", callRef: "CALL-2");
        var plain = await Json(await staff.PostAsJsonAsync($"/api/practice-access/requests/{id2}/reset", new { reason = "Locked out" }));
        Assert.Equal(0, plain.GetProperty("riskFlags").GetArrayLength());
        Assert.Equal("sent", plain.GetProperty("state").GetString());
    }

    [Fact]
    public async Task Resend_makes_a_new_request_and_revokes_the_old_link_and_failures_can_be_retried()
    {
        var s = await Seed();
        var staff = await Factory.SignedInClient(StaffRole.Support);
        var id = await Verified(staff, s);

        Kavanii.ResetResults.Enqueue(HttpStatusCode.ServiceUnavailable);
        var failed = await staff.PostAsJsonAsync($"/api/practice-access/requests/{id}/reset", new { reason = "Locked out" });
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        Assert.Equal("failed", (await Json(failed)).GetProperty("state").GetString());

        var retried = await Json(await staff.PostAsync($"/api/practice-access/requests/{id}/retry", null));
        Assert.Equal("sent", retried.GetProperty("state").GetString());
        Assert.All(Kavanii.PasswordResets.Where(x => x.Path.Contains(s.UserId.ToString())),
            x => Assert.Equal(id, x.Body.GetProperty("requestId").GetGuid()));

        var resent = await Json(await staff.PostAsync($"/api/practice-access/requests/{id}/resend", null));
        var newId = resent.GetProperty("id").GetGuid();
        Assert.NotEqual(id, newId);
        Assert.Equal("sent", resent.GetProperty("state").GetString());
        Assert.Equal(id, resent.GetProperty("resendOfId").GetGuid());
        Assert.Contains(Kavanii.ResetRevokes, x => x.Path.EndsWith($"/password-reset/{id}/revoke"));
        Assert.Contains(Kavanii.PasswordResets, x => x.Body.GetProperty("requestId").GetGuid() == newId);
        var old = await Row(id);
        Assert.Equal(ResetStates.Revoked, old.State);
        Assert.Equal(newId, old.ReplacedById);
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PostAsync($"/api/practice-access/requests/{id}/resend", null)).StatusCode);
    }

    [Theory]
    [InlineData(StaffRole.Billing)]
    [InlineData(StaffRole.Sales)]
    [InlineData(StaffRole.Technical)]
    public async Task Other_roles_are_refused(StaffRole role)
    {
        var s = await Seed();
        var support = await Factory.SignedInClient(StaffRole.Support);
        var id = await Start(support, s);
        var staff = await Factory.SignedInClient(role);

        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync($"/api/practice-access/accounts/{s.Account.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await staff.PostAsJsonAsync("/api/practice-access/requests", new { accountId = s.Account.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync($"/api/practice-access/requests/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsync($"/api/practice-access/requests/{id}/send-code", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsync($"/api/practice-access/requests/{id}/approve", null)).StatusCode);
    }
}
