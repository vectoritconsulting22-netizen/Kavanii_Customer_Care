using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Knowledge;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// The approved facts about Kavanii (one row, Id 1) that every marketing AI prompt is grounded in and every draft is
/// checked against: what the product is, who it's for, which features exist today, which are coming soon or not
/// offered, the claims that may be made and the words that must not be used.
/// Until someone saves it, <see cref="BrandRules.LoadAsync"/> returns defaults seeded from the Ask Kavanii catalogue.
/// </summary>
public sealed class BrandProfile
{
    public int Id { get; set; } = 1;
    public string ProductName { get; set; } = "Kavanii";

    /// <summary>One or two sentences: what Kavanii is.</summary>
    public string? Summary { get; set; }
    public string? WebsiteUrl { get; set; }

    /// <summary>Who buys it: roles, practice sizes.</summary>
    public string? IdealCustomers { get; set; }

    /// <summary>Practice types served, one per line.</summary>
    public string? Specialties { get; set; }

    /// <summary>Where Kavanii is sold, one per line.</summary>
    public string? Regions { get; set; }

    /// <summary>How the copy should sound.</summary>
    public string? Voice { get; set; }

    /// <summary>Claims that may be made (they've been checked), one per line.</summary>
    public string? ApprovedClaims { get; set; }

    /// <summary>Words or phrases that must never appear in marketing copy, one per line.</summary>
    public string? RestrictedTerms { get; set; }

    /// <summary>What may be said about price. Null = don't mention prices.</summary>
    public string? PricingNote { get; set; }

    /// <summary>JSON array of <see cref="BrandFeature"/>.</summary>
    public string FeaturesJson { get; set; } = "[]";

    public string? UpdatedBy { get; set; }
    public DateTime? UpdatedUtc { get; set; }

    public IReadOnlyList<BrandFeature> Features() => BrandRules.ParseFeatures(FeaturesJson);
}

/// <summary>
/// A product feature. <see cref="Keywords"/> are comma-separated phrases a draft might use for it (each word may be the
/// start of a word, e.g. "prescri"); the name is used when there are none.
/// </summary>
public sealed record BrandFeature(string Name, string Status, string? Note, string? Keywords = null);

public static class BrandFeatureStatuses
{
    public const string Available = "available";
    public const string ComingSoon = "coming-soon";
    public const string NotAvailable = "not-available";
    public static readonly string[] All = [Available, ComingSoon, NotAvailable];
}

public sealed record BrandProfileRequest(string? ProductName, string? Summary, string? WebsiteUrl, string? IdealCustomers,
    string? Specialties, string? Regions, string? Voice, string? ApprovedClaims, string? RestrictedTerms,
    string? PricingNote, List<BrandFeature>? Features);

public sealed record BrandCheckRequest(string? Text);

public sealed class BrandProfileConfiguration : IEntityTypeConfiguration<BrandProfile>
{
    public void Configure(EntityTypeBuilder<BrandProfile> e)
    {
        e.ToTable("MarketingBrandProfile");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.ProductName).HasMaxLength(100).IsRequired();
        e.Property(x => x.Summary).HasMaxLength(1500);
        e.Property(x => x.WebsiteUrl).HasMaxLength(300);
        e.Property(x => x.IdealCustomers).HasMaxLength(1000);
        e.Property(x => x.Specialties).HasMaxLength(2000);
        e.Property(x => x.Regions).HasMaxLength(500);
        e.Property(x => x.Voice).HasMaxLength(500);
        e.Property(x => x.ApprovedClaims).HasMaxLength(4000);
        e.Property(x => x.RestrictedTerms).HasMaxLength(4000);
        e.Property(x => x.PricingNote).HasMaxLength(500);
        e.Property(x => x.FeaturesJson).IsRequired();
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

/// <summary>Builds the prompt facts from the brand profile and checks drafts against it (no AI).</summary>
public static partial class BrandRules
{
    public const int MaxFeatures = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Modules that are about running the account, not things to market.</summary>
    private static readonly HashSet<string> SkipModules = new(StringComparer.OrdinalIgnoreCase)
    {
        "Settings", "Support", "Subscription", "Security",
    };

    /// <summary>
    /// Things Kavanii doesn't do, written from the catalogue's "not available" answers. Wording is kept short so it
    /// works as a feature name; staff can change or remove any of them.
    /// </summary>
    private static readonly BrandFeature[] NotOffered =
    [
        new("Recording telehealth consultations", BrandFeatureStatuses.NotAvailable, "Telehealth consultations aren't recorded.", "record telehealth, telehealth recording"),
        new("Prescriptions and scripts", BrandFeatureStatuses.NotAvailable, "Medications can be recorded, but Kavanii can't write prescriptions.", "prescri, e-script, escript"),
        new("Recurring invoices", BrandFeatureStatuses.NotAvailable, "Each invoice is created on its own.", "recurring invoice, recurring billing"),
        new("HICAPS terminals", BrandFeatureStatuses.NotAvailable, "Payments use paired Tyro terminals or online health fund claims.", "hicaps"),
        new("Scheduled bulk SMS and email", BrandFeatureStatuses.NotAvailable, "Bulk messages are sent straight away.", "schedul bulk, bulk later"),
        new("Importing billing history", BrandFeatureStatuses.NotAvailable, "Patients, appointments and clinical notes can be imported; billing history can't.", "import billing, migrat billing, import payment"),
        new("Importing patient documents", BrandFeatureStatuses.NotAvailable, "Uploaded files need malware scanning first.", "import document, migrat document, import file"),
        new("Importing treatment plans", BrandFeatureStatuses.NotAvailable, null, "import treatment plan, migrat treatment plan"),
    ];

    private static readonly Lazy<IReadOnlyList<BrandFeature>> CatalogueFeatures = new(() =>
    {
        try { return FeaturesFrom(AskKavanii.Bundled()); }
        catch (InvalidOperationException) { return NotOffered; }
    });

    /// <summary>One "available" feature per catalogue module (its main screen's purpose as the note), then what isn't offered.</summary>
    public static IReadOnlyList<BrandFeature> FeaturesFrom(AskKavaniiCatalogue catalogue)
    {
        var list = new List<BrandFeature>();
        foreach (var group in (catalogue.Screens ?? []).Where(s => !string.IsNullOrWhiteSpace(s.Module))
                     .GroupBy(s => s.Module!.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            if (SkipModules.Contains(group.Key)) continue;
            // The module's own screen, else one people use day to day (not a settings page), never an "isn't offered" note.
            var main = group
                .Where(s => !string.IsNullOrWhiteSpace(s.Purpose) &&
                            !s.Purpose!.Contains("at the moment", StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => string.Equals(s.Label, group.Key, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(s => (s.Route ?? "").StartsWith("/settings", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(s => s.Route?.Contains(":id") == true ? 1 : 0)
                .FirstOrDefault();
            list.Add(new BrandFeature(group.Key, BrandFeatureStatuses.Available, Short(main?.Purpose, 300)));
        }
        list.AddRange(NotOffered);
        return list;
    }

    /// <summary>The defaults used until someone saves the profile.</summary>
    public static BrandProfile Default() => new()
    {
        ProductName = "Kavanii",
        Summary = "Kavanii is Australian practice-management software for allied health and medical practices: " +
                  "appointments, patients, clinical notes, billing and claims, messages and reports in one place.",
        WebsiteUrl = "https://www.kavanii.com.au",
        IdealCustomers = "Practice owners and practice managers of small to medium allied health and medical practices.",
        Specialties = "Physiotherapy\nChiropractic\nPodiatry\nPsychology\nOccupational therapy\nDental",
        Regions = "Australia",
        Voice = "Plain Australian English, warm and practical. Short sentences. Explain what the practice gets, not how clever the software is.",
        FeaturesJson = JsonSerializer.Serialize(CatalogueFeatures.Value, Json),
    };

    /// <summary>The saved profile, or the defaults when none is saved (not tracked).</summary>
    public static async Task<BrandProfile> LoadAsync(BackOfficeDbContext db, CancellationToken ct) =>
        await db.Set<BrandProfile>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct) ?? Default();

    public static IReadOnlyList<BrandFeature> ParseFeatures(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<BrandFeature>>(json, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    public static string SerializeFeatures(IEnumerable<BrandFeature> features) => JsonSerializer.Serialize(features, Json);

    public static IReadOnlyList<string> Lines(string? s) =>
        (s ?? "").Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? Short(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim();
        return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>
    /// The "approved facts" block for a marketing AI system prompt. Everything the model may say about Kavanii comes
    /// from here; it is told not to add facts of its own.
    /// </summary>
    public static string PromptFacts(BrandProfile p)
    {
        var sb = new StringBuilder();
        var name = string.IsNullOrWhiteSpace(p.ProductName) ? "Kavanii" : p.ProductName.Trim();
        sb.Append($"Approved facts about {name}. Use only these facts about the product; don't add features, numbers, prices or claims of your own.\n");
        if (!string.IsNullOrWhiteSpace(p.Summary)) sb.Append($"What it is: {p.Summary.Trim()}\n");
        if (!string.IsNullOrWhiteSpace(p.WebsiteUrl)) sb.Append($"Website: {p.WebsiteUrl.Trim()}\n");
        if (!string.IsNullOrWhiteSpace(p.IdealCustomers)) sb.Append($"Who it's for: {p.IdealCustomers.Trim()}\n");
        var specialties = Lines(p.Specialties);
        if (specialties.Count > 0) sb.Append($"Practice types: {string.Join(", ", specialties)}\n");
        var regions = Lines(p.Regions);
        if (regions.Count > 0) sb.Append($"Sold in: {string.Join(", ", regions)}\n");
        if (!string.IsNullOrWhiteSpace(p.Voice)) sb.Append($"Voice: {p.Voice.Trim()}\n");
        sb.Append(string.IsNullOrWhiteSpace(p.PricingNote)
            ? "Pricing: don't mention prices or discounts.\n"
            : $"Pricing (say only this): {p.PricingNote.Trim()}\n");

        var features = p.Features();
        void List(string status, string heading)
        {
            var items = features.Where(f => f.Status == status).ToList();
            if (items.Count == 0) return;
            sb.Append(heading).Append('\n');
            foreach (var f in items)
                sb.Append("- ").Append(f.Name.Trim()).Append(f.Note is { Length: > 0 } n ? ": " + Short(n, 200) : "").Append('\n');
        }
        List(BrandFeatureStatuses.Available, "Features available today:");
        List(BrandFeatureStatuses.ComingSoon, "Coming soon (never present these as available today; say \"coming soon\" if you mention them):");
        List(BrandFeatureStatuses.NotAvailable, "Not offered (never say or imply Kavanii does these):");

        var claims = Lines(p.ApprovedClaims);
        sb.Append(claims.Count > 0
            ? "Claims you may make, word for word or close to it:\n" + string.Concat(claims.Select(c => "- " + c + "\n"))
            : "There are no approved claims yet: describe what the features do, without claims about results.\n");
        var restricted = Lines(p.RestrictedTerms);
        if (restricted.Count > 0) sb.Append($"Never use these words or phrases: {string.Join(", ", restricted)}\n");
        return sb.ToString();
    }

    /// <summary>A sentence for prompts that write about pages (SEO text): restricted words and features not to present as available.</summary>
    public static string AvoidLine(BrandProfile p)
    {
        var restricted = Lines(p.RestrictedTerms);
        var notYet = p.Features().Where(f => f.Status != BrandFeatureStatuses.Available).Select(f => f.Name).ToList();
        var sb = new StringBuilder();
        if (restricted.Count > 0) sb.Append($" Never use these words: {string.Join(", ", restricted)}.");
        if (notYet.Count > 0) sb.Append($" Never say or imply the product offers these today: {string.Join(", ", notYet)}.");
        return sb.ToString();
    }

    /// <summary>A short description for keyword ideas: what it is, for whom, where, and what it does.</summary>
    public static string KeywordBrief(BrandProfile p)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(p.Summary)) sb.Append(p.Summary.Trim()).Append('\n');
        if (!string.IsNullOrWhiteSpace(p.IdealCustomers)) sb.Append("For: ").Append(p.IdealCustomers.Trim()).Append('\n');
        if (Lines(p.Specialties) is { Count: > 0 } sp) sb.Append("Practice types: ").Append(string.Join(", ", sp)).Append('\n');
        if (Lines(p.Regions) is { Count: > 0 } rg) sb.Append("Where: ").Append(string.Join(", ", rg)).Append('\n');
        var available = p.Features().Where(f => f.Status == BrandFeatureStatuses.Available).Select(f => f.Name).ToList();
        if (available.Count > 0) sb.Append("Features: ").Append(string.Join(", ", available)).Append('\n');
        return sb.ToString().Trim();
    }

    [GeneratedRegex(@"[^.!?\n]+[.!?]?", RegexOptions.CultureInvariant)]
    private static partial Regex Sentences();

    [GeneratedRegex(@"[\p{L}\p{N}#+]+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    [GeneratedRegex(@"\b(soon|coming|upcoming|later this year|on the way|roadmap)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SoonWords();

    [GeneratedRegex(@"\b(not|no|can't|cannot|can not|doesn't|does not|don't|won't|isn't|without)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NegationWords();

    /// <summary>The phrases that mean this feature: its keywords, or its name.</summary>
    private static IEnumerable<string[]> Phrases(BrandFeature f)
    {
        var raw = string.IsNullOrWhiteSpace(f.Keywords) ? [f.Name] : f.Keywords.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var phrase in raw)
        {
            var words = Words().Matches(phrase.ToLowerInvariant()).Select(m => m.Value)
                .Where(w => w.Length > 2 && w is not ("and" or "the" or "for" or "with")).ToArray();
            if (words.Length > 0) yield return words;
        }
    }

    /// <summary>The sentences of <paramref name="text"/> that mention the feature (every word of a phrase starts a word in the sentence).</summary>
    private static IEnumerable<string> Mentions(BrandFeature f, string text)
    {
        var phrases = Phrases(f).ToList();
        if (phrases.Count == 0) yield break;
        foreach (Match s in Sentences().Matches(text))
        {
            var words = Words().Matches(s.Value.ToLowerInvariant()).Select(m => m.Value).ToList();
            if (phrases.Any(p => p.All(pw => words.Any(w => w.StartsWith(pw, StringComparison.Ordinal)))))
                yield return s.Value.Trim();
        }
    }

    /// <summary>
    /// Checks draft text against the profile: restricted terms; coming-soon features presented as available (no "soon"
    /// in the sentence); features Kavanii doesn't offer mentioned as if it does (no "not", "can't" ... in the sentence).
    /// </summary>
    public static IReadOnlyList<StudioCheck> Check(BrandProfile p, string? text)
    {
        var list = new List<StudioCheck>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        var restricted = Lines(p.RestrictedTerms).Where(t => text.Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
        if (restricted.Count > 0)
            list.Add(new StudioCheck("brand-restricted", StudioCheck.Error,
                $"Uses a term the brand profile restricts: \"{string.Join("\", \"", restricted)}\"."));
        foreach (var f in p.Features())
        {
            if (f.Status == BrandFeatureStatuses.ComingSoon && Mentions(f, text).Any(s => !SoonWords().IsMatch(s)))
                list.Add(new StudioCheck("brand-coming-soon", StudioCheck.Error,
                    $"Presents \"{f.Name}\" as available, but it's coming soon. Say it's coming soon, or take it out."));
            else if (f.Status == BrandFeatureStatuses.NotAvailable && Mentions(f, text).Any(s => !NegationWords().IsMatch(s)))
                list.Add(new StudioCheck("brand-not-offered", StudioCheck.Error,
                    $"Mentions \"{f.Name}\", which Kavanii doesn't offer. Take it out."));
        }
        return list;
    }

    /// <summary>Validates and applies a request to a tracked profile. Returns an error message, or null.</summary>
    public static string? Apply(BrandProfile p, BrandProfileRequest r)
    {
        string? Field(string? value, int max, string label, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(value)) return null;
            var t = value.Trim().Replace("\r\n", "\n");
            if (t.Length > max) error = $"Keep {label} to {max} characters.";
            return t;
        }
        string? Err(string? e, ref string? first) => first ??= e;
        string? first = null;
        var name = Field(r.ProductName, 100, "the product name", out var e1); Err(e1, ref first);
        var summary = Field(r.Summary, 1500, "the summary", out var e2); Err(e2, ref first);
        var website = Field(r.WebsiteUrl, 300, "the website", out var e3); Err(e3, ref first);
        var customers = Field(r.IdealCustomers, 1000, "who it's for", out var e4); Err(e4, ref first);
        var specialties = Field(r.Specialties, 2000, "the practice types", out var e5); Err(e5, ref first);
        var regions = Field(r.Regions, 500, "the regions", out var e6); Err(e6, ref first);
        var voice = Field(r.Voice, 500, "the voice", out var e7); Err(e7, ref first);
        var claims = Field(r.ApprovedClaims, 4000, "the approved claims", out var e8); Err(e8, ref first);
        var restricted = Field(r.RestrictedTerms, 4000, "the restricted terms", out var e9); Err(e9, ref first);
        var pricing = Field(r.PricingNote, 500, "the pricing note", out var e10); Err(e10, ref first);
        if (first is not null) return first;
        if (name is null) return "Enter the product name.";
        if (website is not null && !(Uri.TryCreate(website, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"))
            return "The website must start with http:// or https://.";

        var features = new List<BrandFeature>();
        foreach (var f in r.Features ?? [])
        {
            var fname = f.Name?.Trim();
            if (string.IsNullOrEmpty(fname)) continue;
            if (fname.Length > 100) return $"Keep feature names to 100 characters (\"{fname[..40]}…\").";
            var status = (f.Status ?? "").Trim().ToLowerInvariant();
            if (!BrandFeatureStatuses.All.Contains(status)) return $"Choose available, coming soon or not offered for \"{fname}\".";
            var note = string.IsNullOrWhiteSpace(f.Note) ? null : f.Note.Trim();
            if (note is { Length: > 300 }) return $"Keep the note for \"{fname}\" to 300 characters.";
            var keywords = string.IsNullOrWhiteSpace(f.Keywords) ? null : f.Keywords.Trim();
            if (keywords is { Length: > 300 }) return $"Keep the keywords for \"{fname}\" to 300 characters.";
            if (features.Any(x => string.Equals(x.Name, fname, StringComparison.OrdinalIgnoreCase)))
                return $"\"{fname}\" is listed twice.";
            features.Add(new BrandFeature(fname, status, note, keywords));
        }
        if (features.Count > MaxFeatures) return $"List at most {MaxFeatures} features.";

        static string? Tidy(string? lines) => lines is null ? null
            : string.Join("\n", Lines(lines).Distinct(StringComparer.OrdinalIgnoreCase)) is { Length: > 0 } s ? s : null;
        p.ProductName = name;
        p.Summary = summary;
        p.WebsiteUrl = website;
        p.IdealCustomers = customers;
        p.Specialties = Tidy(specialties);
        p.Regions = Tidy(regions);
        p.Voice = voice;
        p.ApprovedClaims = Tidy(claims);
        p.RestrictedTerms = Tidy(restricted);
        p.PricingNote = pricing;
        p.FeaturesJson = SerializeFeatures(features);
        return null;
    }
}

public static partial class MarketingEndpoints
{
    public const string BrandAuditAction = "marketing.brand";

    private static void MapBrandEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/brand", GetBrand);
        view.MapPost("/brand/check", CheckBrandText);
        manage.MapPut("/brand", UpdateBrand);
        manage.MapGet("/brand/catalogue-features", CatalogueBrandFeatures);
    }

    private static object BrandDto(BrandProfile p, bool saved) => new
    {
        p.ProductName, p.Summary, p.WebsiteUrl, p.IdealCustomers, p.Specialties, p.Regions, p.Voice, p.ApprovedClaims,
        p.RestrictedTerms, p.PricingNote, features = p.Features(), p.UpdatedBy, p.UpdatedUtc, saved,
        statuses = BrandFeatureStatuses.All,
        prompt = BrandRules.PromptFacts(p),
    };

    private static async Task<IResult> GetBrand(BackOfficeDbContext db, CancellationToken ct)
    {
        var saved = await db.Set<BrandProfile>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct);
        return Results.Ok(BrandDto(saved ?? BrandRules.Default(), saved is not null));
    }

    private static async Task<IResult> UpdateBrand(BrandProfileRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Bad("Enter the brand profile.");
        var p = await db.Set<BrandProfile>().FirstOrDefaultAsync(x => x.Id == 1, ct);
        var isNew = p is null;
        p ??= new BrandProfile();
        if (BrandRules.Apply(p, request) is { } error) return Bad(error);
        p.UpdatedBy = StaffName(user);
        p.UpdatedUtc = Now(clock);
        if (isNew) db.Set<BrandProfile>().Add(p);
        await db.SaveChangesAsync(ct);
        var features = p.Features();
        await audit.WriteStaffAsync(user, BrandAuditAction, null, AuditStatus.Success,
            $"brand profile saved: {features.Count(f => f.Status == BrandFeatureStatuses.Available)} available, " +
            $"{features.Count(f => f.Status == BrandFeatureStatuses.ComingSoon)} coming soon, " +
            $"{features.Count(f => f.Status == BrandFeatureStatuses.NotAvailable)} not offered, " +
            $"{BrandRules.Lines(p.ApprovedClaims).Count} approved claims, {BrandRules.Lines(p.RestrictedTerms).Count} restricted terms");
        return Results.Ok(BrandDto(p, true));
    }

    private static async Task<IResult> CheckBrandText(BrandCheckRequest? request, BackOfficeDbContext db, CancellationToken ct)
    {
        var text = request?.Text;
        if (string.IsNullOrWhiteSpace(text)) return Bad("Paste some text to check.");
        if (text.Length > 100_000) return Bad("That's too long to check; paste up to 100,000 characters.");
        var p = await BrandRules.LoadAsync(db, ct);
        var checks = BrandRules.Check(p, text).Concat(StudioRules.ClaimChecks(text)).ToList();
        return Results.Ok(new { checks });
    }

    /// <summary>The features the help catalogue lists, to add ones the saved profile is missing.</summary>
    private static IResult CatalogueBrandFeatures() => Results.Ok(new { features = BrandRules.FeaturesFrom(AskKavanii.Bundled()) });
}
