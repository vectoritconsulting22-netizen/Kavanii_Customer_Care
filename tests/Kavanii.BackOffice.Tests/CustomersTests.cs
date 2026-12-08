using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Customers and Customer 360: org numbers, contacts, notes, profile, phone lookup and who can see them.</summary>
public sealed class CustomersTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    private static string NewMobile() => "04" + Random.Shared.Next(10_000_000, 99_999_999);

    [Fact]
    public async Task Org_numbers_are_given_once_and_are_unique()
    {
        var accounts = new List<Guid>();
        for (var i = 0; i < 4; i++) accounts.Add((await factory.SeedAccount()).Id);
        var staff = await factory.SignedInClient(StaffRole.Sales);

        // Several requests at once: the list and each account opened.
        var calls = accounts.Select(id => staff.GetAsync($"/api/customers/{id}"))
            .Append(staff.GetAsync("/api/customers")).Append(staff.GetAsync("/api/customers?page=2")).ToList();
        foreach (var r in await Task.WhenAll(calls)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);

        var numbers = await factory.WithDb(db => db.BillingAccounts.AsNoTracking().Select(a => a.OrgNumber).ToListAsync());
        Assert.All(numbers, n => Assert.True(n >= OrgNumberAssigner.First));
        Assert.Equal(numbers.Count, numbers.Distinct().Count());

        var first = await Json(await staff.GetAsync($"/api/customers/{accounts[0]}"));
        var number = first.GetProperty("orgNumber").GetInt64();
        Assert.Equal($"ORG-{number:D6}", first.GetProperty("orgNumberText").GetString());

        // Opening it again (and listing again) never changes it.
        await staff.GetAsync("/api/customers");
        var again = await Json(await staff.GetAsync($"/api/customers/{accounts[0]}"));
        Assert.Equal(number, again.GetProperty("orgNumber").GetInt64());

        // Found by its ORG number.
        var found = await Json(await staff.GetAsync($"/api/customers?search=ORG-{number:D6}"));
        Assert.Contains(found.GetProperty("items").EnumerateArray(), r => r.GetProperty("id").GetGuid() == accounts[0]);
    }

    [Fact]
    public async Task Contacts_can_be_added_changed_and_archived_with_one_primary()
    {
        var account = await factory.SeedAccount();
        var staff = await factory.SignedInClient(StaffRole.Support);
        var url = $"/api/customers/{account.Id}/contacts";

        Assert.Equal(HttpStatusCode.BadRequest,
            (await staff.PostAsJsonAsync(url, new { name = "Ann", email = "not an email" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await staff.PostAsJsonAsync(url, new { name = "Ann", role = "patient" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync(url, new { name = "" })).StatusCode);

        // The first contact becomes primary by itself.
        var ann = await Json(await staff.PostAsJsonAsync(url,
            new { name = "Ann Owner", email = "Ann@CityPhysio.test", phone = NewMobile(), role = "owner" }));
        Assert.True(ann.GetProperty("isPrimary").GetBoolean());
        Assert.Equal("ann@cityphysio.test", ann.GetProperty("email").GetString());
        Assert.Equal("Owner", ann.GetProperty("roleLabel").GetString());

        // Found by contact email (archived contacts aren't searched).
        var found = await Json(await staff.GetAsync("/api/customers?search=cityphysio.test"));
        Assert.Contains(found.GetProperty("items").EnumerateArray(), r => r.GetProperty("id").GetGuid() == account.Id);

        var bob = await Json(await staff.PostAsJsonAsync(url,
            new { name = "Bob Manager", role = "practice-manager", isPrimary = true }));
        Assert.True(bob.GetProperty("isPrimary").GetBoolean());
        await AssertPrimary(bob.GetProperty("id").GetGuid());

        // Making Ann primary again moves it back.
        var annId = ann.GetProperty("id").GetGuid();
        var changed = await Json(await staff.PutAsJsonAsync($"{url}/{annId}",
            new { name = "Ann Smith", email = "ann@cityphysio.test", role = "owner", isPrimary = true, notes = "Prefers email." }));
        Assert.Equal("Ann Smith", changed.GetProperty("name").GetString());
        await AssertPrimary(annId);

        // Archive instead of delete: gone from the list, kept with ?archived=true, and no longer primary.
        var archived = await Json(await staff.PostAsync($"{url}/{annId}/archive", null));
        Assert.True(archived.GetProperty("isArchived").GetBoolean());
        Assert.False(archived.GetProperty("isPrimary").GetBoolean());
        var active = await Json(await staff.GetAsync(url));
        Assert.DoesNotContain(active.GetProperty("items").EnumerateArray(), c => c.GetProperty("id").GetGuid() == annId);
        var all = await Json(await staff.GetAsync($"{url}?archived=true"));
        Assert.Contains(all.GetProperty("items").EnumerateArray(), c => c.GetProperty("id").GetGuid() == annId);
        Assert.Equal(HttpStatusCode.Conflict,
            (await staff.PutAsJsonAsync($"{url}/{annId}", new { name = "Ann" })).StatusCode);

        // The 360 shows the contacts, and the contact changes are on the timeline.
        var detail = await Json(await staff.GetAsync($"/api/customers/{account.Id}"));
        Assert.Single(detail.GetProperty("contacts").EnumerateArray());
        var kinds = detail.GetProperty("timeline").EnumerateArray().Select(t => t.GetProperty("kind").GetString()).ToList();
        Assert.Equal(4, kinds.Count(k => k == "contact"));


        async Task AssertPrimary(Guid expected)
        {
            var primaries = await factory.WithDb(db => db.Set<CustomerContact>().AsNoTracking()
                .Where(c => c.AccountId == account.Id && c.IsPrimary).Select(c => c.Id).ToListAsync());
            Assert.Equal([expected], primaries);
        }
    }

    [Theory]
    [InlineData("+61 4{0}", "04{0}")]
    [InlineData("04{0}", "+61 4{0}")]
    [InlineData("0061 4{0}", "(04) {0}")]
    public async Task Phone_lookup_matches_plus_61_and_04_forms(string saved, string asked)
    {
        var rest = Random.Shared.Next(10_000_000, 99_999_999).ToString();
        var account = await factory.SeedAccount();
        var staff = await factory.SignedInClient(StaffRole.Billing);
        (await staff.PostAsJsonAsync($"/api/customers/{account.Id}/contacts",
            new { name = "Front desk", phone = string.Format(saved, rest), role = "other" })).EnsureSuccessStatusCode();

        var result = await Json(await staff.GetAsync($"/api/customers/lookup?phone={Uri.EscapeDataString(string.Format(asked, rest))}"));
        var match = Assert.Single(result.GetProperty("items").EnumerateArray());
        Assert.Equal(account.Id, match.GetProperty("id").GetGuid());
        Assert.StartsWith("ORG-", match.GetProperty("orgNumberText").GetString());
        Assert.Equal("Front desk", match.GetProperty("contactName").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await staff.GetAsync("/api/customers/lookup?phone=12")).StatusCode);
        Assert.Equal("04" + rest, PhoneNumbers.Normalise(string.Format(saved, rest)));
    }

    [Fact]
    public async Task Open_tickets_show_on_the_list_and_the_360()
    {
        var account = await factory.SeedAccount();
        var kavanii = await factory.SupportServiceClient(Guid.NewGuid());
        (await kavanii.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/tickets", SupportServiceApiTests.NewTicket()))
            .EnsureSuccessStatusCode();
        var staff = await factory.SignedInClient(StaffRole.Admin);

        var list = await Json(await staff.GetAsync($"/api/customers?search={Uri.EscapeDataString(account.PracticeName)}"));
        var row = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(1, row.GetProperty("openTickets").GetInt32());

        var detail = await Json(await staff.GetAsync($"/api/customers/{account.Id}"));
        Assert.Equal(1, detail.GetProperty("support").GetProperty("openTickets").GetInt32());
        Assert.Contains(detail.GetProperty("timeline").EnumerateArray(), t => t.GetProperty("kind").GetString() == "ticket");
    }

    [Fact]
    public async Task Profile_sets_specialty_locations_and_an_eligible_account_manager()
    {
        var account = await factory.SeedAccount();
        var staff = await factory.SignedInClient(StaffRole.Sales);
        var url = $"/api/customers/{account.Id}/profile";
        var technical = await factory.SeedStaff(StaffRole.Technical);
        var manager = await factory.SeedStaff(StaffRole.Support);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await staff.PostAsJsonAsync(url, new { specialty = "Physiotherapy", accountManagerId = technical.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await staff.PostAsJsonAsync(url, new { specialty = "Physiotherapy", accountManagerId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync(url, new { locations = -1 })).StatusCode);

        var saved = await Json(await staff.PostAsJsonAsync(url,
            new { specialty = "Physiotherapy", locations = 3, accountManagerId = manager.Id }));
        Assert.Equal("Physiotherapy", saved.GetProperty("specialty").GetString());
        Assert.Equal(3, saved.GetProperty("locations").GetInt32());
        Assert.Equal(manager.Id, saved.GetProperty("accountManager").GetProperty("id").GetGuid());

        var byManager = await Json(await staff.GetAsync($"/api/customers?manager={manager.Id}&specialty=physiotherapy"));
        var row = Assert.Single(byManager.GetProperty("items").EnumerateArray());
        Assert.Equal("Test Support", row.GetProperty("accountManagerName").GetString());

        var options = await Json(await staff.GetAsync("/api/customers/options"));
        var managers = options.GetProperty("managers").EnumerateArray().Select(m => m.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(manager.Id, managers);
        Assert.DoesNotContain(technical.Id, managers);
    }

    [Fact]
    public async Task List_counts_each_status_and_sorts()
    {
        var manager = await factory.SeedStaff(StaffRole.Support);
        var ids = new List<Guid>();
        foreach (var (name, status) in new[] { ("Zeta Dental", "active"), ("Alpha Physio", "past_due"), ("Mid Clinic", "active") })
            ids.Add((await factory.SeedAccount(a =>
            {
                a.PracticeName = name;
                a.Status = status;
                a.AccountManagerId = manager.Id;
            })).Id);
        var staff = await factory.SignedInClient(StaffRole.Sales);

        // The counts follow the other filters but not the status filter, so every chip can show its number.
        var active = await Json(await staff.GetAsync($"/api/customers?manager={manager.Id}&status=active&sort=-name"));
        Assert.Equal(2, active.GetProperty("total").GetInt32());
        var counts = active.GetProperty("statusCounts");
        Assert.Equal(2, counts.GetProperty("active").GetInt32());
        Assert.Equal(1, counts.GetProperty("past_due").GetInt32());
        Assert.Equal(0, counts.GetProperty("trial").GetInt32());
        Assert.Equal(["Zeta Dental", "Mid Clinic"],
            active.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("name").GetString()!).ToArray());

        var byName = await Json(await staff.GetAsync($"/api/customers?manager={manager.Id}&sort=name"));
        Assert.Equal(["Alpha Physio", "Mid Clinic", "Zeta Dental"],
            byName.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("name").GetString()!).ToArray());

        Assert.Equal(HttpStatusCode.BadRequest, (await staff.GetAsync("/api/customers?sort=price")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/api/customers?sort=tickets")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/api/customers?sort=newest")).StatusCode);
    }

    [Fact]
    public async Task List_groups_by_status_in_tile_order_and_sorts_within_each_group()
    {
        var manager = await factory.SeedStaff(StaffRole.Support);
        foreach (var (name, status) in new[]
                 {
                     ("Bravo Ended", "trial_expired"), ("Alpha Trial", "trial"), ("Zulu Paying", "active"),
                     ("Echo Overdue", "past_due"), ("Charlie Trial", "trial"), ("Able Paying", "active"),
                 })
            await factory.SeedAccount(a =>
            {
                a.PracticeName = name;
                a.Status = status;
                a.AccountManagerId = manager.Id;
            });
        var staff = await factory.SignedInClient(StaffRole.Sales);

        string[] Names(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("name").GetString()!).ToArray();

        Assert.Equal(["Able Paying", "Zulu Paying", "Alpha Trial", "Charlie Trial", "Echo Overdue", "Bravo Ended"],
            Names(await Json(await staff.GetAsync($"/api/customers?manager={manager.Id}&group=status&sort=name"))));
        Assert.Equal(["Zulu Paying", "Able Paying", "Charlie Trial", "Alpha Trial", "Echo Overdue", "Bravo Ended"],
            Names(await Json(await staff.GetAsync($"/api/customers?manager={manager.Id}&group=status&sort=-name"))));
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync($"/api/customers?manager={manager.Id}&group=status&sort=tickets")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.GetAsync("/api/customers?group=plan")).StatusCode);
    }

    [Fact]
    public async Task Technical_staff_get_403()
    {
        var account = await factory.SeedAccount();
        var technical = await factory.SignedInClient(StaffRole.Technical);
        Assert.Equal(HttpStatusCode.Forbidden, (await technical.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await technical.GetAsync($"/api/customers/{account.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await technical.GetAsync("/api/customers/lookup?phone=0412345678")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await technical.PostAsJsonAsync($"/api/customers/{account.Id}/notes", new { text = "Hi" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await technical.PostAsJsonAsync($"/api/customers/{account.Id}/contacts", new { name = "Ann" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await technical.PostAsJsonAsync($"/api/customers/{account.Id}/profile", new { specialty = "Podiatry" })).StatusCode);
    }

    [Fact]
    public async Task Notes_are_kept_but_their_text_never_reaches_the_audit_log()
    {
        var account = await factory.SeedAccount();
        var staff = await factory.SignedInClient(StaffRole.Billing);
        var url = $"/api/customers/{account.Id}/notes";
        const string text = "Owner mentioned they're thinking of moving to another system: call back Friday.";

        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync(url, new { text = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await staff.PostAsJsonAsync(url, new { text = new string('x', CustomerEndpoints.MaxNote + 1) })).StatusCode);

        var note = await Json(await staff.PostAsJsonAsync(url, new { text }));
        Assert.Equal(text, note.GetProperty("text").GetString());
        Assert.Equal("Test Billing", note.GetProperty("staffName").GetString());

        var list = await Json(await staff.GetAsync(url));
        Assert.Equal(text, Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("text").GetString());

        var detail = await Json(await staff.GetAsync($"/api/customers/{account.Id}"));
        var onTimeline = Assert.Single(detail.GetProperty("timeline").EnumerateArray(),
            t => t.GetProperty("kind").GetString() == "note");
        Assert.Equal(text, onTimeline.GetProperty("detail").GetString());

        var rows = await factory.WithDb(db => db.AuditEvents.AsNoTracking()
            .Where(e => e.Action == CustomerAuditActions.NoteAdd && e.Target!.Contains(account.Id.ToString())).ToListAsync());
        var row = Assert.Single(rows);
        Assert.StartsWith("ORG-", row.Target);
        Assert.DoesNotContain("Friday", row.Detail ?? "");
        Assert.False(await factory.WithDb(db => db.AuditEvents.AnyAsync(e =>
            (e.Detail != null && e.Detail.Contains("call back Friday")) || (e.Target != null && e.Target.Contains("call back Friday")))));
    }

    [Fact]
    public async Task An_unknown_customer_is_404()
    {
        var staff = await factory.SignedInClient(StaffRole.Admin);
        Assert.Equal(HttpStatusCode.NotFound, (await staff.GetAsync($"/api/customers/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await staff.PostAsJsonAsync($"/api/customers/{Guid.NewGuid()}/notes", new { text = "Hi" })).StatusCode);
    }
}
