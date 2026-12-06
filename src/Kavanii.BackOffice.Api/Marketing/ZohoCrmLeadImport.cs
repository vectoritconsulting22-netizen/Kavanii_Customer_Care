using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>What the Zoho CRM leads import found or saved.</summary>
public sealed record ZohoLeadImportResult(bool Preview, int Rows, int Added, int Merged, int Customers, int Skipped,
    IReadOnlyList<string> Problems);

/// <summary>
/// Zoho CRM is being retired (Platform Owner decision D10, 6 Dec 2026): its leads come into the Back Office pipeline from a
/// CSV export (Zoho CRM → Leads → Export). Each row becomes a lead, or is merged into the lead with the same email or phone;
/// practices that are already customers are skipped. Zoho's opt-in is not carried over: marketing email consent must be
/// given again in the Back Office, and anyone Zoho marked "Email Opt Out" is added as do-not-contact. Preview saves nothing.
/// </summary>
public static partial class MarketingEndpoints
{
    public const int MaxZohoLeadRows = 20000;

    public sealed record ZohoLeadImportRequest(string? Csv, bool Preview = true);

    private static readonly string[] LeadCompanyColumns = ["company", "account name", "practice name"];
    private static readonly string[] LeadFirstNameColumns = ["first name"];
    private static readonly string[] LeadLastNameColumns = ["last name"];
    private static readonly string[] LeadFullNameColumns = ["full name", "lead name", "name"];
    private static readonly string[] LeadEmailColumns = ["email", "email address"];
    private static readonly string[] LeadPhoneColumns = ["phone", "mobile", "work phone"];
    private static readonly string[] LeadWebsiteColumns = ["website"];
    private static readonly string[] LeadCityColumns = ["city", "suburb"];
    private static readonly string[] LeadStateColumns = ["state"];
    private static readonly string[] LeadPostcodeColumns = ["zip code", "postcode", "zip"];
    private static readonly string[] LeadStatusColumns = ["lead status", "status"];
    private static readonly string[] LeadSpecialtyColumns = ["industry", "specialty", "speciality"];
    private static readonly string[] LeadDescriptionColumns = ["description", "notes"];
    private static readonly string[] LeadOptOutColumns = ["email opt out", "email opt-out", "unsubscribed"];

    internal static void MapZohoLeadImport(RouteGroupBuilder manage) => manage.MapPost("/leads/import-zoho", ImportZohoLeads)
        .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(BillingStaffEndpoints.ZohoMoveBodyLimit));

    private static async Task<IResult> ImportZohoLeads(ZohoLeadImportRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var preview = request?.Preview ?? true;
        ZohoCsv table;
        try
        {
            table = ZohoCsv.Parse(request?.Csv ?? "", MaxZohoLeadRows);
        }
        catch (ZohoImportException e)
        {
            return Bad(e.Message);
        }
        var company = table.Column(LeadCompanyColumns);
        if (company is null)
            return Bad("This file has no \"Company\" column. Export Leads from Zoho CRM as CSV and try again.");
        int? first = table.Column(LeadFirstNameColumns), last = table.Column(LeadLastNameColumns), full = table.Column(LeadFullNameColumns),
            email = table.Column(LeadEmailColumns), phone = table.Column(LeadPhoneColumns), website = table.Column(LeadWebsiteColumns),
            city = table.Column(LeadCityColumns), state = table.Column(LeadStateColumns), postcode = table.Column(LeadPostcodeColumns),
            status = table.Column(LeadStatusColumns), specialty = table.Column(LeadSpecialtyColumns),
            description = table.Column(LeadDescriptionColumns), optOut = table.Column(LeadOptOutColumns);

        var now = Now(clock);
        var index = await MarketingRules.CustomerIndexAsync(db, ct);
        var problems = new List<string>();
        int added = 0, merged = 0, customers = 0, skipped = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            var line = r + 2;
            var contact = row.Get(full) ?? string.Join(" ", new[] { row.Get(first), row.Get(last) }.Where(v => v is not null));
            var notes = string.Join("\n", new[] { "Imported from Zoho CRM.", row.Get(description) }.Where(v => v is not null));
            var lead = new Lead { CreatedUtc = now, UpdatedUtc = now, Source = LeadSources.Manual };
            var basics = new LeadRequest(LeadSources.Manual, row.Get(company), contact.Length > 0 ? contact : null, row.Get(email),
                row.Get(phone), row.Get(website), row.Get(specialty), row.Get(city), row.Get(state), row.Get(postcode), null, notes);
            if (ApplyLead(lead, basics) is { } error)
            {
                skipped++;
                if (problems.Count < 200) problems.Add($"Line {line}: {error}");
                continue;
            }
            if (index.Match(lead.PracticeName, lead.ContactPhone, lead.Website, lead.ContactEmail) is not null)
            {
                customers++;
                continue;
            }
            if (lead.ContactEmail is null && lead.ContactPhone is null)
            {
                skipped++;
                if (problems.Count < 200) problems.Add($"Line {line}: {lead.PracticeName} has no email or phone, so it can't be followed up.");
                continue;
            }
            var key = lead.ContactEmail ?? lead.PhoneDigits ?? lead.PracticeName;
            if (!seen.Add(key))
            {
                skipped++;
                continue;
            }
            lead.Status = ZohoLeadStatus(row.Get(status));
            var optedOut = (row.Get(optOut) ?? "").Trim().ToLowerInvariant() is "true" or "yes" or "1";
            if (optedOut) lead.Status = LeadStatuses.DoNotContact;

            if (preview)
            {
                if (await LeadQualification.FindDuplicateAsync(db, lead.ContactEmail, lead.ContactPhone, null, ct) is not null) merged++;
                else added++;
                continue;
            }
            var (_, wasMerged) = await SaveOrMergeLeadAsync(db, lead, user, "the Zoho CRM import", audit, now, ct);
            if (wasMerged) merged++;
            else added++;
        }

        if (!preview)
            await audit.WriteStaffAsync(user, MarketingAuditActions.LeadCreate, "zoho-crm-import", AuditStatus.Success,
                $"Zoho CRM leads import: {table.Rows.Count} rows, {added} added, {merged} merged, {customers} already customers, {skipped} skipped.");
        return Results.Ok(new ZohoLeadImportResult(preview, table.Rows.Count, added, merged, customers, skipped, problems));
    }

    /// <summary>Zoho CRM's lead status to the pipeline's. Unknown or blank = new.</summary>
    public static string ZohoLeadStatus(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "contacted" or "attempted to contact" or "contact in future" => LeadStatuses.Contacted,
        "pre-qualified" or "pre qualified" => LeadStatuses.Interested,
        "junk lead" or "lost lead" or "not qualified" => LeadStatuses.Lost,
        _ => LeadStatuses.New,
    };
}
