using System.Text.Json;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>Qualification, intent, attribution and handover fields of a lead (the rest is in MarketingEntities.cs).</summary>
public sealed partial class Lead
{
    /// <summary>One of <see cref="LeadStages"/>: new, then mql at the score threshold, then sql once handed to Sales.</summary>
    public string Stage { get; set; } = LeadStages.New;

    public DateTime? MqlUtc { get; set; }
    public DateTime? SqlUtc { get; set; }
    public DateTime? HandedOverUtc { get; set; }

    /// <summary>What the owner should do next (set on handover, editable later).</summary>
    public string? NextAction { get; set; }

    public DateTime? NextActionDueUtc { get; set; }

    /// <summary>The practice management software they use now, if known (ICP fit: "paper", "Cliniko"...).</summary>
    public string? CurrentSoftware { get; set; }

    // ---------- Intent signals (counted; each one is also a row in the lead's history) ----------
    public int IntentWebsiteForms { get; set; }
    public int IntentDemoRequests { get; set; }
    public int IntentEmailClicks { get; set; }
    public int IntentReplies { get; set; }
    public DateTime? LastIntentUtc { get; set; }

    // ---------- Website and chat signals ----------
    public int IntentChats { get; set; }
    public int IntentTrials { get; set; }
    public bool WebPricingVisit { get; set; }
    public bool WebReturning { get; set; }
    public bool ChatMigration { get; set; }
    public bool ChatPracticeDetails { get; set; }
    public bool ChatPricingQuestion { get; set; }
    public bool ChatContactDetails { get; set; }

    /// <summary>Practitioners and locations, when the practice told us (in a chat or to Sales).</summary>
    public int? PractitionerCount { get; set; }

    public int? LocationCount { get; set; }

    /// <summary>One of <see cref="Visitors.PracticeTypes"/> keys, when known.</summary>
    public string? PracticeType { get; set; }

    /// <summary>One of <see cref="LeadBands"/>: hot, warm or cold, from the score.</summary>
    public string? Band { get; set; }

    public DateTime? BandChangedUtc { get; set; }

    // ---------- First-touch attribution (every touch is also in the history) ----------

    /// <summary>One of <see cref="AttributionChannels"/>, worked out from the UTM tags and referrer.</summary>
    public string? Channel { get; set; }

    public string? LandingPage { get; set; }
    public string? Referrer { get; set; }
    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }
    public string? UtmTerm { get; set; }
    public string? UtmContent { get; set; }
    public DateTime? FirstTouchUtc { get; set; }

    // CampaignId (the campaign the lead came from) is declared in MarketingEntities.cs.
}

public static class LeadStages
{
    public const string New = "new";
    public const string Mql = "mql";
    public const string Sql = "sql";
    public static readonly string[] All = [New, Mql, Sql];
}

public static class IntentSignals
{
    public const string WebsiteForm = "website-form";
    public const string DemoRequest = "demo-request";
    public const string EmailClick = "email-click";
    public const string Reply = "reply";

    /// <summary>Chatted on the website (recorded by Kavanii, not offered to staff).</summary>
    public const string Chat = "chat";

    /// <summary>Started a free trial (recorded by Kavanii).</summary>
    public const string Trial = "trial";

    public static readonly string[] All = [WebsiteForm, DemoRequest, EmailClick, Reply];
}

public static class AttributionChannels
{
    public const string Organic = "organic";
    public const string Paid = "paid";
    public const string Email = "email";
    public const string Social = "social";
    public const string Referral = "referral";
    public const string Direct = "direct";
    public const string Research = "research";
    public static readonly string[] All = [Organic, Paid, Email, Social, Referral, Direct, Research];
}

/// <summary>One entry in a lead's history: a touch (visit with UTM tags), an intent signal, a merge, a stage change or a handover.</summary>
public sealed class LeadEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid LeadId { get; set; }

    /// <summary>One of <see cref="LeadEventKinds"/>.</summary>
    public string Kind { get; set; } = LeadEventKinds.Touch;

    /// <summary>The intent signal (for kind "signal"), the new stage (for "stage"), or the attribution channel (for "touch").</summary>
    public string? Code { get; set; }

    public string? LandingPage { get; set; }
    public string? Referrer { get; set; }
    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }
    public string? UtmTerm { get; set; }
    public string? UtmContent { get; set; }

    /// <summary>Plain-English detail for people (never message bodies).</summary>
    public string? Detail { get; set; }

    public string CreatedBy { get; set; } = "";
    public DateTime OccurredUtc { get; set; }
}

public static class LeadEventKinds
{
    public const string Touch = "touch";
    public const string Signal = "signal";
    public const string Merge = "merge";
    public const string Stage = "stage";
    public const string Handover = "handover";

    /// <summary>A status change (Code = the new <see cref="LeadStatuses"/> value).</summary>
    public const string Status = "status";

    /// <summary>The hot/warm/cold band changed (Code = the new band).</summary>
    public const string Band = "band";

    /// <summary>A website chat (Code = the chat number; Detail = what was learned, never the transcript).</summary>
    public const string Chat = "chat";
}

/// <summary>The briefing written when an MQL is handed to Sales: who they are, why they qualified, what they've engaged with, next step.</summary>
public sealed class LeadBriefing
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid LeadId { get; set; }

    /// <summary>Markdown.</summary>
    public string Body { get; set; } = "";

    public bool AiDrafted { get; set; }
    public Guid OwnerId { get; set; }
    public string? NextAction { get; set; }
    public DateTime? NextActionDueUtc { get; set; }
    public int ScoreAtHandover { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
}

/// <summary>Marketing:MqlThreshold (default 50): the score at which a lead becomes marketing-qualified.</summary>
public sealed class LeadQualificationSettings
{
    public const int DefaultThreshold = 50;

    public int MqlThreshold { get; init; } = DefaultThreshold;

    public static LeadQualificationSettings From(IConfiguration c) => new()
    {
        MqlThreshold = int.TryParse(c["Marketing:MqlThreshold"], out var t) && t is >= 1 and <= 100 ? t : DefaultThreshold,
    };
}

/// <summary>
/// Lead qualification: the existing ICP score (<see cref="MarketingRules.Score"/>) plus software-in-use and intent
/// signals, the new → mql → sql stages, and duplicate detection and merging. Weights are here so they're easy to review.
/// </summary>
public static class LeadQualification
{
    private static readonly string[] Competitors =
        ["cliniko", "nookal", "power diary", "zanda", "halaxy", "coreplus", "splose", "jane", "gensolve", "practice perfect"];

    private static readonly string[] NoSoftware = ["paper", "spreadsheet", "excel", "none", "nothing", "diary"];

    /// <summary>ICP fit (existing rules plus software in use) and intent signals, 0 to 100, with every reason shown.</summary>
    public static LeadScore Score(Lead lead, IReadOnlyList<(double Lat, double Lng)> customerLocations,
        ScoreWeights? weights = null)
    {
        var w = weights ?? ScoreWeights.Default;
        var icp = MarketingRules.Score(lead, customerLocations, w);
        if (lead.Status == LeadStatuses.DoNotContact) return icp;
        var reasons = icp.Reasons.ToList();
        reasons.AddRange(SoftwareReasons(lead, w));
        reasons.AddRange(IntentReasons(lead, w));
        reasons.AddRange(WebReasons(lead, w));
        reasons.RemoveAll(r => r.Points == 0);
        return new LeadScore(Math.Clamp(reasons.Sum(r => r.Points), 0, 100), reasons);
    }

    /// <summary>True when the text names a practice management product we compete with.</summary>
    public static string? CompetitorIn(string? text)
    {
        var t = text?.ToLowerInvariant();
        return string.IsNullOrEmpty(t) ? null : Competitors.FirstOrDefault(t.Contains);
    }

    public static IReadOnlyList<string> CompetitorNames => Competitors;

    public static IEnumerable<ScoreReason> SoftwareReasons(Lead lead, ScoreWeights? weights = null)
    {
        var w = weights ?? ScoreWeights.Default;
        var software = lead.CurrentSoftware?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(software) || software.Contains("kavanii")) yield break;
        if (NoSoftware.Any(software.Contains)) yield return new ScoreReason("No practice software yet", w[ScoreWeights.NoSoftware]);
        else if (Competitors.Any(software.Contains))
            yield return new ScoreReason($"Uses {lead.CurrentSoftware!.Trim()} (could switch)", w[ScoreWeights.CompetitorSoftware]);
        else yield return new ScoreReason("Software in use is known", w[ScoreWeights.KnownSoftware]);
    }

    /// <summary>Intent: website form 10, demo request 20, email clicks 3 each (up to 9), replies 10 each (up to 20), by default.</summary>
    public static IEnumerable<ScoreReason> IntentReasons(Lead lead, ScoreWeights? weights = null)
    {
        var w = weights ?? ScoreWeights.Default;
        if (lead.IntentDemoRequests > 0) yield return new ScoreReason("Asked for a demo", w[ScoreWeights.DemoRequest]);
        if (lead.IntentWebsiteForms > 0)
            yield return new ScoreReason(lead.IntentWebsiteForms == 1 ? "Filled in a website form" : $"Filled in {lead.IntentWebsiteForms} website forms",
                w[ScoreWeights.WebsiteForm]);
        if (lead.IntentReplies > 0)
            yield return new ScoreReason(lead.IntentReplies == 1 ? "Replied to us" : $"Replied {lead.IntentReplies} times",
                Math.Min(lead.IntentReplies, 2) * w[ScoreWeights.ReplyEach]);
        if (lead.IntentEmailClicks > 0)
            yield return new ScoreReason(lead.IntentEmailClicks == 1 ? "Clicked an email" : $"Clicked {lead.IntentEmailClicks} emails",
                Math.Min(lead.IntentEmailClicks, 3) * w[ScoreWeights.EmailClickEach]);
    }

    /// <summary>Website and chat signals (recorded since website chat intelligence arrived).</summary>
    public static IEnumerable<ScoreReason> WebReasons(Lead lead, ScoreWeights? weights = null)
    {
        var w = weights ?? ScoreWeights.Default;
        if (lead.IntentTrials > 0) yield return new ScoreReason("Started a free trial", w[ScoreWeights.TrialStarted]);
        if (lead.IntentChats > 0)
            yield return new ScoreReason(lead.IntentChats == 1 ? "Chatted on the website" : $"Chatted on the website {lead.IntentChats} times",
                w[ScoreWeights.ChatOpened]);
        if (lead.WebPricingVisit) yield return new ScoreReason("Visited the pricing page", w[ScoreWeights.PricingVisit]);
        if (lead.WebReturning) yield return new ScoreReason("Came back to the website", w[ScoreWeights.ReturningVisitor]);
        if (lead.ChatMigration) yield return new ScoreReason("Asked about moving from other software", w[ScoreWeights.Migration]);
        if (lead.ChatPracticeDetails) yield return new ScoreReason("Told us about their practice", w[ScoreWeights.PracticeDetails]);
        if (lead.ChatPricingQuestion) yield return new ScoreReason("Asked about pricing", w[ScoreWeights.PricingQuestion]);
        if (lead.ChatContactDetails) yield return new ScoreReason("Gave business contact details", w[ScoreWeights.ContactDetails]);
    }

    /// <summary>Re-scores the lead, sets its hot/warm/cold band (alerting on hot) and moves it to MQL at the threshold.</summary>
    public static async Task RescoreAsync(BackOfficeDbContext db, Lead lead, int threshold, DateTime now,
        CancellationToken ct)
    {
        var score = Score(lead, await MarketingRules.CustomerLocationsAsync(db, ct), ScoreWeights.For(db));
        lead.Score = score.Score;
        lead.ScoreReasons = JsonSerializer.Serialize(score.Reasons, MarketingJobs.JsonOptions);
        if (ApplyStage(lead, threshold, now))
            db.Set<LeadEvent>().Add(new LeadEvent
            {
                LeadId = lead.Id, Kind = LeadEventKinds.Stage, Code = LeadStages.Mql, CreatedBy = "Kavanii",
                Detail = $"Marketing-qualified: score {lead.Score} reached the threshold of {threshold}.", OccurredUtc = now,
            });
        await LeadBanding.ApplyAsync(db, lead, now, ct);
    }

    /// <summary>True when the lead has just become an MQL.</summary>
    public static bool ApplyStage(Lead lead, int threshold, DateTime now)
    {
        if (lead.Stage != LeadStages.New || lead.Status == LeadStatuses.DoNotContact || lead.Score < threshold) return false;
        lead.Stage = LeadStages.Mql;
        lead.MqlUtc = now;
        return true;
    }

    /// <summary>
    /// The MQL threshold for a context (static endpoint helpers have only the DbContext): read from the application's
    /// services through EF's options, else the default.
    /// </summary>
    public static int Threshold(BackOfficeDbContext db)
    {
        var app = db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider;
        return app?.GetService<LeadQualificationSettings>()?.MqlThreshold ?? LeadQualificationSettings.DefaultThreshold;
    }

    // ---------- Duplicates and merging ----------

    public static string? NormaliseEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();

    /// <summary>The normalised Australian number used to match duplicates, or null when it's too short to trust.</summary>
    public static string? MatchPhone(string? phone) => PhoneNumbers.Normalise(phone) is { Length: >= 8 } d ? d : null;

    /// <summary>An existing lead with the same email (any case or spacing) or the same normalised phone number.</summary>
    public static async Task<Lead?> FindDuplicateAsync(BackOfficeDbContext db, string? email, string? phone,
        string? placeId, CancellationToken ct)
    {
        if (NormaliseEmail(email) is { } e && await db.Set<Lead>().FirstOrDefaultAsync(l => l.ContactEmail == e, ct) is { } byEmail)
            return byEmail;
        if (MatchPhone(phone) is { } p && await db.Set<Lead>().FirstOrDefaultAsync(l => l.PhoneDigits == p, ct) is { } byPhone)
            return byPhone;
        if (!string.IsNullOrWhiteSpace(placeId) &&
            await db.Set<Lead>().FirstOrDefaultAsync(l => l.PlaceId == placeId, ct) is { } byPlace)
            return byPlace;
        return null;
    }

    /// <summary>
    /// Merges an incoming lead into an existing one, keeping the richer data: blanks are filled from the incoming lead,
    /// filled fields are kept (notes are appended), and the merge is recorded in the existing lead's history.
    /// Returns the fields that were filled.
    /// </summary>
    public static List<string> Merge(BackOfficeDbContext db, Lead existing, Lead incoming, string by, string from,
        DateTime now)
    {
        var filled = new List<string>();
        void Fill<T>(string name, Func<Lead, T?> get, Action<Lead, T?> set)
        {
            var have = get(existing);
            var offer = get(incoming);
            if (offer is null || (offer is string os && string.IsNullOrWhiteSpace(os))) return;
            if (have is not null && !(have is string hs && string.IsNullOrWhiteSpace(hs))) return;
            set(existing, offer);
            filled.Add(name);
        }

        Fill("contact name", l => l.ContactName, (l, v) => l.ContactName = v);
        Fill("email", l => l.ContactEmail, (l, v) => l.ContactEmail = v);
        Fill("phone", l => l.ContactPhone, (l, v) => { l.ContactPhone = v; l.PhoneDigits = PhoneNumbers.Normalise(v); });
        Fill("website", l => l.Website, (l, v) => l.Website = v);
        Fill("specialty", l => l.Specialty, (l, v) => l.Specialty = v);
        Fill("suburb", l => l.Suburb, (l, v) => l.Suburb = v);
        Fill("state", l => l.State, (l, v) => l.State = v);
        Fill("postcode", l => l.Postcode, (l, v) => l.Postcode = v);
        Fill("size", l => l.SizeEstimate, (l, v) => l.SizeEstimate = v);
        Fill("software", l => l.CurrentSoftware, (l, v) => l.CurrentSoftware = v);
        Fill("Google place", l => l.PlaceId, (l, v) => l.PlaceId = v);
        Fill("location", l => l.Latitude, (l, v) => { l.Latitude = v; l.Longitude = incoming.Longitude; });
        Fill("rating", l => l.Rating, (l, v) => l.Rating = v);
        Fill("reviews", l => l.ReviewCount, (l, v) => l.ReviewCount = v);
        Fill("campaign", l => l.CampaignId, (l, v) => l.CampaignId = v);
        if (!string.IsNullOrWhiteSpace(incoming.Notes) && existing.Notes?.Contains(incoming.Notes.Trim()) != true)
        {
            var joined = string.IsNullOrWhiteSpace(existing.Notes) ? incoming.Notes.Trim() : existing.Notes + "\n\n" + incoming.Notes.Trim();
            existing.Notes = joined.Length <= MarketingEndpoints.MaxText ? joined : joined[..MarketingEndpoints.MaxText];
            filled.Add("notes");
        }
        // Richer intent: add the incoming signals.
        existing.IntentWebsiteForms += incoming.IntentWebsiteForms;
        existing.IntentDemoRequests += incoming.IntentDemoRequests;
        existing.IntentEmailClicks += incoming.IntentEmailClicks;
        existing.IntentReplies += incoming.IntentReplies;
        existing.IntentChats += incoming.IntentChats;
        existing.IntentTrials += incoming.IntentTrials;
        existing.WebPricingVisit |= incoming.WebPricingVisit;
        existing.WebReturning |= incoming.WebReturning;
        existing.ChatMigration |= incoming.ChatMigration;
        existing.ChatPracticeDetails |= incoming.ChatPracticeDetails;
        existing.ChatPricingQuestion |= incoming.ChatPricingQuestion;
        existing.ChatContactDetails |= incoming.ChatContactDetails;
        existing.PractitionerCount ??= incoming.PractitionerCount;
        existing.LocationCount ??= incoming.LocationCount;
        existing.PracticeType ??= incoming.PracticeType;
        existing.UpdatedUtc = now;

        var name = incoming.PracticeName.Equals(existing.PracticeName, StringComparison.OrdinalIgnoreCase)
            ? "" : $" (\"{incoming.PracticeName}\")";
        db.Set<LeadEvent>().Add(new LeadEvent
        {
            LeadId = existing.Id, Kind = LeadEventKinds.Merge, CreatedBy = by, OccurredUtc = now,
            Detail = Cut($"Merged a duplicate from {from}{name}. " +
                         (filled.Count == 0 ? "Nothing new was added." : $"Added: {string.Join(", ", filled)}."), 1000),
        });
        return filled;
    }

    // ---------- Attribution ----------

    private static readonly string[] SearchEngines = ["google.", "bing.", "duckduckgo.", "yahoo.", "ecosia.", "baidu."];
    private static readonly string[] SocialSites = ["facebook.", "instagram.", "linkedin.", "twitter.", "x.com", "t.co", "tiktok.", "youtube."];

    /// <summary>Organic, paid, email, social, referral or direct, from the UTM medium/source and the referrer.</summary>
    public static string ChannelFor(string? utmSource, string? utmMedium, string? referrer)
    {
        var medium = utmMedium?.Trim().ToLowerInvariant() ?? "";
        var source = utmSource?.Trim().ToLowerInvariant() ?? "";
        if (medium is "cpc" or "ppc" or "paid" or "paidsearch" or "paid-social" or "display" or "cpm") return AttributionChannels.Paid;
        if (medium is "email" or "newsletter" or "edm") return AttributionChannels.Email;
        if (medium is "social" or "social-organic") return AttributionChannels.Social;
        if (medium is "organic") return AttributionChannels.Organic;
        if (medium is "referral") return AttributionChannels.Referral;
        if (source.Length > 0 && SocialSites.Any(s => source.Contains(s.TrimEnd('.')))) return AttributionChannels.Social;
        var host = Uri.TryCreate(referrer?.Trim(), UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : "";
        if (host.Length == 0) return source.Length > 0 ? AttributionChannels.Referral : AttributionChannels.Direct;
        if (SearchEngines.Any(host.Contains)) return AttributionChannels.Organic;
        if (SocialSites.Any(host.Contains)) return AttributionChannels.Social;
        return AttributionChannels.Referral;
    }

    internal static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}

// ---------- EF configuration ----------

/// <summary>The qualification columns of MarketingLead (the main configuration is LeadConfiguration).</summary>
public sealed class LeadQualificationConfiguration : IEntityTypeConfiguration<Lead>
{
    public void Configure(EntityTypeBuilder<Lead> e)
    {
        e.Property(x => x.Stage).HasMaxLength(10).IsRequired().HasDefaultValue(LeadStages.New);
        e.Property(x => x.NextAction).HasMaxLength(500);
        e.Property(x => x.CurrentSoftware).HasMaxLength(100);
        e.Property(x => x.Channel).HasMaxLength(20);
        e.Property(x => x.LandingPage).HasMaxLength(500);
        e.Property(x => x.Referrer).HasMaxLength(500);
        e.Property(x => x.UtmSource).HasMaxLength(100);
        e.Property(x => x.UtmMedium).HasMaxLength(100);
        e.Property(x => x.UtmCampaign).HasMaxLength(200);
        e.Property(x => x.UtmTerm).HasMaxLength(200);
        e.Property(x => x.UtmContent).HasMaxLength(200);
        e.HasIndex(x => x.Stage);
        e.Property(x => x.Band).HasMaxLength(10);
        e.Property(x => x.PracticeType).HasMaxLength(30);
        e.HasIndex(x => x.Band);
        e.Property(x => x.LostReason).HasMaxLength(20);
        e.Property(x => x.LostNote).HasMaxLength(500);
    }
}

public sealed class LeadEventConfiguration : IEntityTypeConfiguration<LeadEvent>
{
    public void Configure(EntityTypeBuilder<LeadEvent> e)
    {
        e.ToTable("MarketingLeadEvent");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.Code).HasMaxLength(40);
        e.Property(x => x.LandingPage).HasMaxLength(500);
        e.Property(x => x.Referrer).HasMaxLength(500);
        e.Property(x => x.UtmSource).HasMaxLength(100);
        e.Property(x => x.UtmMedium).HasMaxLength(100);
        e.Property(x => x.UtmCampaign).HasMaxLength(200);
        e.Property(x => x.UtmTerm).HasMaxLength(200);
        e.Property(x => x.UtmContent).HasMaxLength(200);
        e.Property(x => x.Detail).HasMaxLength(1000);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.LeadId, x.OccurredUtc });
    }
}

public sealed class LeadBriefingConfiguration : IEntityTypeConfiguration<LeadBriefing>
{
    public void Configure(EntityTypeBuilder<LeadBriefing> e)
    {
        e.ToTable("MarketingLeadBriefing");
        e.HasKey(x => x.Id);
        e.Property(x => x.Body).HasMaxLength(20000).IsRequired();
        e.Property(x => x.NextAction).HasMaxLength(500);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.LeadId, x.CreatedUtc });
    }
}
