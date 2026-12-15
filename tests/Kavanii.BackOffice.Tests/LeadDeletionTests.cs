using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Visitors;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Delete a lead: Platform owners only, with what belongs to it, never a do-not-contact lead.</summary>
public sealed class LeadDeletionTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private async Task<Guid> LeadAsync(string status = LeadStatuses.New)
    {
        var id = Guid.NewGuid();
        var visitor = Guid.NewGuid();
        await factory.WithDb(async db =>
        {
            var now = DateTime.UtcNow;
            db.Set<Lead>().Add(new Lead
            {
                Id = id, PracticeName = $"Test Practice {id:N}", ContactEmail = $"t.{id:N}@clinic.example", Source = LeadSources.Manual,
                Status = status, CreatedUtc = now, UpdatedUtc = now,
            });
            db.Set<LeadEvent>().Add(new LeadEvent { LeadId = id, Kind = LeadEventKinds.Signal, Code = "reply", CreatedBy = "t", OccurredUtc = now });
            db.Set<WebVisitor>().Add(new WebVisitor { Id = visitor, Key = $"lead-{id:N}", LeadId = id });
            await db.SaveChangesAsync();
            return 0;
        });
        return id;
    }

    [Fact]
    public async Task A_platform_owner_deletes_a_lead_with_its_history_and_keeps_its_visits()
    {
        var id = await LeadAsync();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/marketing/leads/{id}")).StatusCode);

        Assert.False(await factory.WithDb(db => db.Set<Lead>().AnyAsync(l => l.Id == id)));
        Assert.False(await factory.WithDb(db => db.Set<LeadEvent>().AnyAsync(e => e.LeadId == id)));
        Assert.False(await factory.WithDb(db => db.Set<WebVisitor>().AnyAsync(v => v.LeadId == id)));
        Assert.True(await factory.WithDb(db => db.Set<WebVisitor>().AnyAsync(v => v.Key == $"lead-{id:N}" && v.LeadId == null)));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.DeleteAsync($"/api/marketing/leads/{id}")).StatusCode);
    }

    [Fact]
    public async Task A_do_not_contact_lead_is_kept()
    {
        var id = await LeadAsync(LeadStatuses.DoNotContact);
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync($"/api/marketing/leads/{id}")).StatusCode);
        Assert.True(await factory.WithDb(db => db.Set<Lead>().AnyAsync(l => l.Id == id)));
    }

    [Theory]
    [InlineData(StaffRole.Admin)]
    [InlineData(StaffRole.Marketing)]
    [InlineData(StaffRole.Sales)]
    public async Task Others_cannot_delete_leads(StaffRole role)
    {
        var id = await LeadAsync();
        var client = await factory.SignedInClient(role);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"/api/marketing/leads/{id}")).StatusCode);
        Assert.True(await factory.WithDb(db => db.Set<Lead>().AnyAsync(l => l.Id == id)));
    }

    [Fact]
    public void Only_the_platform_owner_role_has_it_by_default()
    {
        Assert.Contains(Perms.LeadsDelete, Perms.Defaults(StaffRole.PlatformOwner));
        Assert.DoesNotContain(Perms.LeadsDelete, Perms.Defaults(StaffRole.Admin));
        Assert.Contains(Perms.MarketingView, Perms.Closure([Perms.LeadsDelete]));
    }
}
