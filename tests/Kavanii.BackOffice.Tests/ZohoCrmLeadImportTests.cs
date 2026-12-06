using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Zoho CRM is retired: its leads come into the pipeline from a CSV export, merged, customers skipped, no consent assumed.</summary>
public sealed class ZohoCrmLeadImportTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task Zoho_crm_leads_come_in_once_customers_are_skipped_and_opt_outs_become_do_not_contact()
    {
        using var factory = new BackOfficeFactory();
        await factory.SeedAccount(a => { a.PracticeName = "Already A Customer Physio"; a.Status = BillingStatuses.Active; });
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var csv = "Record Id,Company,First Name,Last Name,Email,Phone,Lead Status,City,State,Zip Code,Email Opt Out,Description\n" +
                  $"z1,North Podiatry {tag},Ada,Lovelace,ada.{tag}@north.example.test,03 9000 1111,Contacted,Carlton,VIC,3053,false,Asked about telehealth\n" +
                  $"z2,South Chiro {tag},Grace,Hopper,grace.{tag}@south.example.test,,Junk Lead,,,,true,\n" +
                  $"z3,North Podiatry {tag},Ada,Lovelace,ada.{tag}@north.example.test,,Contacted,,,,false,\n" +
                  "z4,Already A Customer Physio,Sam,Lee,,,Not Contacted,,,,false,\n" +
                  $"z5,No Contact Details {tag},,,,,Not Contacted,,,,false,\n";

        var preview = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads/import-zoho", new { csv, preview = true }));
        Assert.Equal(2, preview.GetProperty("added").GetInt32());
        Assert.Equal(0, await factory.WithDb(db => db.Set<Lead>().CountAsync(l => l.PracticeName.Contains(tag))));

        var saved = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads/import-zoho", new { csv, preview = false }));
        Assert.Equal(2, saved.GetProperty("added").GetInt32());
        Assert.Equal(1, saved.GetProperty("customers").GetInt32());
        Assert.Equal(2, saved.GetProperty("skipped").GetInt32()); // the repeated row and the one with no email or phone
        var leads = await factory.WithDb(db => db.Set<Lead>().AsNoTracking().Where(l => l.PracticeName.Contains(tag)).ToListAsync());
        var north = leads.Single(l => l.PracticeName.StartsWith("North"));
        Assert.Equal(LeadStatuses.Contacted, north.Status);
        Assert.False(north.EmailConsent); // Zoho's opt-in isn't carried over
        Assert.Contains("Imported from Zoho CRM", north.Notes);
        Assert.Equal(LeadStatuses.DoNotContact, leads.Single(l => l.PracticeName.StartsWith("South")).Status);

        // Importing the same file again merges into the same leads.
        var again = await Json(await marketing.PostAsJsonAsync("/api/marketing/leads/import-zoho", new { csv, preview = false }));
        Assert.Equal(0, again.GetProperty("added").GetInt32());
        Assert.Equal(2, again.GetProperty("merged").GetInt32());
        Assert.Equal(2, await factory.WithDb(db => db.Set<Lead>().CountAsync(l => l.PracticeName.Contains(tag))));

        // Support staff can't import.
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync("/api/marketing/leads/import-zoho", new { csv, preview = true })).StatusCode);
        var bad = await marketing.PostAsJsonAsync("/api/marketing/leads/import-zoho", new { csv = "Name\nA\n", preview = true });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public void Zoho_lead_statuses_map_to_the_pipeline()
    {
        Assert.Equal(LeadStatuses.Contacted, MarketingEndpoints.ZohoLeadStatus("Attempted to Contact"));
        Assert.Equal(LeadStatuses.Interested, MarketingEndpoints.ZohoLeadStatus("Pre-Qualified"));
        Assert.Equal(LeadStatuses.Lost, MarketingEndpoints.ZohoLeadStatus("Not Qualified"));
        Assert.Equal(LeadStatuses.New, MarketingEndpoints.ZohoLeadStatus(""));
    }
}
