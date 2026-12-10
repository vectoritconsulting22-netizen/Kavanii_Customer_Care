using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>One weight Marketing can change (Marketing → Leads and prospects → Scoring).</summary>
public sealed record ScoreWeightDefinition(string Key, string Label, string Group, int Default, string? Help = null);

/// <summary>
/// The points behind every lead score. Each weight is the stored setting <c>Marketing:Score:&lt;Key&gt;</c> (0 to 50), else
/// its default. The defaults are exactly the points used before weights could be changed, so no lead's score moved when
/// this arrived. The website and chat signals at the end only count for things recorded since then.
/// </summary>
public sealed class ScoreWeights
{
    public const string Prefix = "Marketing:Score:";
    public const int Max = 50;

    // Fit
    public const string CoreSpecialty = "CoreSpecialty";
    public const string SupportedSpecialty = "SupportedSpecialty";
    public const string OtherSpecialty = "OtherSpecialty";
    public const string SizeSolo = "SizeSolo";
    public const string SizeSmall = "SizeSmall";
    public const string SizeMedium = "SizeMedium";
    public const string SizeLarge = "SizeLarge";
    public const string Reviews50 = "Reviews50";
    public const string Reviews10 = "Reviews10";
    public const string Rating45 = "Rating45";
    public const string Website = "Website";
    public const string CustomerWithin10 = "CustomerWithin10";
    public const string CustomerWithin25 = "CustomerWithin25";
    public const string NoSoftware = "NoSoftware";
    public const string CompetitorSoftware = "CompetitorSoftware";
    public const string KnownSoftware = "KnownSoftware";

    // Pipeline
    public const string Proposal = "Proposal";
    public const string DemoCompleted = "DemoCompleted";
    public const string DemoBooked = "DemoBooked";
    public const string Interested = "Interested";
    public const string FollowUp = "FollowUp";
    public const string Contacted = "Contacted";
    public const string Researching = "Researching";
    public const string Consent = "Consent";

    // Intent
    public const string DemoRequest = "DemoRequest";
    public const string WebsiteForm = "WebsiteForm";
    public const string ReplyEach = "ReplyEach";
    public const string EmailClickEach = "EmailClickEach";
    public const string EmailEngaged = "EmailEngaged";

    // Website and chat
    public const string ChatOpened = "ChatOpened";
    public const string PricingVisit = "PricingVisit";
    public const string ReturningVisitor = "ReturningVisitor";
    public const string Migration = "Migration";
    public const string PracticeDetails = "PracticeDetails";
    public const string PricingQuestion = "PricingQuestion";
    public const string ContactDetails = "ContactDetails";
    public const string TrialStarted = "TrialStarted";

    public static readonly ScoreWeightDefinition[] Catalogue =
    [
        new(CoreSpecialty, "Core allied health specialty", "Fit", 25),
        new(SupportedSpecialty, "Other supported specialty", "Fit", 15),
        new(OtherSpecialty, "Any other specialty", "Fit", 5),
        new(SizeSolo, "Solo practitioner", "Fit", 8),
        new(SizeSmall, "Small practice (2 to 5)", "Fit", 15),
        new(SizeMedium, "Medium practice (6 to 15)", "Fit", 20),
        new(SizeLarge, "Large practice (16 or more)", "Fit", 12),
        new(Reviews50, "50 or more Google reviews", "Fit", 10),
        new(Reviews10, "10 to 49 Google reviews", "Fit", 5),
        new(Rating45, "Rated 4.5 or more", "Fit", 5),
        new(Website, "Has a website", "Fit", 10),
        new(CustomerWithin10, "A customer within 10 km", "Fit", 10),
        new(CustomerWithin25, "A customer within 25 km", "Fit", 5),
        new(NoSoftware, "No practice software yet", "Fit", 10),
        new(CompetitorSoftware, "Uses a competitor (could switch)", "Fit", 5),
        new(KnownSoftware, "Software in use is known", "Fit", 2),
        new(Proposal, "Proposal sent", "Pipeline", 20),
        new(DemoCompleted, "Demo completed", "Pipeline", 18),
        new(DemoBooked, "Demo booked", "Pipeline", 15),
        new(Interested, "Interested", "Pipeline", 10),
        new(Contacted, "Contacted", "Pipeline", 8),
        new(FollowUp, "Following up", "Pipeline", 6),
        new(Researching, "Being researched", "Pipeline", 3),
        new(Consent, "Agreed to hear from us", "Pipeline", 5),
        new(DemoRequest, "Asked for a demo (or clicked the booking link)", "Intent", 20,
            "The brief suggested 30; it stays at 20 until you change it, so existing scores don't move."),
        new(WebsiteForm, "Filled in a website form", "Intent", 10),
        new(ReplyEach, "Each reply to us (up to two)", "Intent", 10),
        new(EmailClickEach, "Each email click (up to three)", "Intent", 3),
        new(EmailEngaged, "Clicked a marketing email", "Intent", 10),
        new(ChatOpened, "Chatted on the website", "Website and chat", 5),
        new(PricingVisit, "Visited the pricing page", "Website and chat", 10),
        new(ReturningVisitor, "Came back to the website", "Website and chat", 10,
            "Only for visitors who chose \"remember me\"."),
        new(Migration, "Asked about moving from other software", "Website and chat", 15),
        new(PracticeDetails, "Told us about their practice in the chat", "Website and chat", 15),
        new(PricingQuestion, "Asked about pricing in the chat", "Website and chat", 15),
        new(ContactDetails, "Gave business contact details", "Website and chat", 20,
            "A phone number, or an email address that isn't a free webmail one."),
        new(TrialStarted, "Started a free trial", "Website and chat", 40, "Trials started from now on."),
    ];

    public static readonly ScoreWeights Default = new(Catalogue.ToDictionary(d => d.Key, d => d.Default));

    private readonly Dictionary<string, int> _points;

    private ScoreWeights(Dictionary<string, int> points) => _points = points;

    public int this[string key] => _points.TryGetValue(key, out var p) ? p : 0;

    public static ScoreWeights From(IConfiguration c) => new(Catalogue.ToDictionary(d => d.Key,
        d => int.TryParse(c[Prefix + d.Key], out var p) && p is >= 0 and <= Max ? p : d.Default));

    /// <summary>The weights for a context (static helpers have only the DbContext): from the app's settings, else the defaults.</summary>
    public static ScoreWeights For(BackOfficeDbContext db)
    {
        var app = db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider;
        return app?.GetService<IConfiguration>() is { } c ? From(c) : Default;
    }
}

public static class LeadBands
{
    public const string Hot = "hot";
    public const string Warm = "warm";
    public const string Cold = "cold";
    public static readonly string[] All = [Hot, Warm, Cold];

    public const string HotAtKey = "Marketing:Score:HotAt";
    public const string WarmAtKey = "Marketing:Score:WarmAt";
    public const string AlertCooldownKey = "Marketing:Score:HotAlertCooldownDays";
    public const string AlertsKey = "Marketing:Score:HotAlerts";
    public const int DefaultHotAt = 70;
    public const int DefaultWarmAt = 40;
    public const int DefaultCooldownDays = 14;

    public static int HotAt(IConfiguration c) => int.TryParse(c[HotAtKey], out var v) && v is >= 2 and <= 100 ? v : DefaultHotAt;

    public static int WarmAt(IConfiguration c)
    {
        var warm = int.TryParse(c[WarmAtKey], out var v) && v is >= 1 and <= 99 ? v : DefaultWarmAt;
        return Math.Min(warm, HotAt(c) - 1);
    }

    public static int CooldownDays(IConfiguration c) =>
        int.TryParse(c[AlertCooldownKey], out var v) && v is >= 1 and <= 90 ? v : DefaultCooldownDays;

    /// <summary>Hot-lead alerts on (default) or off.</summary>
    public static bool AlertsOn(IConfiguration c) => c.GetValue(AlertsKey, true);

    public static string For(int score, int hotAt, int warmAt) => score >= hotAt ? Hot : score >= warmAt ? Warm : Cold;

    public static string Label(string? band) => band switch { Hot => "Hot", Warm => "Warm", _ => "Cold" };
}

/// <summary>
/// A lead that has just become hot: an in-app item for its owner (or Sales), a sales task, and an email, at most once per
/// lead per <see cref="LeadBands.CooldownDays"/>. Emails go from the background loop, not while scoring.
/// </summary>
public sealed class LeadHotAlert
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid LeadId { get; set; }
    public Guid? OwnerId { get; set; }
    public int Score { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? EmailedUtc { get; set; }

    /// <summary>Someone acted on the lead (or dismissed the alert) since.</summary>
    public DateTime? ClearedUtc { get; set; }
}

internal sealed class LeadHotAlertConfiguration : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<LeadHotAlert>
{
    public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<LeadHotAlert> e)
    {
        e.ToTable("MarketingLeadHotAlert");
        e.HasKey(x => x.Id);
        e.HasIndex(x => new { x.LeadId, x.CreatedUtc });
        e.HasIndex(x => x.EmailedUtc);
    }
}

public static class LeadBanding
{
    public const string HotTaskKind = "hot-lead";

    /// <summary>
    /// Sets the lead's band from its score. On becoming hot (and outside the cool-down), records an alert and a sales task
    /// for the owner (unassigned when there is none). Doesn't save.
    /// </summary>
    public static async Task ApplyAsync(BackOfficeDbContext db, Lead lead, DateTime now, CancellationToken ct)
    {
        var app = db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider;
        var c = app?.GetService<IConfiguration>();
        var hotAt = c is null ? LeadBands.DefaultHotAt : LeadBands.HotAt(c);
        var warmAt = c is null ? LeadBands.DefaultWarmAt : LeadBands.WarmAt(c);
        var band = lead.Status == LeadStatuses.DoNotContact ? LeadBands.Cold : LeadBands.For(lead.Score, hotAt, warmAt);
        if (band == lead.Band) return;
        var before = lead.Band;
        lead.Band = band;
        lead.BandChangedUtc = now;
        db.Set<LeadEvent>().Add(new LeadEvent
        {
            LeadId = lead.Id, Kind = LeadEventKinds.Band, Code = band, CreatedBy = "Kavanii", OccurredUtc = now,
            Detail = $"{LeadBands.Label(before)} -> {LeadBands.Label(band)} (score {lead.Score}).",
        });
        if (band != LeadBands.Hot || (c is not null && !LeadBands.AlertsOn(c))) return;
        if (lead.Status is LeadStatuses.Won or LeadStatuses.Lost or LeadStatuses.NotInterested) return;
        var cooldown = now.AddDays(-(c is null ? LeadBands.DefaultCooldownDays : LeadBands.CooldownDays(c)));
        if (await db.Set<LeadHotAlert>().AnyAsync(a => a.LeadId == lead.Id && a.CreatedUtc >= cooldown, ct)) return;
        if (db.ChangeTracker.Entries<LeadHotAlert>().Any(e => e.Entity.LeadId == lead.Id)) return;
        db.Set<LeadHotAlert>().Add(new LeadHotAlert { LeadId = lead.Id, OwnerId = lead.OwnerId, Score = lead.Score, CreatedUtc = now });
        // SalesTask.AccountId is required; until the practice signs up, the task carries the lead's id there (as Convert does).
        db.Set<Trials.SalesTask>().Add(new Trials.SalesTask
        {
            AccountId = lead.Id, AssigneeId = lead.OwnerId, Kind = HotTaskKind,
            Title = Cut($"Hot lead: {lead.PracticeName} (score {lead.Score}). Contact them today.", 300), DueUtc = now.AddDays(1),
            CreatedBy = Trials.SalesTaskKinds.System, CreatedUtc = now,
        });
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
