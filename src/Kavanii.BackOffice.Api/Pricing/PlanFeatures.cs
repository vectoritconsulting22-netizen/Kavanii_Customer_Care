using Kavanii.BackOffice.Api.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Pricing;

// Phase 3, pricing and features (decisions D3 and D7).

/// <summary>
/// How a plan is priced. Release 1 has one model: a price per practitioner tier. Per resident is reserved for aged care
/// later; it is stored and understood, but staff can't pick it yet.
/// </summary>
public static class PricingModels
{
    public const string PerPractitioner = "per_practitioner";
    public const string PerResident = "per_resident";

    public static readonly string[] All = [PerPractitioner, PerResident];

    /// <summary>The models staff can choose today.</summary>
    public static readonly string[] Selectable = [PerPractitioner];

    public static bool IsKnown(string? value) => All.Contains(value);

    public static bool IsSelectable(string? value) => Selectable.Contains(value);

    public static string DefaultUnit(string? model) => model == PerResident ? "resident" : "practitioner";

    public static string Label(string? model) => model switch
    {
        PerPractitioner => "Per practitioner",
        PerResident => "Per resident (coming later)",
        _ => model ?? "",
    };
}

/// <summary>core = in every plan (D7); add_on = a paid module sold beside the plans later.</summary>
public static class FeatureKinds
{
    public const string Core = "core";
    public const string AddOn = "add_on";

    public static readonly string[] All = [Core, AddOn];

    public static string Label(string kind) => kind == AddOn ? "Paid add-on" : "Included";
}

/// <summary>Something Kavanii does that a plan can include. Never deleted, only made inactive.</summary>
public sealed class PlanFeature
{
    /// <summary>Lower case, unique, for example "online-booking".</summary>
    public string Key { get; set; } = "";

    /// <summary>The plain name practices see on the plan cards.</summary>
    public string Name { get; set; } = "";

    /// <summary>For example "Running the practice" or "Money".</summary>
    public string Group { get; set; } = "";

    /// <summary>One of <see cref="FeatureKinds"/>.</summary>
    public string Kind { get; set; } = FeatureKinds.Core;

    public string? Description { get; set; }

    public int SortOrder { get; set; }

    /// <summary>Inactive features are hidden from plan cards but kept for history and for customers who have them.</summary>
    public bool Active { get; set; } = true;

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>A plan includes a feature.</summary>
public sealed class PlanFeatureLink
{
    public string PlanCode { get; set; } = "";

    public string FeatureKey { get; set; } = "";

    public DateTime AddedUtc { get; set; }

    public string AddedBy { get; set; } = "";
}

/// <summary>
/// A customer keeps a feature their plan no longer includes (D7: existing entitlements are never taken away). Written when
/// a feature is taken out of a plan that customers are on.
/// </summary>
public sealed class FeatureGrandfather
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    public string FeatureKey { get; set; } = "";

    /// <summary>The plan the customer was on when the feature left it.</summary>
    public string PlanCode { get; set; } = "";

    public string Reason { get; set; } = "";

    public string CreatedBy { get; set; } = "";

    public DateTime CreatedUtc { get; set; }
}

/// <summary>The starting feature catalogue: today's Kavanii areas, all included in every plan (D7).</summary>
public static class FeatureCatalogue
{
    public const string StartingSet = "Starting set (decision D7)";

    public static readonly DateTime SeededUtc = new(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);

    public static readonly PlanFeature[] Seed =
    [
        New("appointments", "Appointments and calendar", "Running the practice", 10),
        New("online-booking", "Online booking", "Running the practice", 20),
        New("patients", "Patient records", "Running the practice", 30),
        New("forms", "Forms and consent", "Running the practice", 40),
        New("staff-rostering", "Staff and rostering", "Running the practice", 50),
        New("classes", "Classes and group sessions", "Running the practice", 60),
        New("clinical-notes", "Clinical notes", "Clinical", 110),
        New("telehealth", "Telehealth video calls", "Clinical", 120),
        New("invoicing", "Invoicing and payments", "Money", 210),
        New("claiming", "Medicare, DVA and health fund claiming", "Money", 220),
        New("sms-reminders", "SMS reminders", "Staying in touch", 310),
        New("patient-portal", "Patient portal", "Staying in touch", 320),
        New("reports", "Reports", "Insight", 410),
        New("ai-features", "AI features (paid with credits)", "AI", 510),
    ];

    /// <summary>Every starting feature in every one of the five plans.</summary>
    public static readonly PlanFeatureLink[] SeedLinks =
        Plan.Seed.SelectMany(p => Seed.Select(f => new PlanFeatureLink
        {
            PlanCode = p.Code, FeatureKey = f.Key, AddedUtc = SeededUtc, AddedBy = StartingSet,
        })).ToArray();

    private static PlanFeature New(string key, string name, string group, int order) => new()
    {
        Key = key, Name = name, Group = group, Kind = FeatureKinds.Core, SortOrder = order, Active = true,
        CreatedUtc = SeededUtc, UpdatedUtc = SeededUtc,
    };

    /// <summary>The plain names of each plan's active features, in catalogue order (for Kavanii's plan cards).</summary>
    public static async Task<Dictionary<string, string[]>> NamesByPlanAsync(Data.BackOfficeDbContext db, CancellationToken ct)
    {
        var features = await db.Set<PlanFeature>().AsNoTracking().Where(f => f.Active).ToListAsync(ct);
        var order = features.ToDictionary(f => f.Key);
        var links = await db.Set<PlanFeatureLink>().AsNoTracking().ToListAsync(ct);
        return links.Where(l => order.ContainsKey(l.FeatureKey))
            .GroupBy(l => l.PlanCode)
            .ToDictionary(g => g.Key, g => g.Select(l => order[l.FeatureKey])
                .OrderBy(f => f.SortOrder).ThenBy(f => f.Name).Select(f => f.Name).ToArray());
    }
}

public sealed class PlanFeatureConfiguration : IEntityTypeConfiguration<PlanFeature>
{
    public void Configure(EntityTypeBuilder<PlanFeature> e)
    {
        e.ToTable("PlanFeature");
        e.HasKey(x => x.Key);
        e.Property(x => x.Key).HasMaxLength(50);
        e.Property(x => x.Name).HasMaxLength(100).IsRequired();
        e.Property(x => x.Group).HasMaxLength(50).IsRequired();
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.Description).HasMaxLength(300);
        e.HasData(FeatureCatalogue.Seed);
    }
}

public sealed class PlanFeatureLinkConfiguration : IEntityTypeConfiguration<PlanFeatureLink>
{
    public void Configure(EntityTypeBuilder<PlanFeatureLink> e)
    {
        e.ToTable("PlanFeatureLink");
        e.HasKey(x => new { x.PlanCode, x.FeatureKey });
        e.Property(x => x.PlanCode).HasMaxLength(20);
        e.Property(x => x.FeatureKey).HasMaxLength(50);
        e.Property(x => x.AddedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.FeatureKey);
        e.HasOne<Plan>().WithMany().HasForeignKey(x => x.PlanCode).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<PlanFeature>().WithMany().HasForeignKey(x => x.FeatureKey).OnDelete(DeleteBehavior.Restrict);
        e.HasData(FeatureCatalogue.SeedLinks);
    }
}

public sealed class FeatureGrandfatherConfiguration : IEntityTypeConfiguration<FeatureGrandfather>
{
    public void Configure(EntityTypeBuilder<FeatureGrandfather> e)
    {
        e.ToTable("FeatureGrandfather");
        e.HasKey(x => x.Id);
        e.Property(x => x.FeatureKey).HasMaxLength(50).IsRequired();
        e.Property(x => x.PlanCode).HasMaxLength(20).IsRequired();
        e.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.AccountId, x.FeatureKey }).IsUnique();
        e.HasIndex(x => x.FeatureKey);
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<PlanFeature>().WithMany().HasForeignKey(x => x.FeatureKey).OnDelete(DeleteBehavior.Restrict);
    }
}
