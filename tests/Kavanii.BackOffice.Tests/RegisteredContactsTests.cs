using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>The owners a practice registered with in Kavanii become its first business contacts.</summary>
public sealed class RegisteredContactsTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static BackOfficeFactory WithKavanii(StubKavanii kavanii)
    {
        var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        return factory;
    }

    [Fact]
    public async Task Opening_contacts_fills_an_empty_customer_with_its_registered_owners_once()
    {
        var kavanii = new StubKavanii();
        await using var factory = WithKavanii(kavanii);
        var account = await factory.SeedAccount(a => a.Status = BillingStatuses.Trial);
        kavanii.Practices.Add(new StubKavanii.Practice(account.PracticeId, account.PracticeName, account.Status));
        kavanii.SummaryOwners[account.PracticeId] = [("Santha Getwell", "Santha@Getwell.test"), ("", "second@getwell.test")];
        var staff = await factory.SignedInClient(StaffRole.Support);
        var url = $"/api/customers/{account.Id}/contacts";

        var items = (await Json(await staff.GetAsync(url))).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        var first = items.Single(i => i.GetProperty("email").GetString() == "santha@getwell.test");
        Assert.Equal("Santha Getwell", first.GetProperty("name").GetString());
        Assert.Equal(ContactRoles.Owner, first.GetProperty("role").GetString());
        Assert.True(first.GetProperty("isPrimary").GetBoolean());
        var second = items.Single(i => i.GetProperty("email").GetString() == "second@getwell.test");
        Assert.Equal("second@getwell.test", second.GetProperty("name").GetString()); // no name registered: the email
        Assert.False(second.GetProperty("isPrimary").GetBoolean());

        // Opening it again adds nothing.
        Assert.Equal(2, (await Json(await staff.GetAsync(url))).GetProperty("items").GetArrayLength());

        // An owner staff archived isn't brought back by the hourly sync.
        var archived = first.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await staff.PostAsync($"{url}/{archived}/archive", null)).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TrialActivitySync>().RunAsync(CancellationToken.None);
        }
        var all = await factory.WithDb(db => db.Set<CustomerContact>().AsNoTracking()
            .Where(c => c.AccountId == account.Id).ToListAsync());
        Assert.Equal(2, all.Count);
        Assert.True(all.Single(c => c.Id == archived).IsArchived);
    }

    [Fact]
    public async Task The_trial_sync_adds_registered_owners_to_a_customer_with_staff_contacts_without_a_second_primary()
    {
        var kavanii = new StubKavanii();
        await using var factory = WithKavanii(kavanii);
        var account = await factory.SeedAccount(a => a.Status = BillingStatuses.Trial);
        kavanii.Practices.Add(new StubKavanii.Practice(account.PracticeId, account.PracticeName, account.Status));
        kavanii.SummaryOwners[account.PracticeId] = [("Olive Owner", "owner@practice.test")];
        var staff = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.OK, (await staff.PostAsJsonAsync($"/api/customers/{account.Id}/contacts",
            new { name = "Pat Manager", email = "pat@practice.test", role = "practice-manager" })).StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TrialActivitySync>().RunAsync(CancellationToken.None);
        }

        var all = await factory.WithDb(db => db.Set<CustomerContact>().AsNoTracking()
            .Where(c => c.AccountId == account.Id).ToListAsync());
        Assert.Equal(2, all.Count);
        var owner = all.Single(c => c.Email == "owner@practice.test");
        Assert.Equal(ContactRoles.Owner, owner.Role);
        Assert.False(owner.IsPrimary);
        Assert.True(all.Single(c => c.Email == "pat@practice.test").IsPrimary);
    }
}
