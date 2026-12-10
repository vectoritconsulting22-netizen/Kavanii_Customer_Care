using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record ScoreReason(string Label, int Points);

public sealed record LeadScore(int Score, IReadOnlyList<ScoreReason> Reasons);

/// <summary>A failed (or passed) compliance check, shown to staff.</summary>
public sealed record ComplianceCheck(string Id, string Label, bool Passed, string Detail);

/// <summary>Plain rules for market research, lead scoring and consent. Weights are here so they're easy to review.</summary>
public static partial class MarketingRules
{
    /// <summary>Cached Places content older than this is re-fetched (or cleared). Google allows lat/lng for 30 days.</summary>
    public const int PlaceCacheDays = 30;

    public static readonly string[] Specialties =
    [
        "physiotherapy", "chiropractic", "podiatry", "psychology", "dental", "occupational therapy", "osteopathy",
        "speech pathology", "dietetics", "exercise physiology", "massage and myotherapy", "general practice",
        "medical specialist", "allied health", "ophthalmology",
    ];

    /// <summary>Kavanii's best-fit specialties (allied health), worth the most points.</summary>
    private static readonly HashSet<string> CoreSpecialties =
    [
        "physiotherapy", "chiropractic", "podiatry", "psychology", "occupational therapy", "osteopathy",
        "speech pathology", "dietetics", "exercise physiology", "massage and myotherapy",
    ];

    private static readonly (string Pattern, string Specialty)[] SpecialtyWords =
    [
        ("physio", "physiotherapy"), ("chiropract", "chiropractic"), ("chiro", "chiropractic"),
        ("podiat", "podiatry"), ("foot", "podiatry"), ("psycholog", "psychology"), ("counsel", "psychology"),
        ("dentist", "dental"), ("dental", "dental"), ("orthodont", "dental"),
        ("occupational therap", "occupational therapy"), ("osteopath", "osteopathy"), ("osteo", "osteopathy"),
        ("speech", "speech pathology"), ("dietitian", "dietetics"), ("nutrition", "dietetics"),
        ("exercise physiolog", "exercise physiology"), ("myotherap", "massage and myotherapy"),
        ("massage", "massage and myotherapy"), ("medical centre", "general practice"), ("gp", "general practice"),
        ("doctor", "general practice"), ("clinic", ""),
    ];

    /// <summary>Guesses a specialty from Google place types and the practice name. Null when nothing fits.</summary>
    public static string? GuessSpecialty(string? name, IEnumerable<string>? types)
    {
        var typeList = types?.ToList() ?? [];
        if (typeList.Contains("physiotherapist")) return "physiotherapy";
        if (typeList.Contains("chiropractor")) return "chiropractic";
        if (typeList.Contains("dentist") || typeList.Contains("dental_clinic")) return "dental";
        if (typeList.Contains("psychologist")) return "psychology";
        var text = " " + (name ?? "").ToLowerInvariant() + " ";
        foreach (var (pattern, specialty) in SpecialtyWords)
        {
            if (specialty.Length == 0) continue;
            var hit = pattern == "gp" ? text.Contains(" gp ") : text.Contains(pattern);
            if (hit) return specialty;
        }
        if (typeList.Contains("doctor")) return "general practice";
        return null;
    }

    /// <summary>For name matching: lower case, no punctuation, without "pty ltd", "the", "clinic"...</summary>
    public static string NormaliseName(string? name)
    {
        var text = NonWord().Replace((name ?? "").ToLowerInvariant().Replace("&", " and "), " ");
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w is not ("pty" or "ltd" or "limited" or "the" or "and" or "clinic" or "centre" or "center"
                or "practice" or "group"));
        return string.Join(' ', words);
    }

    private static readonly HashSet<string> SharedEmailDomains =
    [
        "gmail.com", "outlook.com", "hotmail.com", "live.com", "yahoo.com", "yahoo.com.au", "bigpond.com",
        "bigpond.net.au", "icloud.com", "me.com", "optusnet.com.au", "iinet.net.au", "tpg.com.au", "outlook.com.au",
        "hotmail.com.au", "proton.me", "protonmail.com",
    ];

    /// <summary>"https://www.SmithPhysio.com.au/about" is "smithphysio.com.au". Null for nothing usable.</summary>
    public static string? Domain(string? urlOrEmail)
    {
        if (string.IsNullOrWhiteSpace(urlOrEmail)) return null;
        var text = urlOrEmail.Trim().ToLowerInvariant();
        if (text.Contains('@') && !text.Contains("://")) text = text[(text.LastIndexOf('@') + 1)..];
        else
        {
            if (!text.Contains("://")) text = "https://" + text;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
            text = uri.Host;
        }
        if (text.StartsWith("www.")) text = text[4..];
        return text.Length == 0 || SharedEmailDomains.Contains(text) ? null : text;
    }

    // ---------- Customer matching ----------

    public sealed record CustomerIndex(
        Dictionary<string, Guid> ByPhone,
        Dictionary<string, Guid> ByDomain,
        Dictionary<string, Guid> ByEmail,
        Dictionary<string, Guid> ByName)
    {
        /// <summary>The account this business already is, and how we know. Null when it isn't a customer.</summary>
        public (Guid AccountId, string By)? Match(string? name, string? phone, string? website, string? email = null)
        {
            if (PhoneNumbers.Normalise(phone) is { Length: >= 8 } digits && ByPhone.TryGetValue(digits, out var p))
                return (p, "phone");
            if (email is not null && ByEmail.TryGetValue(email.Trim().ToLowerInvariant(), out var e)) return (e, "email");
            if (Domain(website) is { } d && ByDomain.TryGetValue(d, out var w)) return (w, "website");
            if (Domain(email) is { } ed && ByDomain.TryGetValue(ed, out var w2)) return (w2, "website");
            if (NormaliseName(name) is { Length: >= 3 } n && ByName.TryGetValue(n, out var a)) return (a, "name");
            return null;
        }
    }

    /// <summary>
    /// Every existing customer (every BillingAccount, any status: we never prospect former customers either), keyed by
    /// contact phone, contact email and its domain, and normalised practice name. BillingAccount holds no postcode, so
    /// name matching is on the normalised name alone.
    /// </summary>
    public static async Task<CustomerIndex> CustomerIndexAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var accounts = await db.BillingAccounts.AsNoTracking().Select(a => new { a.Id, a.PracticeName }).ToListAsync(ct);
        var contacts = await db.Set<CustomerContact>().AsNoTracking().Where(c => !c.IsArchived)
            .Select(c => new { c.AccountId, c.PhoneDigits, c.Email }).ToListAsync(ct);
        var byPhone = new Dictionary<string, Guid>();
        var byDomain = new Dictionary<string, Guid>();
        var byEmail = new Dictionary<string, Guid>();
        var byName = new Dictionary<string, Guid>();
        foreach (var a in accounts)
            if (NormaliseName(a.PracticeName) is { Length: >= 3 } n) byName.TryAdd(n, a.Id);
        foreach (var c in contacts)
        {
            if (c.PhoneDigits is { Length: >= 8 } p) byPhone.TryAdd(p, c.AccountId);
            if (c.Email is { } email)
            {
                byEmail.TryAdd(email.ToLowerInvariant(), c.AccountId);
                if (Domain(email) is { } d) byDomain.TryAdd(d, c.AccountId);
            }
        }
        return new CustomerIndex(byPhone, byDomain, byEmail, byName);
    }

    /// <summary>
    /// Links won leads (waiting for a Kavanii sign-up) to the customer they became, by phone, email, website domain or
    /// name. Call after new BillingAccounts arrive (the daily job does). Returns how many were linked.
    /// </summary>
    public static async Task<int> LinkWonLeadsAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var waiting = await db.Set<Lead>().Where(l => l.Status == LeadStatuses.Won && l.LinkedAccountId == null)
            .ToListAsync(ct);
        if (waiting.Count == 0) return 0;
        var index = await CustomerIndexAsync(db, ct);
        var linked = 0;
        foreach (var lead in waiting)
        {
            if (index.Match(lead.PracticeName, lead.ContactPhone, lead.Website, lead.ContactEmail) is not { } m) continue;
            lead.LinkedAccountId = m.AccountId;
            lead.UpdatedUtc = now;
            linked++;
        }
        if (linked > 0) await db.SaveChangesAsync(ct);
        return linked;
    }

    // ---------- Lead scoring ----------

    /// <summary>
    /// Rule-based score, 0 to 100: specialty fit (up to 25), size (up to 20), reviews and rating (up to 15), website
    /// (10), near existing customers (up to 10), engagement and consent (up to 20). Do-not-contact scores 0.
    /// </summary>
    /// <summary>Points for a lead whose contact clicked a link in one of our marketing emails.</summary>
    public const int EngagedPoints = 10;

    public static LeadScore Score(Lead lead, IReadOnlyList<(double Lat, double Lng)> customerLocations,
        ScoreWeights? weights = null)
    {
        var w = weights ?? ScoreWeights.Default;
        var reasons = new List<ScoreReason>();
        if (lead.Status == LeadStatuses.DoNotContact)
            return new LeadScore(0, [new ScoreReason("Do not contact", 0)]);

        var specialty = lead.Specialty?.Trim().ToLowerInvariant();
        if (specialty is not null && CoreSpecialties.Contains(specialty))
            reasons.Add(new ScoreReason($"Core specialty ({specialty})", w[ScoreWeights.CoreSpecialty]));
        else if (specialty is not null && Specialties.Contains(specialty))
            reasons.Add(new ScoreReason($"Supported specialty ({specialty})", w[ScoreWeights.SupportedSpecialty]));
        else if (specialty is not null) reasons.Add(new ScoreReason("Other specialty", w[ScoreWeights.OtherSpecialty]));

        switch (lead.SizeEstimate)
        {
            case LeadSizes.Solo: reasons.Add(new ScoreReason("Solo practitioner", w[ScoreWeights.SizeSolo])); break;
            case LeadSizes.Small: reasons.Add(new ScoreReason("Small practice (2 to 5)", w[ScoreWeights.SizeSmall])); break;
            case LeadSizes.Medium: reasons.Add(new ScoreReason("Medium practice (6 to 15)", w[ScoreWeights.SizeMedium])); break;
            case LeadSizes.Large: reasons.Add(new ScoreReason("Large practice (16 or more)", w[ScoreWeights.SizeLarge])); break;
        }

        if (lead.ReviewCount is >= 50) reasons.Add(new ScoreReason($"{lead.ReviewCount} Google reviews", w[ScoreWeights.Reviews50]));
        else if (lead.ReviewCount is >= 10) reasons.Add(new ScoreReason($"{lead.ReviewCount} Google reviews", w[ScoreWeights.Reviews10]));
        if (lead.Rating is >= 4.5) reasons.Add(new ScoreReason($"Rated {lead.Rating:0.0}", w[ScoreWeights.Rating45]));

        if (!string.IsNullOrWhiteSpace(lead.Website)) reasons.Add(new ScoreReason("Has a website", w[ScoreWeights.Website]));

        if (lead.Latitude is { } lat && lead.Longitude is { } lng && customerLocations.Count > 0)
        {
            var nearest = customerLocations.Min(c => DistanceKm(lat, lng, c.Lat, c.Lng));
            if (nearest <= 10) reasons.Add(new ScoreReason($"Customer within {Math.Ceiling(nearest)} km", w[ScoreWeights.CustomerWithin10]));
            else if (nearest <= 25) reasons.Add(new ScoreReason($"Customer within {Math.Ceiling(nearest)} km", w[ScoreWeights.CustomerWithin25]));
        }

        switch (lead.Status)
        {
            case LeadStatuses.Proposal: reasons.Add(new ScoreReason("Proposal sent", w[ScoreWeights.Proposal])); break;
            case LeadStatuses.DemoCompleted: reasons.Add(new ScoreReason("Demo completed", w[ScoreWeights.DemoCompleted])); break;
            case LeadStatuses.DemoBooked: reasons.Add(new ScoreReason("Demo booked", w[ScoreWeights.DemoBooked])); break;
            case LeadStatuses.Interested: reasons.Add(new ScoreReason("Interested", w[ScoreWeights.Interested])); break;
            case LeadStatuses.FollowUp: reasons.Add(new ScoreReason("Following up", w[ScoreWeights.FollowUp])); break;
            case LeadStatuses.Contacted: reasons.Add(new ScoreReason("Contacted", w[ScoreWeights.Contacted])); break;
            case LeadStatuses.Researching: reasons.Add(new ScoreReason("Being researched", w[ScoreWeights.Researching])); break;
        }
        if (lead.EmailConsent || lead.CallConsent) reasons.Add(new ScoreReason("Agreed to hear from us", w[ScoreWeights.Consent]));
        if (lead.EngagedUtc is not null) reasons.Add(new ScoreReason("Clicked a marketing email", w[ScoreWeights.EmailEngaged]));

        reasons.RemoveAll(r => r.Points == 0);
        return new LeadScore(Math.Clamp(reasons.Sum(r => r.Points), 0, 100), reasons);
    }

    public static double DistanceKm(double lat1, double lng1, double lat2, double lng2)
    {
        const double r = 6371;
        double Rad(double d) => d * Math.PI / 180;
        var dLat = Rad(lat2 - lat1);
        var dLng = Rad(lng2 - lng1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return 2 * r * Math.Asin(Math.Sqrt(a));
    }

    /// <summary>Where our customers are: places matched to a customer, and won leads linked to one.</summary>
    public static async Task<List<(double Lat, double Lng)>> CustomerLocationsAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var places = await db.Set<MarketPlace>().AsNoTracking()
            .Where(p => p.MatchedAccountId != null && p.Latitude != null && p.Longitude != null)
            .Select(p => new { p.Latitude, p.Longitude }).ToListAsync(ct);
        var leads = await db.Set<Lead>().AsNoTracking()
            .Where(l => l.LinkedAccountId != null && l.Latitude != null && l.Longitude != null)
            .Select(l => new { l.Latitude, l.Longitude }).ToListAsync(ct);
        return places.Select(p => (p.Latitude!.Value, p.Longitude!.Value))
            .Concat(leads.Select(l => (l.Latitude!.Value, l.Longitude!.Value))).ToList();
    }

    /// <summary>The top <paramref name="perArea"/> open leads in each area (suburb and state), best first.</summary>
    public static List<Lead> Shortlist(IEnumerable<Lead> leads, int perArea) =>
        leads.Where(l => LeadStatuses.Open.Contains(l.Status) && l.LinkedAccountId == null)
            .GroupBy(l => (l.State ?? "").ToUpperInvariant() + "|" + (l.Suburb ?? "").ToLowerInvariant())
            .SelectMany(g => g.OrderByDescending(l => l.Score).ThenBy(l => l.PracticeName).Take(perArea))
            .OrderBy(l => l.State).ThenBy(l => l.Suburb).ThenByDescending(l => l.Score)
            .ToList();

    // ---------- Calls ----------

    /// <summary>
    /// Whether staff may call this lead. Business-to-business calls don't need consent, but we never call a number on
    /// the Do Not Call Register or that asked us not to, nor a lead marked do-not-contact.
    /// </summary>
    public static (bool Allowed, string Reason) CanCall(Lead lead, bool phoneSuppressed)
    {
        if (string.IsNullOrWhiteSpace(lead.ContactPhone)) return (false, "There's no phone number.");
        if (lead.Status == LeadStatuses.DoNotContact) return (false, "This lead is marked do not contact.");
        if (lead.DoNotCall) return (false, "This number is on the Do Not Call list.");
        if (phoneSuppressed) return (false, "This number asked not to be contacted.");
        return (true, lead.CallConsent ? "They agreed to calls." : "Business call allowed (not on Do Not Call).");
    }

    public static string CallLink(Lead lead) =>
        $"#/calls?dial={Uri.EscapeDataString(lead.ContactPhone ?? "")}&relatedType=lead&relatedId={lead.Id}";

    // ---------- Spam Act 2003 ----------

    /// <summary>
    /// The Spam Act's three rules for a commercial email or SMS: consent (checked per recipient), sender identification,
    /// and a working unsubscribe. Plus our own rule that the content must be approved by a second person.
    /// </summary>
    public static List<ComplianceCheck> CampaignChecks(MarketingCampaign c, ContentDraft? content, MarketingSettings s)
    {
        var checks = new List<ComplianceCheck>();
        var message = CampaignChannels.IsMessage(c.Channel);
        checks.Add(content is null
            ? new ComplianceCheck("content", "Approved content", false, "Link a content draft.")
            : content.Status is ContentStatuses.Approved or ContentStatuses.Published
                ? new ComplianceCheck("content", "Approved content", true, $"\"{content.Title}\" is {content.Status}.")
                : new ComplianceCheck("content", "Approved content", false, $"\"{content.Title}\" is {content.Status}; it needs approval."));
        if (!message) return checks;

        checks.Add(new ComplianceCheck("consent", "Consent", true,
            "Only recipients with express consent (leads) or an existing customer relationship (inferred consent) " +
            "are included; unsubscribed, do-not-contact and suppressed addresses are always left out."));
        checks.Add(s.SenderName is not null && s.SenderContact is not null
            ? new ComplianceCheck("identify", "Sender identification", true, $"Sent as {s.SenderName} ({s.SenderContact}).")
            : new ComplianceCheck("identify", "Sender identification", false,
                "Add Marketing:SenderName and Marketing:SenderContact so every message says who sent it and how to reach us."));
        checks.Add(s.PublicBaseUrl is not null
            ? new ComplianceCheck("unsubscribe", "Working unsubscribe", true,
                "Every message gets its own unsubscribe link, honoured straight away (well within the 5 working days allowed).")
            : new ComplianceCheck("unsubscribe", "Working unsubscribe", false,
                "Add Marketing:PublicBaseUrl so each message can carry a working unsubscribe link."));
        return checks;
    }

    /// <summary>The footer added to every commercial email or SMS: who sent it, and how to unsubscribe.</summary>
    public static string Footer(MarketingSettings s, string unsubscribeUrl) =>
        $"Sent by {s.SenderName}, {s.SenderContact}. Unsubscribe: {unsubscribeUrl}";

    // ---------- Content approval ----------

    /// <summary>A second person must approve. Platform Owners may approve their own work.</summary>
    public static string? CannotApprove(ContentDraft draft, Guid approverId, bool approverIsPlatformOwner)
    {
        if (draft.Status != ContentStatuses.InReview) return "Only content in review can be approved.";
        if (draft.OwnerId == approverId && !approverIsPlatformOwner)
            return "Someone other than the author must approve it.";
        return null;
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonWord();
}
