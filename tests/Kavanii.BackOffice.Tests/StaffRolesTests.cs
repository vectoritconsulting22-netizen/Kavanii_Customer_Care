using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

public sealed class StaffRolesTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static string Unique(string name) => $"{name} {Guid.NewGuid():N}"[..Math.Min(60, name.Length + 33)];

    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(a => a.GetString()!).ToArray();

    private static async Task<JsonElement> NewRole(HttpClient admin, string name, params string[] permissions)
    {
        var r = await admin.PostAsJsonAsync("/api/staff/roles", new { name, description = "Test role", permissions });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await Json(r);
    }

    /// <summary>Seeds someone, gives them <paramref name="roleId"/> as an Admin would, then signs them in.</summary>
    private async Task<(HttpClient Client, Guid Id)> SignedInWithRole(HttpClient admin, Guid roleId)
    {
        var staff = await factory.SeedStaff(StaffRole.Support);
        var put = await admin.PutAsJsonAsync($"/api/staff/{staff.Id}", new { roleId });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var client = factory.Client();
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = staff.Password });
        step.EnsureSuccessStatusCode();
        var token = (await Json(step)).GetProperty("mfaToken").GetString();
        (await client.PostAsJsonAsync("/api/auth/mfa",
            new { mfaToken = token, code = Totp.ComputeAt(staff.Secret, DateTimeOffset.UtcNow) })).EnsureSuccessStatusCode();
        return (client, staff.Id);
    }

    [Fact]
    public void Standard_roles_need_nothing_they_dont_have_and_every_permission_is_used()
    {
        foreach (var role in Enum.GetValues<StaffRole>())
        {
            var d = Perms.Defaults(role);
            Assert.Equal(d, Perms.Closure(d));
        }

        Assert.Equal(Perms.All.Count, Perms.All.Distinct().Count());
        Assert.Contains(Perms.PricesEdit, Perms.Defaults(StaffRole.PlatformOwner));
        Assert.DoesNotContain(Perms.PricesEdit, Perms.Defaults(StaffRole.Admin));
    }

    [Fact]
    public async Task Catalogue_and_standard_roles_are_listed_for_people_who_can_see_roles()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var body = await Json(await admin.GetAsync("/api/staff/roles"));

        var areas = body.GetProperty("catalogue").GetProperty("areas").EnumerateArray().ToList();
        Assert.Contains(areas, a => a.GetProperty("key").GetString() == "support");
        var names = body.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("name").GetString()).ToList();
        Assert.Contains("Admin", names);
        Assert.Contains("Support team", names);
        Assert.Contains("Marketing team", names);
        var support = body.GetProperty("roles").EnumerateArray().First(r => r.GetProperty("name").GetString() == "Support team");
        Assert.True(support.GetProperty("isBuiltIn").GetBoolean());
        Assert.Contains(Perms.TicketsEdit, Strings(support.GetProperty("permissions")));

        var supportClient = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await supportClient.GetAsync("/api/staff/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await supportClient.PostAsJsonAsync("/api/staff/roles",
            new { name = "Sneaky", permissions = new[] { Perms.StaffEdit } })).StatusCode);
    }

    [Fact]
    public async Task Me_lists_permissions_and_existing_staff_get_their_standard_role()
    {
        var seeded = await factory.SeedStaff(StaffRole.Marketing);
        var user = await factory.WithDb(db => db.StaffUsers.AsNoTracking().SingleAsync(u => u.Id == seeded.Id));
        Assert.Equal(StaffRoleDefinition.BuiltInId(StaffRole.Marketing), user.RoleDefinitionId);
        Assert.Equal(Perms.Encode(Perms.Defaults(StaffRole.Marketing)), user.Permissions);

        var client = await factory.SignedInClient(StaffRole.Billing);
        var me = await Json(await client.GetAsync("/api/auth/me"));
        Assert.Contains(Perms.BillingEdit, Strings(me.GetProperty("permissions")));
        Assert.DoesNotContain(Perms.StaffView, Strings(me.GetProperty("permissions")));
    }

    [Fact]
    public async Task A_role_with_ticket_view_only_can_read_tickets_but_not_reply()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var role = await NewRole(admin, Unique("Desk viewer"), Perms.TicketsView);
        var (client, _) = await SignedInWithRole(admin, role.GetProperty("id").GetGuid());

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/support/tickets")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/support/tickets/{Guid.NewGuid()}/replies",
            new { body = "Hello" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/marketing/leads")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/billing/accounts")).StatusCode);
    }

    [Fact]
    public async Task Turning_on_edit_also_turns_on_what_it_needs_and_applies_without_signing_in_again()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var role = await NewRole(admin, Unique("Growing"), Perms.KnowledgePublishedView);
        var roleId = role.GetProperty("id").GetGuid();
        var (client, _) = await SignedInWithRole(admin, roleId);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/marketing/leads")).StatusCode);

        var put = await admin.PutAsJsonAsync($"/api/staff/roles/{roleId}/permissions",
            new { permissions = new[] { Perms.KnowledgePublishedView, Perms.MarketingEdit } });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var body = await Json(put);
        var also = Strings(body.GetProperty("alsoTurnedOn"));
        Assert.Contains(Perms.MarketingView, also);
        Assert.Contains(Perms.CustomersView, also);

        // Same session, no new sign-in: the new permissions apply on the next request.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/marketing/leads")).StatusCode);

        // And taking them away applies straight away too.
        (await admin.PutAsJsonAsync($"/api/staff/roles/{roleId}/permissions",
            new { permissions = new[] { Perms.KnowledgePublishedView } })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/marketing/leads")).StatusCode);

        var history = await Json(await admin.GetAsync($"/api/staff/roles/{roleId}/history"));
        var details = history.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("detail").GetString()).ToList();
        Assert.Contains(details, d => d!.Contains("Turned on") && d.Contains("Marketing"));
        Assert.Contains(details, d => d!.Contains("Turned off"));
    }

    [Fact]
    public async Task Standard_roles_can_be_changed_and_reset_but_admin_keeps_staff_and_roles()
    {
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var billingId = StaffRoleDefinition.BuiltInId(StaffRole.Billing);
        var standard = Perms.Defaults(StaffRole.Billing);

        var changed = await owner.PutAsJsonAsync($"/api/staff/roles/{billingId}/permissions",
            new { permissions = standard.Where(p => p != Perms.ForecastEdit).ToArray() });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.True((await Json(changed)).GetProperty("role").GetProperty("modified").GetBoolean());

        var reset = await owner.PostAsync($"/api/staff/roles/{billingId}/reset", null);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var role = (await Json(reset)).GetProperty("role");
        Assert.False(role.GetProperty("modified").GetBoolean());
        Assert.Equal(standard, Strings(role.GetProperty("permissions")));

        var adminId = StaffRoleDefinition.BuiltInId(StaffRole.Admin);
        var locked = await owner.PutAsJsonAsync($"/api/staff/roles/{adminId}/permissions",
            new { permissions = Perms.Defaults(StaffRole.Admin).Where(p => p != Perms.RolesEdit).ToArray() });
        Assert.Equal(HttpStatusCode.BadRequest, locked.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.DeleteAsync($"/api/staff/roles/{adminId}")).StatusCode);
    }

    [Fact]
    public async Task Nobody_can_give_permissions_they_dont_have()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var r = await admin.PostAsJsonAsync("/api/staff/roles",
            new { name = Unique("Pricer"), permissions = new[] { Perms.PricesEdit } });
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

        var role = await NewRole(admin, Unique("Plain"), Perms.TicketsView);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync(
            $"/api/staff/roles/{role.GetProperty("id").GetGuid()}/permissions",
            new { permissions = new[] { Perms.TicketsView, Perms.SelfApprove } })).StatusCode);

        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/staff/roles",
            new { name = Unique("Co-owner"), permissions = new[] { Perms.PricesEdit } })).StatusCode);
    }

    [Fact]
    public async Task Roles_are_validated_copied_and_removed_only_when_unused()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/staff/roles",
            new { name = "Bad", permissions = new[] { "wizard:cast" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/staff/roles",
            new { name = "", permissions = Array.Empty<string>() })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/staff/roles",
            new { name = "support TEAM" })).StatusCode);

        var copy = await admin.PostAsJsonAsync("/api/staff/roles",
            new { name = Unique("Support lead"), copyFromId = StaffRoleDefinition.BuiltInId(StaffRole.Support) });
        Assert.Equal(HttpStatusCode.Created, copy.StatusCode);
        Assert.Equal(Perms.Defaults(StaffRole.Support), Strings((await Json(copy)).GetProperty("permissions")));

        var used = await NewRole(admin, Unique("Used"), Perms.TicketsView);
        var (_, memberId) = await SignedInWithRole(admin, used.GetProperty("id").GetGuid());
        var detail = await Json(await admin.GetAsync($"/api/staff/roles/{used.GetProperty("id").GetGuid()}"));
        Assert.Contains(detail.GetProperty("members").EnumerateArray(), m => m.GetProperty("id").GetGuid() == memberId);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/staff/roles/{used.GetProperty("id").GetGuid()}")).StatusCode);

        var unused = await NewRole(admin, Unique("Unused"), Perms.TicketsView);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/staff/roles/{unused.GetProperty("id").GetGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Admin_creates_a_user_with_a_defined_role()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var name = Unique("Campaigns");
        var role = await NewRole(admin, name, Perms.MarketingEdit);
        var email = $"role-{Guid.NewGuid():N}@kavanii.test";

        var created = await admin.PostAsJsonAsync("/api/staff",
            new { email, name = "Rosa Role", roleId = role.GetProperty("id").GetGuid() });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var staff = (await Json(created)).GetProperty("staff");
        Assert.Equal(name, staff.GetProperty("roleName").GetString());
        Assert.Equal("Marketing", staff.GetProperty("role").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/staff",
            new { email = $"x-{Guid.NewGuid():N}@kavanii.test", name = "X", roleId = Guid.NewGuid() })).StatusCode);
    }
}
