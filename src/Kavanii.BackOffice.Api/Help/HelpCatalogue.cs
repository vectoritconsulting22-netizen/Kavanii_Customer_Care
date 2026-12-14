using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Security;

namespace Kavanii.BackOffice.Api.Help;

// Back Office Help (docs/backoffice-smart-help-plan.md): the written guide to the Back Office itself. Each area is one
// JSON file in Help/Catalogue, embedded at build time and merged here. The panel shows the screen you're on, searches
// the guides in the browser, and Ask answers from them only.

public sealed record HelpFaq(string Q, string A);

public sealed record HelpScreen(string Route, string Label, string Purpose, string[] Permissions, string[] Guides)
{
    public string Area { get; init; } = "";
}

public sealed record HelpGuide(
    string Key, string Title, string Screen, string[] Permissions, bool Starter, string Summary, string[] Steps,
    string[] Tips, HelpFaq[] Faqs, string[] Questions, string[] Keywords, string[] Related)
{
    public string Area { get; init; } = "";
}

public sealed record HelpTerm(string Term, string Meaning, string? Screen);

public sealed record HelpNotAvailable(string[] Words, string Reply);

/// <summary>One catalogue file as written.</summary>
public sealed record HelpCatalogueFile(
    string? Area, List<HelpScreen>? Screens, List<HelpGuide>? Guides, List<HelpTerm>? Terms,
    List<HelpNotAvailable>? NotAvailable);

public sealed partial class HelpCatalogue
{
    /// <summary>Embedded resource names start with this (see the csproj).</summary>
    public const string ResourcePrefix = "Help.Catalogue.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };

    public IReadOnlyList<HelpScreen> Screens { get; }
    public IReadOnlyList<HelpGuide> Guides { get; }
    public IReadOnlyList<HelpTerm> Terms { get; }
    public IReadOnlyList<HelpNotAvailable> NotAvailable { get; }

    /// <summary>Problems found while loading (bad JSON, duplicates, broken references). Tests require none.</summary>
    public IReadOnlyList<string> Problems { get; }

    private readonly Dictionary<string, HelpScreen> screensByRoute;
    private readonly Dictionary<string, HelpGuide> guidesByKey;

    private HelpCatalogue(List<HelpScreen> screens, List<HelpGuide> guides, List<HelpTerm> terms,
        List<HelpNotAvailable> notAvailable, List<string> problems)
    {
        Screens = screens;
        Guides = guides;
        Terms = terms;
        NotAvailable = notAvailable;
        screensByRoute = new Dictionary<string, HelpScreen>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in screens)
            if (!screensByRoute.TryAdd(s.Route, s)) problems.Add($"Screen '{s.Route}' is written twice.");
        guidesByKey = new Dictionary<string, HelpGuide>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in guides)
            if (!guidesByKey.TryAdd(g.Key, g)) problems.Add($"Guide '{g.Key}' is written twice.");

        foreach (var g in guides)
        {
            if (!screensByRoute.ContainsKey(g.Screen)) problems.Add($"Guide '{g.Key}' is on screen '{g.Screen}', which isn't written.");
            foreach (var r in g.Related.Where(r => !guidesByKey.ContainsKey(r)))
                problems.Add($"Guide '{g.Key}' is related to '{r}', which isn't written.");
            if (g.Steps.Length == 0 && g.Faqs.Length == 0) problems.Add($"Guide '{g.Key}' has no steps or FAQs.");
        }
        foreach (var s in screens)
            foreach (var k in s.Guides.Where(k => !guidesByKey.ContainsKey(k)))
                problems.Add($"Screen '{s.Route}' lists guide '{k}', which isn't written.");
        foreach (var t in terms.Where(t => t.Screen is { Length: > 0 } && !screensByRoute.ContainsKey(t.Screen)))
            problems.Add($"Term '{t.Term}' points at screen '{t.Screen}', which isn't written.");
        foreach (var dup in terms.GroupBy(t => t.Term.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            problems.Add($"Term '{dup.Key}' is written {dup.Count()} times.");
        foreach (var p in screens.SelectMany(s => s.Permissions).Concat(guides.SelectMany(g => g.Permissions))
                     .Distinct().Where(p => !Perms.IsKnown(p)))
            problems.Add($"Permission '{p}' doesn't exist.");
        Problems = problems;
    }

    /// <summary>Every catalogue file embedded in this assembly.</summary>
    public static HelpCatalogue LoadEmbedded()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var files = new List<(string, string)>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)).Order())
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            files.Add((name[ResourcePrefix.Length..], reader.ReadToEnd()));
        }
        return Load(files);
    }

    public static HelpCatalogue Load(IEnumerable<(string Name, string Json)> files)
    {
        var screens = new List<HelpScreen>();
        var guides = new List<HelpGuide>();
        var terms = new List<HelpTerm>();
        var notAvailable = new List<HelpNotAvailable>();
        var problems = new List<string>();
        foreach (var (name, json) in files)
        {
            HelpCatalogueFile? file;
            try { file = JsonSerializer.Deserialize<HelpCatalogueFile>(json, Json); }
            catch (JsonException e)
            {
                problems.Add($"{name} isn't valid JSON: {e.Message}");
                continue;
            }
            if (file is null) continue;
            var area = string.IsNullOrWhiteSpace(file.Area) ? Path.GetFileNameWithoutExtension(name) : file.Area.Trim();
            foreach (var s in file.Screens ?? [])
                if (string.IsNullOrWhiteSpace(s.Route)) problems.Add($"{name}: a screen has no route.");
                else screens.Add(Clean(s) with { Area = area });
            foreach (var g in file.Guides ?? [])
                if (string.IsNullOrWhiteSpace(g.Key) || string.IsNullOrWhiteSpace(g.Title)) problems.Add($"{name}: a guide has no key or title.");
                else guides.Add(Clean(g) with { Area = area });
            terms.AddRange((file.Terms ?? []).Where(t => !string.IsNullOrWhiteSpace(t.Term)));
            notAvailable.AddRange((file.NotAvailable ?? []).Where(n => n.Words is { Length: > 0 } && !string.IsNullOrWhiteSpace(n.Reply)));
        }
        return new HelpCatalogue(screens, guides, terms, notAvailable, problems);
    }

    // JSON can leave arrays out; the rest of the code never sees a null.
    private static HelpScreen Clean(HelpScreen s) => s with
    {
        Route = s.Route.Trim().Trim('/'), Label = s.Label ?? s.Route, Purpose = s.Purpose ?? "",
        Permissions = s.Permissions ?? [], Guides = s.Guides ?? [],
    };

    private static HelpGuide Clean(HelpGuide g) => g with
    {
        Screen = (g.Screen ?? "").Trim().Trim('/'), Permissions = g.Permissions ?? [], Summary = g.Summary ?? "",
        Steps = g.Steps ?? [], Tips = g.Tips ?? [], Faqs = g.Faqs ?? [], Questions = g.Questions ?? [],
        Keywords = g.Keywords ?? [], Related = g.Related ?? [],
    };

    public HelpScreen? Screen(string? route) =>
        route is not null && screensByRoute.TryGetValue(route, out var s) ? s : null;

    public HelpGuide? Guide(string key) => guidesByKey.GetValueOrDefault(key);

    /// <summary>
    /// The screen for an address: the longest written route it starts with, so "billing/accounts/3f2a…" finds
    /// "billing/accounts", then "billing". Unknown addresses (or none) find nothing.
    /// </summary>
    public HelpScreen? ScreenFor(string? route)
    {
        var parts = (route ?? "").Replace("#", "").Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var n = parts.Length; n > 0; n--)
            if (Screen(string.Join('/', parts.Take(n))) is { } s) return s;
        return null;
    }

    /// <summary>The thing the Back Office deliberately doesn't do, when the question asks for one.</summary>
    public HelpNotAvailable? NotAvailableFor(string question)
    {
        var q = Normalise(question);
        return NotAvailable.FirstOrDefault(n => n.Words.Any(w => w.Length > 0 && q.Contains(Normalise(w), StringComparison.Ordinal)));
    }

    /// <summary>Guides best matching the question: titles and sample questions count most, then keywords, then the text.</summary>
    public IReadOnlyList<HelpGuide> Search(string query, int take = 6)
    {
        var words = Words(query);
        if (words.Count == 0) return [];
        return Guides
            .Select(g => (Guide: g, Score: Score(g, words)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Guide.Title, StringComparer.OrdinalIgnoreCase)
            .Take(take)
            .Select(x => x.Guide)
            .ToList();
    }

    private static double Score(HelpGuide g, IReadOnlyCollection<string> words)
    {
        var title = Words(g.Title);
        var asked = Words(string.Join(' ', g.Questions));
        var keys = Words(string.Join(' ', g.Keywords));
        var body = Words(g.Summary + " " + string.Join(' ', g.Steps) + " " + string.Join(' ', g.Faqs.Select(f => f.Q + " " + f.A)));
        double score = 0;
        var hit = 0;
        foreach (var w in words)
        {
            var s = (title.Contains(w) ? 3 : 0) + (asked.Contains(w) ? 3 : 0) + (keys.Contains(w) ? 2 : 0) + (body.Contains(w) ? 0.5 : 0);
            if (s > 0) hit++;
            score += s;
        }
        // Matching most of the question beats one word matching everywhere.
        return hit == 0 ? 0 : score * hit / words.Count;
    }

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "are", "can", "do", "does", "for", "from", "get", "how", "i", "in", "is", "it", "me", "my", "of",
        "on", "or", "the", "this", "to", "we", "what", "when", "where", "which", "who", "why", "with", "you", "our", "be",
        "should", "there", "into", "at", "by", "find", "see", "use", "using", "back", "office",
    };

    /// <summary>Lower-case words without stop words, with a light plural/ing trim so "refunds" finds "refund".</summary>
    public static HashSet<string> Words(string? text)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in WordPattern().Matches(Normalise(text ?? "")))
        {
            var w = m.Value;
            if (StopWords.Contains(w)) continue;
            set.Add(Stem(w));
        }
        return set;
    }

    private static string Stem(string w) =>
        w.Length > 5 && w.EndsWith("ing", StringComparison.Ordinal) ? w[..^3]
        : w.Length > 4 && w.EndsWith("ies", StringComparison.Ordinal) ? w[..^3] + "y"
        : w.Length > 3 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal) ? w[..^1]
        : w;

    private static string Normalise(string text) => text.ToLowerInvariant().Replace('’', '\'');

    [GeneratedRegex(@"[a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordPattern();
}
