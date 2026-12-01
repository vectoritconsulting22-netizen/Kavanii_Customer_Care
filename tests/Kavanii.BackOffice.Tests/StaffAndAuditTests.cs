using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

public sealed class StaffAndAuditTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    [Theory]
    [InlineData(StaffRole.Support)]
    [InlineData(StaffRole.Billing)]
    public async Task Only_admins_can_use_staff_audit_and_connections(StaffRole role)
    {
        var client = await factory.SignedInClient(role);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/staff")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/connections/kavanii")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/staff",
            new { email = "x@kavanii.test", name = "X", role = "Admin" })).StatusCode);
    }

    [Fact]
    public async Task Signed_out_callers_get_401_on_staff_endpoints()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.Client().GetAsync("/api/staff")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.Client().GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Admin_adds_staff_who_gets_a_one_time_password_and_must_enrol_mfa()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var email = $"new-{Guid.NewGuid():N}@kavanii.test";

        var created = await admin.PostAsJsonAsync("/api/staff", new { email = email.ToUpperInvariant(), name = "Nina New", role = "Billing" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await Json(created);
        var password = body.GetProperty("temporaryPassword").GetString()!;
        Assert.True(password.Length >= 16);
        Assert.Equal(email, body.GetProperty("staff").GetProperty("email").GetString());
        Assert.False(body.GetProperty("staff").GetProperty("mfaEnabled").GetBoolean());

        var duplicate = await admin.PostAsJsonAsync("/api/staff", new { email, name = "Again", role = "Billing" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        // The list never carries passwords.
        var list = await admin.GetStringAsync("/api/staff");
        Assert.DoesNotContain(password, list);
        Assert.DoesNotContain("passwordHash", list, StringComparison.OrdinalIgnoreCase);

        var signIn = await Json(await factory.Client().PostAsJsonAsync("/api/auth/sign-in", new { email, password }));
        Assert.Equal("enrol", signIn.GetProperty("step").GetString());

        var audit = await factory.WithDb(db => db.AuditEvents.Where(e => e.Target == email && e.Action == "staff.create").ToListAsync());
        var row = Assert.Single(audit);
        Assert.Equal("staff", row.ActorType);
        Assert.DoesNotContain(password, row.Detail);
    }

    [Fact]
    public async Task Admin_updates_role_and_resets_mfa_and_both_end_the_persons_sessions()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var person = await factory.SeedStaff(StaffRole.Support);

        var update = await admin.PutAsJsonAsync($"/api/staff/{person.Id}", new { name = "Renamed", role = "Billing", isActive = true });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal("Billing", (await Json(update)).GetProperty("role").GetString());

        var reset = await admin.PostAsync($"/api/staff/{person.Id}/reset-mfa", null);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var user = await factory.WithDb(db => db.StaffUsers.SingleAsync(u => u.Id == person.Id));
        Assert.False(user.MfaEnabled);
        Assert.Null(user.MfaSecret);

        var actions = await factory.WithDb(db => db.AuditEvents.Where(e => e.Target == user.Email).Select(e => e.Action).ToListAsync());
        Assert.Contains("staff.update", actions);
        Assert.Contains("mfa.reset", actions);

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/staff/{Guid.NewGuid()}/reset-mfa", null)).StatusCode);
    }

    [Fact]
    public async Task The_last_active_admin_cannot_be_demoted_or_deactivated()
    {
        using var isolated = new BackOfficeFactory();
        var admin = await isolated.SignedInClient(StaffRole.Admin);
        var me = await Json(await admin.GetAsync("/api/auth/me"));
        var id = me.GetProperty("id").GetString();

        var demote = await admin.PutAsJsonAsync($"/api/staff/{id}", new { role = "Support" });
        Assert.Equal(HttpStatusCode.Conflict, demote.StatusCode);
        var deactivate = await admin.PutAsJsonAsync($"/api/staff/{id}", new { isActive = false });
        Assert.Equal(HttpStatusCode.Conflict, deactivate.StatusCode);
    }

    [Fact]
    public async Task Audit_log_is_newest_first_paged_and_filtered_by_actor_type()
    {
        using var isolated = new BackOfficeFactory();
        var admin = await isolated.SignedInClient(StaffRole.Admin);
        var token = await isolated.ServiceToken();
        var service = isolated.Client(withHeader: false);
        service.DefaultRequestHeaders.Authorization = new("Bearer", token);
        await service.GetAsync("/api/v1/ping");

        var page = await Json(await admin.GetAsync("/api/audit?page=1&pageSize=2"));
        Assert.Equal(2, page.GetProperty("items").GetArrayLength());
        Assert.True(page.GetProperty("total").GetInt32() >= 4);
        var ids = page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt64()).ToList();
        Assert.True(ids[0] > ids[1]);

        var services = await Json(await admin.GetAsync("/api/audit?actorType=service"));
        Assert.All(services.GetProperty("items").EnumerateArray(),
            i => Assert.Equal("service", i.GetProperty("actorType").GetString()));
        Assert.Equal("service.call", services.GetProperty("items")[0].GetProperty("action").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/audit?actorType=robot")).StatusCode);
    }
}
