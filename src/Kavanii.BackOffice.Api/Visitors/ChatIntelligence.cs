using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Visitors;

/// <summary>
/// Website chat intelligence settings (Support → Website chat → Sales questions and insights). Saved in the app, so a
/// change applies straight away. The rule-based parts work without AI; AI (OpenAI by default, see AiPurposes.WebsiteVisitorChat) only words the
/// questions and writes the end-of-chat summary when it's connected.
/// </summary>
public static class ChatIntelligenceSettings
{
    /// <summary>true (default): ask up to three questions in a sales chat while nobody from sales has joined.</summary>
    public const string QualifyKey = "Chat:Intelligence:Qualify";

    /// <summary>true (default): summarise each website chat when it ends (what they wanted, what they use, what was missed).</summary>
    public const string InsightsKey = "Chat:Intelligence:Insights";

    /// <summary>true (default): a qualifying chat makes (or updates) a lead.</summary>
    public const string LeadsKey = "Chat:Intelligence:Leads";

    /// <summary>Practice types Kavanii doesn't support yet (comma separated keys, default "gp,specialist").</summary>
    public const string ComingSoonKey = "Chat:Website:ComingSoon";

    /// <summary>What the chat says to a practice type that's coming soon. Default <see cref="DefaultComingSoonReply"/>.</summary>
    public const string ComingSoonReplyKey = "Chat:Website:ComingSoonReply";

    public const string DefaultComingSoon = "gp,specialist";

    public const string DefaultComingSoonReply =
        "Thanks for letting us know. Kavanii is built for allied health practices today, and support for {type} is on " +
        "our roadmap. We'd love to keep you posted: we've noted your interest, and our team will be in touch when it's ready.";

    public static readonly string[] Keys = [QualifyKey, InsightsKey, LeadsKey, ComingSoonKey, ComingSoonReplyKey];

    public static bool Qualify(IConfiguration c) => c.GetValue(QualifyKey, true);

    public static bool Insights(IConfiguration c) => c.GetValue(InsightsKey, true);

    public static bool Leads(IConfiguration c) => c.GetValue(LeadsKey, true);

    public static IReadOnlySet<string> ComingSoon(IConfiguration c) =>
        (string.IsNullOrWhiteSpace(c[ComingSoonKey]) ? DefaultComingSoon : c[ComingSoonKey]!)
        .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Where(k => PracticeTypes.Find(k) is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static string ComingSoonReply(IConfiguration c, PracticeType type) =>
        (string.IsNullOrWhiteSpace(c[ComingSoonReplyKey]) ? DefaultComingSoonReply : c[ComingSoonReplyKey]!.Trim())
        .Replace("{type}", type.Plural, StringComparison.OrdinalIgnoreCase);

    public static string? Validate(string key, string value) => key switch
    {
        QualifyKey or InsightsKey or LeadsKey => value is "true" or "false" ? null : "Choose on or off.",
        ComingSoonKey => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .All(k => PracticeTypes.Find(k) is not null)
            ? null : "Choose practice types from the list.",
        ComingSoonReplyKey => value.Length <= 500 ? null : "Keep the reply to 500 characters.",
        _ => "This setting can't be changed here.",
    };
}

/// <summary>A kind of practice. <see cref="Specialty"/> is the lead specialty it maps to (scored as today).</summary>
public sealed record PracticeType(string Key, string Label, string Plural, string Group, string Specialty);

/// <summary>
/// The practice types the website chat recognises. Allied health first (what Kavanii is built for); general practice and
/// medical specialists are recorded as interest only while they're "coming soon" (<see cref="ChatIntelligenceSettings.ComingSoon"/>).
/// </summary>
public static partial class PracticeTypes
{
    public const string AlliedGroup = "allied";
    public const string DentalGroup = "dental";
    public const string MedicalGroup = "medical";

    public static readonly PracticeType[] All =
    [
        new("physiotherapy", "Physiotherapy", "physiotherapy practices", AlliedGroup, "physiotherapy"),
        new("chiropractic", "Chiropractic", "chiropractic practices", AlliedGroup, "chiropractic"),
        new("podiatry", "Podiatry", "podiatry practices", AlliedGroup, "podiatry"),
        new("psychology", "Psychology and counselling", "psychology practices", AlliedGroup, "psychology"),
        new("occupational-therapy", "Occupational therapy", "occupational therapy practices", AlliedGroup, "occupational therapy"),
        new("osteopathy", "Osteopathy", "osteopathy practices", AlliedGroup, "osteopathy"),
        new("speech-pathology", "Speech pathology", "speech pathology practices", AlliedGroup, "speech pathology"),
        new("dietetics", "Dietetics and nutrition", "dietetics practices", AlliedGroup, "dietetics"),
        new("exercise-physiology", "Exercise physiology", "exercise physiology practices", AlliedGroup, "exercise physiology"),
        new("massage", "Massage and myotherapy", "massage and myotherapy practices", AlliedGroup, "massage and myotherapy"),
        new("allied-health", "Other allied health", "allied health practices", AlliedGroup, "allied health"),
        new("dental", "Dental", "dental practices", DentalGroup, "dental"),
        new("gp", "General practice", "general practices", MedicalGroup, "general practice"),
        new("specialist", "Medical specialist", "specialist practices", MedicalGroup, "medical specialist"),
    ];

    public static PracticeType? Find(string? key) =>
        key is null ? null : All.FirstOrDefault(t => t.Key.Equals(key.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Label(string? key) => Find(key)?.Label ?? "Not known";

    /// <summary>Specific first: "exercise physiologist" is exercise physiology, not physiotherapy.</summary>
    private static readonly (Regex Pattern, string Key)[] Words =
    [
        (Rx(@"exercise\s+physiolog\w*|\bEPs?\b"), "exercise-physiology"),
        (Rx(@"physio\w*|physical\s+therap\w*"), "physiotherapy"),
        (Rx(@"chiro\w*"), "chiropractic"),
        (Rx(@"podiatr\w*"), "podiatry"),
        (Rx(@"psycholog\w*|counsell?(or|ors|ing)\b|psychotherap\w*"), "psychology"),
        (Rx(@"occupational\s+therap\w*|\bOTs?\b"), "occupational-therapy"),
        (Rx(@"osteo(path\w*)?\b"), "osteopathy"),
        (Rx(@"speech\s+(path\w*|therap\w*)"), "speech-pathology"),
        (Rx(@"dietitian\w*|dietician\w*|dietetic\w*|nutritionist\w*"), "dietetics"),
        (Rx(@"myotherap\w*|massage\s+therap\w*|remedial\s+massage"), "massage"),
        (Rx(@"dentist\w*|dental|orthodont\w*"), "dental"),
        (Rx(@"\bGPs?\b|general\s+practi(ce|tioner)s?|medical\s+cent(re|er)|family\s+doctor"), "gp"),
        (Rx(@"specialist\s+(rooms|practice|clinic)|\b(cardiolog|dermatolog|ophthalmolog|neurolog|gastroenterolog|endocrinolog|rheumatolog|urolog|oncolog|psychiatr|paediatrician|pediatrician|obstetric|gynaecolog|orthopaedic\s+surgeon|surgeon|anaesthet)\w*"), "specialist"),
        (Rx(@"allied\s+health|audiolog\w*|optometr\w*|naturopath\w*|acupunctur\w*|social\s+work\w*"), "allied-health"),
    ];

    private static Regex Rx(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(200));

    /// <summary>The practice type a visitor's message names, or null.</summary>
    public static PracticeType? Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (var (pattern, key) in Words)
            if (pattern.IsMatch(text)) return Find(key);
        return null;
    }
}

/// <summary>What one message tells us about a practice (rules only; no AI).</summary>
public sealed record ChatFacts(
    PracticeType? Type,
    int? Practitioners,
    int? Locations,
    string? Software,
    IReadOnlyList<string> Features,
    IReadOnlyList<string> Pains,
    string? Timeframe,
    string? Phone,
    string? PracticeName,
    bool Pricing,
    bool Migration,
    bool Demo,
    bool Trial);

/// <summary>
/// The rules that read a website chat for sales facts: practice type and size, software in use, features wanted, what's
/// not working, timing, and a business phone. Run on text already cleared of clinical details (<see cref="ClinicalText"/>).
/// </summary>
public static partial class ChatSignals
{
    public static readonly (string Key, string Label, Regex Pattern)[] FeatureWords =
    [
        ("online-booking", "Online booking", Rx(@"online\s+book\w*|book\s+online|self[\s-]?book\w*")),
        ("telehealth", "Telehealth", Rx(@"tele\s?health|video\s+(consult\w*|call\w*|appointment\w*)")),
        ("reminders", "SMS and email reminders", Rx(@"reminder\w*|\bsms\b|text\s+message\w*")),
        ("claiming", "Medicare, HICAPS and health fund claiming", Rx(@"hicaps|medicare\s+claim\w*|claiming|health\s+fund\w*|tyro")),
        ("ndis", "NDIS", Rx(@"\bndis\b")),
        ("workcover", "WorkCover and third party", Rx(@"work\s?cover|third[\s-]party|\bctp\b|\bdva\b")),
        ("invoicing", "Invoicing and payments", Rx(@"invoic\w*|payment\w*|billing")),
        ("notes", "Treatment notes and templates", Rx(@"(treatment|clinical|soap)\s+notes?\s*(template\w*|feature\w*|software)?|note\s+templates?")),
        ("forms", "Online forms and intake", Rx(@"(intake|online|digital|consent)\s+forms?")),
        ("reporting", "Reports", Rx(@"report(s|ing)\b|dashboard\w*|analytics")),
        ("waitlist", "Wait lists", Rx(@"wait\s?list\w*|waiting\s+list\w*")),
        ("accounting", "Xero and MYOB", Rx(@"\bxero\b|\bmyob\b|accounting")),
        ("multi-location", "Several locations", Rx(@"multi[\s-]?(site|location|clinic)|several\s+(locations|clinics|sites)")),
        ("mobile", "Mobile app", Rx(@"mobile\s+app|iphone|android|on\s+my\s+phone")),
        ("exercise", "Exercise programs", Rx(@"exercise\s+(program\w*|prescription\w*)|\bhep\b")),
    ];

    public static readonly (string Key, string Label, Regex Pattern)[] PainWords =
    [
        ("cost", "Too expensive", Rx(@"too\s+(expensive|pricey|much)|price\s+(rise|increase|hike)|cheaper|costs?\s+(too|a\s+lot)")),
        ("ease", "Hard to use", Rx(@"clunky|hard\s+to\s+use|complicated|confusing|not\s+user[\s-]friendly|old[\s-]fashioned|outdated")),
        ("speed", "Slow or unreliable", Rx(@"\bslow\b|crash\w*|outage\w*|down\s+(again|a\s+lot)|unreliable|glitch\w*|bugs?\b")),
        ("support", "Poor support", Rx(@"(bad|poor|no|slow|terrible)\s+(customer\s+)?support|can'?t\s+get\s+(hold\s+of|help)")),
        ("no-shows", "No-shows", Rx(@"no[\s-]shows?|didn'?t\s+turn\s+up|missed\s+appointments?")),
        ("admin", "Too much admin", Rx(@"too\s+much\s+(admin|paperwork)|admin\s+(burden|time)|double\s+(entry|handling|booking)")),
        ("missing", "Missing features", Rx(@"doesn'?t\s+(have|do|support)|missing\s+(feature\w*)?|lack\w*\s+")),
    ];

    private static readonly Dictionary<string, int> NumberWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8,
        ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["fifteen"] = 15, ["twenty"] = 20, ["a couple of"] = 2,
        ["a few"] = 3,
    };

    private static Regex Rx(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(200));

    public static ChatFacts Read(string? text)
    {
        text ??= "";
        var lower = text.ToLowerInvariant();
        return new ChatFacts(
            PracticeTypes.Detect(text),
            Practitioners(text),
            Locations(text),
            Software(lower),
            FeatureWords.Where(f => f.Pattern.IsMatch(text)).Select(f => f.Key).ToList(),
            PainWords.Where(p => p.Pattern.IsMatch(text)).Select(p => p.Key).ToList(),
            Timeframe(text),
            Phone(text),
            PracticeName(text),
            PricingWords().IsMatch(text),
            MigrationWords().IsMatch(text),
            DemoWords().IsMatch(text),
            TrialWords().IsMatch(text));
    }

    public static string FeatureLabel(string key) => FeatureWords.FirstOrDefault(f => f.Key == key).Label ?? key;

    public static string PainLabel(string key) => PainWords.FirstOrDefault(p => p.Key == key).Label ?? key;

    public static int? Practitioners(string text)
    {
        if (SoloWords().IsMatch(text)) return 1;
        var m = PractitionerCount().Match(text);
        return m.Success ? Number(m.Groups["n"].Value) is { } n and >= 1 and <= 500 ? n : null : null;
    }

    public static int? Locations(string text)
    {
        var m = LocationCount().Match(text);
        if (m.Success) return Number(m.Groups["n"].Value) is { } n and >= 1 and <= 200 ? n : null;
        return OneLocation().IsMatch(text) ? 1 : null;
    }

    private static int? Number(string value) =>
        int.TryParse(value, out var n) ? n : NumberWords.TryGetValue(value.Trim(), out var w) ? w : null;

    /// <summary>The software they use now: a competitor by name, or paper/spreadsheets. Null when not said.</summary>
    public static string? Software(string lower)
    {
        if (LeadQualification.CompetitorIn(lower) is { } competitor)
            return string.Join(' ', competitor.Split(' ').Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
        if (PaperWords().IsMatch(lower)) return "Paper or spreadsheets";
        return null;
    }

    public static string? Timeframe(string text)
    {
        if (NowWords().IsMatch(text)) return "now";
        if (SoonWords().IsMatch(text)) return "within 3 months";
        if (LaterWords().IsMatch(text)) return "later";
        if (BrowsingWords().IsMatch(text)) return "just looking";
        return null;
    }

    /// <summary>An Australian business phone number (landline, mobile, 1300/1800), as written.</summary>
    public static string? Phone(string text) =>
        PhoneNumber().Match(text) is { Success: true } m && PhoneNumbers.Normalise(m.Value) is { Length: >= 8 } ? m.Value.Trim() : null;

    public static string? PracticeName(string text)
    {
        var m = NamedPractice().Match(text);
        if (!m.Success) return null;
        var name = m.Groups["name"].Value.Trim().TrimEnd('.', ',', '!', '?');
        return name.Length is >= 3 and <= 100 ? name : null;
    }

    private static readonly string[] FreeMail =
    [
        "gmail.com", "outlook.com", "hotmail.com", "live.com", "live.com.au", "yahoo.com", "yahoo.com.au", "icloud.com",
        "me.com", "bigpond.com", "bigpond.net.au", "optusnet.com.au", "aol.com", "protonmail.com", "proton.me", "msn.com",
        "hotmail.com.au", "outlook.com.au", "iinet.net.au", "tpg.com.au",
    ];

    /// <summary>An email at the practice's own domain (not a free webmail address).</summary>
    public static bool BusinessEmail(string? email) =>
        email?.Split('@') is [_, var domain] && domain.Contains('.') && !FreeMail.Contains(domain.Trim().ToLowerInvariant());

    [GeneratedRegex(@"\b(just\s+me|only\s+me|on\s+my\s+own|by\s+myself|sole\s+(practitioner|trader)|solo\s+(practice|practitioner|clinic|physio|psych)|i\s+work\s+alone)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SoloWords();

    [GeneratedRegex(@"\b(?<n>\d{1,3}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|fifteen|twenty|a\s+couple\s+of|a\s+few)\s+(\w+\s+)?(practitioners?|clinicians?|therapists?|physios?|chiros?|podiatrists?|psychologists?|osteos?|dietitians?|providers?|doctors?|gps|dentists?|staff|people|team\s+members|health\s+professionals)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PractitionerCount();

    [GeneratedRegex(@"\b(?<n>\d{1,2}|one|two|three|four|five|six|seven|eight|nine|ten|twelve|fifteen|twenty|a\s+couple\s+of|a\s+few)\s+(locations?|clinics|sites|branches|practices|rooms)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LocationCount();

    [GeneratedRegex(@"\b(one|a\s+single|just\s+one)\s+(location|clinic|site)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OneLocation();

    [GeneratedRegex(@"\b(paper(\s+diary|\s+based|\s+files)?|spreadsheets?|excel|google\s+calendar|pen\s+and\s+paper|no\s+(software|system))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PaperWords();

    [GeneratedRegex(@"\b(pric(e|es|ing)|cost(s|ing)?|how\s+much|plans?\b|per\s+month|monthly\s+fee|fees?|subscription|quote)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PricingWords();

    [GeneratedRegex(@"\b(migrat\w*|switch\w*\s+(from|over)|mov(e|ing)\s+(from|across|over)|mov(e|ing)\s+(our|my|the|all)\s+(data|patients|records|clients|notes)|import\w*|transfer\w*\s+(our|my|the)?\s*(data|patients|records|clients)|bring\s+(our|my)\s+(data|patients|clients)|convert\w*\s+from)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MigrationWords();

    [GeneratedRegex(@"\b(demo|demonstration|walk\s?through|book\s+a\s+(call|meeting|time)|show\s+me\s+around)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DemoWords();

    [GeneratedRegex(@"\b(free\s+trial|trial|try\s+it|sign\s?up|get\s+started)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrialWords();

    [GeneratedRegex(@"\b(asap|as\s+soon\s+as\s+possible|urgent\w*|right\s+away|this\s+(week|month)|immediately|straight\s+away|our\s+contract\s+(ends|is\s+up))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NowWords();

    [GeneratedRegex(@"\b(next\s+(month|few\s+weeks|couple\s+of\s+months)|in\s+(a\s+few|\d|two|three)\s+(weeks|months)|before\s+(the\s+)?(eofy|end\s+of\s+(the\s+)?financial\s+year|christmas|new\s+year)|this\s+quarter|soon)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SoonWords();

    [GeneratedRegex(@"\b(next\s+year|later\s+(this|next)\s+year|in\s+(6|six|12|twelve)\s+months|no\s+rush|not\s+in\s+a\s+hurry)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LaterWords();

    [GeneratedRegex(@"\b(just\s+(looking|browsing|researching|curious)|having\s+a\s+look|shopping\s+around|comparing)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BrowsingWords();

    [GeneratedRegex(@"(?<![\d+])(?:\+?61[ \-]?|0)[2-478](?:[ \-]?\d){8}(?!\d)|(?<!\d)1[38]00(?:[ \-]?\d){6}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex PhoneNumber();

    [GeneratedRegex(@"\b(?:practice|clinic|business|we're|we\s+are)\s+(?:is\s+)?(?:called|named)\s+(?<name>[A-Z0-9][\w&'’.\-]*(?:\s+[A-Z0-9&][\w&'’.\-]*){0,6})", RegexOptions.CultureInvariant)]
    private static partial Regex NamedPractice();
}

/// <summary>
/// Clinical and patient details in website chats (D2). Medicare and IHI numbers are already removed before anything is
/// kept. Before a chat is used for marketing (the summary, the lead, the dashboard) these stronger rules also remove
/// patient names, dates of birth and any sentence about a patient's health. The transcript itself is left as it is.
/// </summary>
public static partial class ClinicalText
{
    public const string Removed = "[clinical detail removed]";

    /// <summary>True when the text talks about a patient or their health (so it is never used to qualify).</summary>
    public static bool Looks(string? text) =>
        !string.IsNullOrEmpty(text) &&
        (text.Contains(PatientDataMask.Replacement, StringComparison.Ordinal) || DateOfBirth().IsMatch(text) ||
         (PatientWords().IsMatch(text) && HealthWords().IsMatch(text)) || PatientRecord().IsMatch(text));

    /// <summary>The text with patient details removed, sentence by sentence; <paramref name="removed"/> counts them.</summary>
    public static string ForMarketing(string? text, out int removed)
    {
        removed = 0;
        if (string.IsNullOrWhiteSpace(text)) return "";
        var masked = PatientDataMask.Mask(text, out var medicare);
        if (medicare) removed++;
        var count = 0;
        var parts = Sentence().Split(masked).Select(s =>
        {
            if (!Looks(s)) return s;
            count++;
            return Removed;
        }).ToList();
        removed += count;
        var joined = string.Join(" ", parts.Where(s => s.Length > 0));
        return DateOfBirth().Replace(joined, Removed);
    }

    [GeneratedRegex(@"(?<=[.!?\n])\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Sentence();

    [GeneratedRegex(@"\b(patient|client|my\s+(son|daughter|wife|husband|mum|mother|dad|father|child)|he|she|they)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PatientWords();

    [GeneratedRegex(@"\b(diagnos\w*|injur\w*|pain\s+in|symptom\w*|medication\w*|prescri\w*|surgery|condition|disorder|depress\w*|anxiety|adhd|autism|cancer|diabet\w*|fracture\w*|treatment\s+plan|referral\s+for|blood\s+(test|pressure)|mental\s+health|suicid\w*|pregnan\w*|dementia|stroke)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HealthWords();

    [GeneratedRegex(@"\b(patient'?s?\s+(name|details|record|records|notes|file|dob|address|phone|history)|date\s+of\s+birth|\bdob\b|clinical\s+notes?\s+for|health\s+(record|information)\s+(of|for))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PatientRecord();

    [GeneratedRegex(@"\b(0?[1-9]|[12]\d|3[01])[/.\-](0?[1-9]|1[0-2])[/.\-](19|20)\d{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex DateOfBirth();
}

/// <summary>
/// What Kavanii learned from one website chat, kept for Sales and Marketing (never the transcript, which stays on the
/// ticket). Facts build up message by message; the summary fields are filled when the chat ends.
/// </summary>
public sealed class ChatProfile
{
    public Guid ChatId { get; set; }
    public Guid TicketId { get; set; }
    public Guid? WebSessionId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    // ---------- Facts (rules) ----------
    public string? PracticeType { get; set; }
    public string? PracticeName { get; set; }
    public int? PractitionerCount { get; set; }
    public int? LocationCount { get; set; }
    public string? CurrentSoftware { get; set; }

    /// <summary>Comma separated <see cref="ChatSignals.FeatureWords"/> keys.</summary>
    public string? Features { get; set; }

    /// <summary>Comma separated <see cref="ChatSignals.PainWords"/> keys.</summary>
    public string? Pains { get; set; }

    public string? Timeframe { get; set; }
    public string? Phone { get; set; }
    public bool SalesEnquiry { get; set; }
    public bool PricingAsked { get; set; }
    public bool MigrationAsked { get; set; }
    public bool DemoAsked { get; set; }
    public bool TrialAsked { get; set; }
    public bool BookingClicked { get; set; }

    /// <summary>The visitor is an existing customer (matched by email, phone or practice name): never a lead.</summary>
    public bool Customer { get; set; }

    public Guid? CustomerAccountId { get; set; }

    /// <summary>Visitor messages that talked about a patient (not used for anything but this count).</summary>
    public int ClinicalMessages { get; set; }

    // ---------- Questions ----------
    public int QuestionsAsked { get; set; }

    /// <summary>type, size or software: the last question asked.</summary>
    public string? LastQuestion { get; set; }

    /// <summary>The "coming soon" reply was sent (expression of interest).</summary>
    public bool InterestRecorded { get; set; }

    // ---------- Consent (separate from the chat itself) ----------
    public bool EmailConsent { get; set; }
    public bool SmsConsent { get; set; }
    public string? Mobile { get; set; }
    public DateTime? ConsentUtc { get; set; }

    // ---------- Lead ----------
    public Guid? LeadId { get; set; }
    public DateTime? LeadLinkedUtc { get; set; }

    // ---------- End-of-chat summary ----------

    /// <summary>One of <see cref="ChatOutcomes"/>.</summary>
    public string? Outcome { get; set; }

    public string? Summary { get; set; }
    public string? Sentiment { get; set; }
    public string? Objections { get; set; }
    public string? MissedOpportunity { get; set; }
    public string? NextStep { get; set; }
    public bool AiSummary { get; set; }
    public DateTime? AnalysedUtc { get; set; }

    /// <summary>The facts were cleared by retention or on request (the counts on the dashboard stay).</summary>
    public DateTime? ClearedUtc { get; set; }

    public IEnumerable<string> FeatureList => Split(Features);
    public IEnumerable<string> PainList => Split(Pains);

    public static IEnumerable<string> Split(string? csv) =>
        (csv ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public static string? Join(IEnumerable<string> keys) =>
        keys.Distinct().ToList() is { Count: > 0 } list ? string.Join(",", list) : null;
}

public static class ChatOutcomes
{
    public const string Lead = "lead";
    public const string Interest = "interest";
    public const string Customer = "customer";
    public const string Support = "support";
    public const string Browsing = "browsing";
    public static readonly string[] All = [Lead, Interest, Customer, Support, Browsing];

    public static string Label(string? outcome) => outcome switch
    {
        Lead => "Sales lead",
        Interest => "Interest (coming soon)",
        Customer => "Existing customer",
        Support => "Support question",
        _ => "Browsing",
    };
}

internal sealed class ChatProfileConfiguration : IEntityTypeConfiguration<ChatProfile>
{
    public void Configure(EntityTypeBuilder<ChatProfile> e)
    {
        e.ToTable("WebChatProfile");
        e.HasKey(x => x.ChatId);
        e.Property(x => x.PracticeType).HasMaxLength(30);
        e.Property(x => x.PracticeName).HasMaxLength(200);
        e.Property(x => x.CurrentSoftware).HasMaxLength(100);
        e.Property(x => x.Features).HasMaxLength(500);
        e.Property(x => x.Pains).HasMaxLength(300);
        e.Property(x => x.Timeframe).HasMaxLength(30);
        e.Property(x => x.Phone).HasMaxLength(40);
        e.Property(x => x.LastQuestion).HasMaxLength(20);
        e.Property(x => x.Mobile).HasMaxLength(40);
        e.Property(x => x.Outcome).HasMaxLength(20);
        e.Property(x => x.Summary).HasMaxLength(1000);
        e.Property(x => x.Sentiment).HasMaxLength(10);
        e.Property(x => x.Objections).HasMaxLength(500);
        e.Property(x => x.MissedOpportunity).HasMaxLength(300);
        e.Property(x => x.NextStep).HasMaxLength(300);
        e.HasIndex(x => x.TicketId);
        e.HasIndex(x => x.LeadId);
        e.HasIndex(x => x.CreatedUtc);
        e.HasIndex(x => x.AnalysedUtc);
        e.HasOne<SupportChat>().WithOne().HasForeignKey<ChatProfile>(x => x.ChatId).OnDelete(DeleteBehavior.Cascade);
    }
}
