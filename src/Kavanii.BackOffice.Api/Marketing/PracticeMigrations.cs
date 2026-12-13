using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// Migration-led selling: free data moves from the main competitors for practices of 3+ practitioners, with a named
// migration contact and go-live in 2 weeks. Each move has a stage, a checklist, a target go-live date and a link to the
// practice's job in the Kavanii Migration Centre; it hangs off the lead (opportunity) and, once known, the billing account.

public sealed class PracticeMigration
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? LeadId { get; set; }
    public Guid? AccountId { get; set; }
    public string PracticeName { get; set; } = "";

    /// <summary>One of <see cref="MigrationSystems"/>.</summary>
    public string FromSystem { get; set; } = MigrationSystems.Other;

    /// <summary>One of <see cref="MigrationStages"/>.</summary>
    public string Stage { get; set; } = MigrationStages.Requested;

    public int? Practitioners { get; set; }

    /// <summary>The named migration contact (staff).</summary>
    public Guid? ContactStaffId { get; set; }

    public string? ContactName { get; set; }
    public DateOnly? TargetGoLive { get; set; }

    /// <summary>Comma-separated <see cref="MigrationChecklist"/> keys that are done.</summary>
    public string Done { get; set; } = "";

    /// <summary>The practice's job in the Kavanii Migration Centre (https).</summary>
    public string? MigrationCentreUrl { get; set; }

    public string? Notes { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public DateTime? LiveUtc { get; set; }
    public string CreatedBy { get; set; } = "";
}

public static class MigrationSystems
{
    public static readonly (string Key, string Label)[] All =
    [
        ("cliniko", "Cliniko"), ("halaxy", "Halaxy"), ("power-diary", "Power Diary"), ("coreplus", "Coreplus"), ("splose", "Splose"),
        ("nookal", "Nookal"), ("spreadsheet", "Spreadsheets or paper"), ("other", "Other"),
    ];

    public const string Other = "other";

    public static string Label(string key) => All.FirstOrDefault(s => s.Key == key).Label ?? key;
}

public static class MigrationStages
{
    public const string Requested = "requested";
    public const string DataRequested = "data-requested";
    public const string DataReceived = "data-received";
    public const string Importing = "importing";
    public const string Review = "review";
    public const string Live = "live";
    public const string Cancelled = "cancelled";
    public static readonly string[] All = [Requested, DataRequested, DataReceived, Importing, Review, Live, Cancelled];
    public static readonly string[] Open = [Requested, DataRequested, DataReceived, Importing, Review];

    public static string Label(string stage) => stage switch
    {
        Requested => "Requested",
        DataRequested => "Export requested",
        DataReceived => "Data received",
        Importing => "Importing",
        Review => "Practice checking",
        Live => "Live",
        Cancelled => "Cancelled",
        _ => stage,
    };
}

public static class MigrationChecklist
{
    public static readonly (string Key, string Label)[] Items =
    [
        ("contact", "Named migration contact introduced"),
        ("export-requested", "Export requested from the old system"),
        ("data-received", "Data file received and checked"),
        ("patients", "Patients imported"),
        ("appointments", "Future appointments imported"),
        ("balances", "Invoices and balances imported"),
        ("practice-checked", "Practice checked the import"),
        ("go-live", "Go-live date agreed and team trained"),
        ("old-cancelled", "Old system cancelled"),
    ];
}

public sealed class PracticeMigrationConfiguration : IEntityTypeConfiguration<PracticeMigration>
{
    public void Configure(EntityTypeBuilder<PracticeMigration> e)
    {
        e.ToTable("PracticeMigrations");
        e.HasKey(x => x.Id);
        e.Property(x => x.PracticeName).HasMaxLength(200);
        e.Property(x => x.FromSystem).HasMaxLength(40);
        e.Property(x => x.Stage).HasMaxLength(20);
        e.Property(x => x.ContactName).HasMaxLength(200);
        e.Property(x => x.Done).HasMaxLength(500);
        e.Property(x => x.MigrationCentreUrl).HasMaxLength(500);
        e.Property(x => x.Notes).HasMaxLength(2000);
        e.Property(x => x.CreatedBy).HasMaxLength(200);
        e.HasIndex(x => x.LeadId);
        e.HasIndex(x => x.AccountId);
    }
}

public sealed record MigrationRequest(Guid? LeadId, Guid? AccountId, string? PracticeName, string? FromSystem, string? Stage,
    int? Practitioners, Guid? ContactStaffId, DateOnly? TargetGoLive, string? MigrationCentreUrl, string? Notes, List<string>? Done);

public sealed record MigrationDto(Guid Id, Guid? LeadId, Guid? AccountId, string PracticeName, string FromSystem, string FromSystemLabel,
    string Stage, string StageLabel, int? Practitioners, Guid? ContactStaffId, string? ContactName, DateOnly? TargetGoLive,
    bool Late, IReadOnlyList<MigrationCheck> Checklist, int PercentDone, string? MigrationCentreUrl, string? Notes, DateTime CreatedUtc,
    DateTime UpdatedUtc, DateTime? LiveUtc, int? DaysToLive);

public sealed record MigrationCheck(string Key, string Label, bool Done);

public static class MigrationRules
{
    /// <summary>The strategy's promise: go-live within 2 weeks.</summary>
    public const int GoLiveDays = 14;

    public static MigrationDto ToDto(PracticeMigration m, DateOnly today)
    {
        var done = m.Done.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var checks = MigrationChecklist.Items.Select(i => new MigrationCheck(i.Key, i.Label, done.Contains(i.Key))).ToList();
        return new MigrationDto(m.Id, m.LeadId, m.AccountId, m.PracticeName, m.FromSystem, MigrationSystems.Label(m.FromSystem), m.Stage,
            MigrationStages.Label(m.Stage), m.Practitioners, m.ContactStaffId, m.ContactName, m.TargetGoLive,
            MigrationStages.Open.Contains(m.Stage) && m.TargetGoLive is { } t && t < today, checks,
            (int)Math.Round(checks.Count(c => c.Done) * 100.0 / checks.Count), m.MigrationCentreUrl, m.Notes, m.CreatedUtc, m.UpdatedUtc,
            m.LiveUtc, m.LiveUtc is { } live ? (int)Math.Round((live - m.CreatedUtc).TotalDays) : null);
    }

    /// <summary>Migrations that went live in the period (the channel plan's results for migration-led selling).</summary>
    public static Task<int> LiveInAsync(BackOfficeDbContext db, DateTime fromUtc, DateTime toUtc, CancellationToken ct) =>
        db.Set<PracticeMigration>().AsNoTracking().CountAsync(m => m.LiveUtc >= fromUtc && m.LiveUtc < toUtc, ct);
}

public static partial class MarketingEndpoints
{
    public const string MigrationAuditAction = "marketing.migration";

    // Sales work migrations (view group, like leads); deleting one needs marketing edit.
    private static void MapMigrationEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/migrations", ListMigrations);
        view.MapPost("/migrations", CreateMigration);
        view.MapPut("/migrations/{id:guid}", UpdateMigration);
        manage.MapDelete("/migrations/{id:guid}", DeleteMigration);
    }

    private static async Task<IResult> ListMigrations(Guid? leadId, Guid? accountId, string? stage, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        var q = db.Set<PracticeMigration>().AsNoTracking();
        if (leadId is { } l) q = q.Where(m => m.LeadId == l);
        if (accountId is { } a) q = q.Where(m => m.AccountId == a);
        var all = await q.ToListAsync(ct);
        var today = ScorecardService.SydneyToday(Now(clock));
        var rows = all.Where(m => stage is null || stage == "open" ? stage is null || MigrationStages.Open.Contains(m.Stage) : m.Stage == stage)
            .OrderBy(m => MigrationStages.Open.Contains(m.Stage) ? 0 : 1).ThenBy(m => m.TargetGoLive ?? DateOnly.MaxValue)
            .Select(m => MigrationRules.ToDto(m, today)).ToList();
        var live = all.Where(m => m.LiveUtc is not null).ToList();
        return Results.Ok(new
        {
            items = rows,
            counts = MigrationStages.All.ToDictionary(s => s, s => all.Count(m => m.Stage == s)),
            averageDaysToLive = live.Count == 0 ? (double?)null : Math.Round(live.Average(m => (m.LiveUtc!.Value - m.CreatedUtc).TotalDays), 1),
            withinTwoWeeks = live.Count == 0 ? (int?)null
                : (int)Math.Round(live.Count(m => (m.LiveUtc!.Value - m.CreatedUtc).TotalDays <= MigrationRules.GoLiveDays) * 100.0 / live.Count),
            stages = MigrationStages.All.Select(s => new { key = s, label = MigrationStages.Label(s) }),
            systems = MigrationSystems.All.Select(s => new { key = s.Key, label = s.Label }),
            checklist = MigrationChecklist.Items.Select(i => new { key = i.Key, label = i.Label }),
        });
    }

    private static async Task<IResult?> ApplyMigrationAsync(PracticeMigration m, MigrationRequest r, bool creating, BackOfficeDbContext db,
        DateTime now, CancellationToken ct)
    {
        if (r.FromSystem is not null && MigrationSystems.All.All(s => s.Key != r.FromSystem)) return Bad("Choose the system they're moving from.");
        if (r.Stage is not null && !MigrationStages.All.Contains(r.Stage)) return Bad("Choose a stage.");
        if (r.Practitioners is < 1 or > 1000) return Bad("Enter the number of practitioners.");
        if (r.MigrationCentreUrl is { } url && !string.IsNullOrWhiteSpace(url) &&
            (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || url.Length > 500))
            return Bad("Paste the Migration Centre link (https).");
        if (r.Notes is { Length: > 2000 }) return Bad("Keep notes to 2,000 characters.");
        if (r.Done is { } done && done.Any(k => MigrationChecklist.Items.All(i => i.Key != k))) return Bad("Unknown checklist item.");
        if (creating)
        {
            if (r.LeadId is { } leadId)
            {
                var lead = await db.Set<Lead>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == leadId, ct);
                if (lead is null) return Bad("That lead isn't there any more.");
                if (await db.Set<PracticeMigration>().AnyAsync(x => x.LeadId == leadId && MigrationStages.Open.Contains(x.Stage), ct))
                    return Bad("This lead already has a migration under way.");
                m.LeadId = leadId;
                m.AccountId = lead.LinkedAccountId;
                m.PracticeName = lead.PracticeName;
                m.Practitioners = lead.PractitionerCount;
                if (lead.CurrentSoftware is { } sw && MigrationSystems.All.FirstOrDefault(s =>
                        sw.Contains(s.Label, StringComparison.OrdinalIgnoreCase)).Key is { } match)
                    m.FromSystem = match;
            }
            else if (r.AccountId is { } accountId)
            {
                var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == accountId, ct);
                if (account is null) return Bad("That practice isn't there any more.");
                m.AccountId = accountId;
                m.PracticeName = account.PracticeName;
                m.Practitioners = account.KavaniiPractitioners;
            }
            else if (string.IsNullOrWhiteSpace(r.PracticeName)) return Bad("Start a migration from a lead or a practice, or enter the practice name.");
            m.TargetGoLive ??= DateOnly.FromDateTime(now).AddDays(MigrationRules.GoLiveDays);
        }
        if (!string.IsNullOrWhiteSpace(r.PracticeName)) m.PracticeName = r.PracticeName.Trim().Length <= 200 ? r.PracticeName.Trim() : r.PracticeName.Trim()[..200];
        if (r.FromSystem is not null) m.FromSystem = r.FromSystem;
        if (r.Practitioners is not null) m.Practitioners = r.Practitioners;
        if (r.TargetGoLive is not null) m.TargetGoLive = r.TargetGoLive;
        if (r.MigrationCentreUrl is not null) m.MigrationCentreUrl = Blank(r.MigrationCentreUrl);
        if (r.Notes is not null) m.Notes = Blank(r.Notes);
        if (r.AccountId is not null && !creating) m.AccountId = r.AccountId;
        if (r.ContactStaffId is { } staffId)
        {
            var staff = await db.StaffUsers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == staffId, ct);
            if (staff is null) return Bad("Choose a staff member as the migration contact.");
            m.ContactStaffId = staffId;
            m.ContactName = staff.Name;
        }
        if (r.Done is { } items) m.Done = string.Join(",", MigrationChecklist.Items.Select(i => i.Key).Where(items.Contains));
        if (r.Stage is not null && r.Stage != m.Stage)
        {
            m.Stage = r.Stage;
            m.LiveUtc = r.Stage == MigrationStages.Live ? now : null;
        }
        m.UpdatedUtc = now;
        return null;
    }

    private static async Task<IResult> CreateMigration(MigrationRequest? r, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Enter the migration.");
        var now = Now(clock);
        var m = new PracticeMigration { CreatedUtc = now, CreatedBy = Clip(StaffName(user), 200) };
        if (await ApplyMigrationAsync(m, r, true, db, now, ct) is { } problem) return problem;
        db.Set<PracticeMigration>().Add(m);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MigrationAuditAction, m.Id.ToString(), AuditStatus.Success,
            $"migration started: {m.PracticeName} from {MigrationSystems.Label(m.FromSystem)}");
        return Results.Ok(MigrationRules.ToDto(m, ScorecardService.SydneyToday(now)));
    }

    private static async Task<IResult> UpdateMigration(Guid id, MigrationRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Enter the change.");
        var m = await db.Set<PracticeMigration>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return Problem(StatusCodes.Status404NotFound, "That migration isn't there any more.");
        var oldStage = m.Stage;
        var now = Now(clock);
        if (await ApplyMigrationAsync(m, r, false, db, now, ct) is { } problem) return problem;
        await db.SaveChangesAsync(ct);
        if (oldStage != m.Stage)
            await audit.WriteStaffAsync(user, MigrationAuditAction, id.ToString(), AuditStatus.Success,
                $"migration {m.PracticeName}: {MigrationStages.Label(oldStage)} → {MigrationStages.Label(m.Stage)}");
        return Results.Ok(MigrationRules.ToDto(m, ScorecardService.SydneyToday(now)));
    }

    private static async Task<IResult> DeleteMigration(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit, CancellationToken ct)
    {
        var m = await db.Set<PracticeMigration>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return Problem(StatusCodes.Status404NotFound, "That migration isn't there any more.");
        db.Set<PracticeMigration>().Remove(m);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MigrationAuditAction, id.ToString(), AuditStatus.Success, $"migration deleted: {m.PracticeName}");
        return Results.Ok(new { deleted = true });
    }
}
