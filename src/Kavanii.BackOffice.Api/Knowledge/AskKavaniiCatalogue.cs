using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Knowledge;

// Ask Kavanii is the help panel inside the Kavanii practice app. Its catalogue (help-articles.json in the Kavanii
// backend's Kavanii.Services/Help) holds guides written and checked against Kavanii's screens, a description of every
// screen, popular tasks per role and replies for things Kavanii doesn't do. This file reads that catalogue and turns it
// into knowledge base articles; AskKavaniiImporter saves them.

public sealed record AskKavaniiCatalogue(
    string? Version,
    string? AppVersion,
    string? Reviewed,
    List<AskKavaniiGuide>? Articles,
    List<AskKavaniiScreen>? Screens,
    List<AskKavaniiTask>? Tasks,
    List<AskKavaniiNotAvailable>? NotAvailable);

public sealed record AskKavaniiGuide(
    string? Key,
    string? Title,
    string? Module,
    List<string>? Routes,
    List<string>? Roles,
    string? Summary,
    List<AskKavaniiStep>? Steps,
    string? Tip,
    List<AskKavaniiFaq>? Faqs,
    List<string>? Questions,
    List<string>? Keywords,
    List<string>? Related,
    AskKavaniiLink? Link,
    string? RequiredAddon);

public sealed record AskKavaniiStep(string? Title, string? Body);

public sealed record AskKavaniiFaq(string? Question, string? Answer);

public sealed record AskKavaniiLink(string? Label, string? Route);

public sealed record AskKavaniiScreen(
    string? Route, string? Tab, string? Label, string? Module, string? Purpose, List<string>? Questions, List<string>? Articles);

public sealed record AskKavaniiTask(
    string? Key, string? Title, string? Description, string? Article, string? Link, List<string>? Audience, string? RequiredAddon);

public sealed record AskKavaniiNotAvailable(List<string>? Words, string? Reply);

/// <summary>One knowledge base article made from the catalogue, before it's saved.</summary>
public sealed record AskKavaniiArticle(
    string Slug, string Title, string Kind, string Module, string? Summary, string Body, string Tags);

public static partial class AskKavanii
{
    /// <summary>Every imported article's slug starts with this, so a later import finds its own articles.</summary>
    public const string SlugPrefix = "ask-kavanii-";

    /// <summary>The author of imported versions. Not a staff member: it marks a version as Ask Kavanii's own words.</summary>
    public static readonly Guid AuthorId = new("6b1c0f0e-0000-4000-8000-0000000a5c01");

    public const string AuthorName = "Ask Kavanii (Kavanii help)";

    public const string Tag = "ask-kavanii";

    public const string ResourceName = "AskKavanii.help-articles.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private static readonly Dictionary<string, string> AddonNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["KAV-AI-FRONTDESK"] = "AI front desk",
        ["KAV-AI-NOTES"] = "AI notes",
        ["KAV-AI-INSIGHTS"] = "AI insights",
        ["KAV-TELEHEALTH"] = "Telehealth",
    };

    /// <summary>The catalogue shipped with this build (a copy of Ask Kavanii's help-articles.json).</summary>
    public static AskKavaniiCatalogue Bundled()
    {
        using var stream = typeof(AskKavanii).Assembly.GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"The {ResourceName} resource is missing from the build.");
        return Parse(stream);
    }

    public static AskKavaniiCatalogue Parse(Stream stream) =>
        Check(JsonSerializer.Deserialize<AskKavaniiCatalogue>(stream, Json));

    public static AskKavaniiCatalogue Parse(JsonElement element) =>
        Check(element.Deserialize<AskKavaniiCatalogue>(Json));

    private static AskKavaniiCatalogue Check(AskKavaniiCatalogue? catalogue)
    {
        if (catalogue?.Articles is not { Count: > 0 })
            throw new FormatException("That isn't an Ask Kavanii help catalogue: it has no articles.");
        return catalogue;
    }

    /// <summary>Every article the catalogue makes: one per guide, one per area's screens, popular tasks and "not available".</summary>
    public static List<AskKavaniiArticle> Articles(AskKavaniiCatalogue catalogue)
    {
        var guides = (catalogue.Articles ?? [])
            .Where(g => !string.IsNullOrWhiteSpace(g.Key) && !string.IsNullOrWhiteSpace(g.Title))
            .GroupBy(g => Slug(g.Key!)).Select(g => g.First()).ToList();
        var titles = guides.ToDictionary(g => g.Key!, g => g.Title!.Trim(), StringComparer.OrdinalIgnoreCase);

        var result = guides.Select(g => Guide(g, titles)).ToList();

        foreach (var area in (catalogue.Screens ?? [])
                     .Where(s => !string.IsNullOrWhiteSpace(s.Label) && !string.IsNullOrWhiteSpace(s.Purpose))
                     .GroupBy(s => string.IsNullOrWhiteSpace(s.Module) ? "General" : s.Module!.Trim())
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            result.Add(Screens(area.Key, area.ToList(), titles));

        if (catalogue.Tasks is { Count: > 0 } tasks) result.Add(Tasks(tasks, titles));
        if (catalogue.NotAvailable is { Count: > 0 } notAvailable) result.Add(NotAvailable(notAvailable));
        return result;
    }

    private static AskKavaniiArticle Guide(AskKavaniiGuide g, Dictionary<string, string> titles)
    {
        // The quick answer is the article's summary, which the article page shows above the body, so it isn't repeated here.
        var body = new StringBuilder();

        var steps = (g.Steps ?? []).Where(s => Clean(s.Body) is not null || Clean(s.Title) is not null).ToList();
        if (steps.Count > 0)
        {
            body.Append("## How to do it\n\n");
            var n = 1;
            foreach (var step in steps)
            {
                var title = Clean(step.Title);
                var text = Clean(step.Body);
                body.Append(n++).Append(". ");
                if (title is not null) body.Append("**").Append(EndSentence(title)).Append("**").Append(text is null ? "" : " ");
                body.Append(text).Append('\n');
            }
            body.Append('\n');
        }

        if (Clean(g.Tip) is { } tip) body.Append("> **Tip:** ").Append(tip).Append("\n\n");

        var faqs = (g.Faqs ?? []).Where(f => Clean(f.Question) is not null && Clean(f.Answer) is not null).ToList();
        if (faqs.Count > 0)
        {
            body.Append("## Questions people ask\n\n");
            foreach (var faq in faqs)
                body.Append("**").Append(Clean(faq.Question)).Append("**\n").Append(Clean(faq.Answer)).Append("\n\n");
        }

        var notes = new List<string>();
        var roles = (g.Roles ?? []).Select(Clean).OfType<string>().Distinct().ToList();
        if (roles.Count > 0) notes.Add($"Who can do this: {Join(roles)} only.");
        if (Clean(g.RequiredAddon) is { } addon)
            notes.Add($"The practice needs the {(AddonNames.TryGetValue(addon, out var name) ? name : addon)} add-on turned on.");
        if (Where(g) is { } where) notes.Add($"Where in Kavanii: {where}.");
        var related = (g.Related ?? []).Select(k => titles.TryGetValue(k, out var t) ? t : null).OfType<string>().Distinct().ToList();
        if (related.Count > 0) notes.Add($"Related guides: {string.Join("; ", related)}.");
        if (notes.Count > 0)
        {
            body.Append("## Good to know\n\n");
            foreach (var note in notes) body.Append("- ").Append(note).Append('\n');
            body.Append('\n');
        }

        var questions = (g.Questions ?? []).Select(Clean).OfType<string>().Distinct().ToList();
        if (questions.Count > 0)
        {
            body.Append("## Also asked as\n\n");
            foreach (var q in questions) body.Append("- ").Append(q).Append('\n');
            body.Append('\n');
        }

        if (body.Length == 0) body.Append(Clean(g.Summary) ?? g.Title!.Trim());
        var module = ModuleOf(g.Module);
        return new AskKavaniiArticle(SlugPrefix + Slug(g.Key!), Cut(g.Title!.Trim(), KbLimits.Title), KbKinds.Guide, module,
            Summary(g.Summary), Finish(body), Tags([module, .. g.Keywords ?? []]));
    }

    private static string? Where(AskKavaniiGuide g)
    {
        var route = Clean(g.Link?.Route) ?? (g.Routes ?? []).Select(Clean).OfType<string>().FirstOrDefault();
        var label = Clean(g.Link?.Label);
        if (label is not null && label.StartsWith("Open ", StringComparison.OrdinalIgnoreCase)) label = label[5..];
        return (label, route) switch
        {
            (not null, not null) => $"{label} (`{route}`)",
            (not null, null) => label,
            (null, not null) => $"`{route}`",
            _ => null,
        };
    }

    private static AskKavaniiArticle Screens(string module, List<AskKavaniiScreen> screens, Dictionary<string, string> titles)
    {
        var body = new StringBuilder();
        body.Append("What each ").Append(module).Append(" screen in Kavanii is for, from Ask Kavanii's \"Help for this screen\". ")
            .Append("Use it to work out which screen a customer is on and point them to the right guide.\n\n");
        foreach (var s in screens.OrderBy(s => s.Route).ThenBy(s => s.Tab is null ? 0 : 1).ThenBy(s => s.Label))
        {
            body.Append("## ").Append(Clean(s.Label)).Append("\n\n").Append(Clean(s.Purpose)).Append("\n\n");
            var where = Clean(s.Route) is { } route
                ? Clean(s.Tab) is { } tab && !string.Equals(tab, Clean(s.Label), StringComparison.OrdinalIgnoreCase)
                    ? $"`{route}`, {tab} tab"
                    : $"`{route}`"
                : null;
            if (where is not null) body.Append("- Where: ").Append(where).Append('\n');
            var questions = (s.Questions ?? []).Select(Clean).OfType<string>().ToList();
            if (questions.Count > 0) body.Append("- Questions people ask here: ").Append(string.Join(" · ", questions)).Append('\n');
            var guides = (s.Articles ?? []).Select(k => titles.TryGetValue(k, out var t) ? t : null).OfType<string>().Distinct().ToList();
            if (guides.Count > 0) body.Append("- Guides: ").Append(string.Join("; ", guides)).Append('\n');
            body.Append('\n');
        }
        return new AskKavaniiArticle(SlugPrefix + "screens-" + Slug(module), Cut($"{module} screens in Kavanii", KbLimits.Title),
            KbKinds.Guide, Cut(module, KbLimits.Module), $"What each {module} screen in Kavanii is for, and which guides help there.",
            Finish(body), Tags([module, "screens"]));
    }

    private static AskKavaniiArticle Tasks(List<AskKavaniiTask> tasks, Dictionary<string, string> titles)
    {
        var body = new StringBuilder();
        body.Append("The jobs Ask Kavanii offers under \"Popular tasks\", by role. A task only shows for someone whose role has ")
            .Append("permission for it.\n\n");
        foreach (var t in tasks.Where(t => Clean(t.Title) is not null))
        {
            body.Append("## ").Append(Clean(t.Title)).Append("\n\n");
            if (Clean(t.Description) is { } description) body.Append(description).Append("\n\n");
            var who = (t.Audience ?? []).Select(Clean).OfType<string>().Select(Role).Distinct().ToList();
            if (who.Count > 0) body.Append("- Who: ").Append(Join(who)).Append('\n');
            if (Clean(t.Article) is { } key && titles.TryGetValue(key, out var guide)) body.Append("- Guide: ").Append(guide).Append('\n');
            if (Clean(t.RequiredAddon) is { } addon)
                body.Append("- Needs the ").Append(AddonNames.TryGetValue(addon, out var name) ? name : addon).Append(" add-on\n");
            body.Append('\n');
        }
        return new AskKavaniiArticle(SlugPrefix + "popular-tasks", "Popular tasks in Kavanii by role", KbKinds.Guide, "General",
            "The everyday jobs each role does in Kavanii, and the guide for each.", Finish(body), Tags(["general", "tasks", "roles"]));
    }

    private static AskKavaniiArticle NotAvailable(List<AskKavaniiNotAvailable> items)
    {
        var body = new StringBuilder();
        body.Append("Things customers ask for that Kavanii doesn't do, or does differently, with the answer Ask Kavanii gives. ")
            .Append("Use the same wording so customers hear one answer.\n\n");
        foreach (var item in items.Where(i => Clean(i.Reply) is not null))
        {
            var words = (item.Words ?? []).Select(Clean).OfType<string>().ToList();
            body.Append("- ");
            if (words.Count > 0) body.Append("**Asked about ").Append(string.Join(", ", words)).Append(":** ");
            body.Append(Clean(item.Reply)).Append('\n');
        }
        return new AskKavaniiArticle(SlugPrefix + "not-available", "Things Kavanii doesn't do (yet)", KbKinds.Faq, "General",
            "Features customers ask for that Kavanii doesn't have, and what to tell them.", Finish(body),
            Tags(["general", "not available", "feature requests"]));
    }

    // ---------- Text helpers ----------

    private static string ModuleOf(string? module) =>
        Cut(Clean(module) ?? "General", KbLimits.Module);

    private static string Role(string role) => role.Length == 0 ? role : char.ToUpperInvariant(role[0]) + role[1..];

    private static string Join(List<string> items) => items.Count switch
    {
        0 => "",
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
    };

    private static string? Clean(string? text)
    {
        var t = (text ?? "").Replace("\r\n", "\n").Trim();
        return t.Length == 0 ? null : t;
    }

    private static string EndSentence(string text) => text.EndsWith('.') || text.EndsWith('?') || text.EndsWith('!') ? text : text + ".";

    private static string? Summary(string? summary) => Clean(summary) is { } s ? Cut(s, KbLimits.Summary) : null;

    private static string Finish(StringBuilder body) => Cut(body.ToString().TrimEnd(), KbLimits.Body);

    /// <summary>At most <paramref name="max"/> characters, cut at a word where possible.</summary>
    internal static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        var cut = text[..(max - 1)];
        var space = cut.LastIndexOf(' ');
        if (space > max / 2) cut = cut[..space];
        return cut.TrimEnd() + "…";
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NotSlugChars();

    [GeneratedRegex(@"[^a-z0-9 _\-]+")]
    private static partial Regex NotTagChars();

    internal static string Slug(string text)
    {
        var slug = NotSlugChars().Replace(text.ToLowerInvariant(), "-").Trim('-');
        var max = KbLimits.Slug - SlugPrefix.Length - "screens-".Length;
        if (slug.Length > max) slug = slug[..max].TrimEnd('-');
        return slug.Length == 0 ? "article" : slug;
    }

    /// <summary>"ask-kavanii" plus the given words as tags, within the knowledge base's tag rules.</summary>
    internal static string Tags(IEnumerable<string?> words)
    {
        var tags = new List<string> { Tag };
        var length = Tag.Length;
        foreach (var word in words)
        {
            var tag = NotTagChars().Replace((word ?? "").ToLowerInvariant(), " ").Trim(' ', '_', '-');
            while (tag.Contains("  ")) tag = tag.Replace("  ", " ");
            if (tag.Length == 0 || tag.Length > KnowledgeEndpoints.MaxTagLength || tags.Contains(tag)) continue;
            if (tags.Count >= KnowledgeEndpoints.MaxTags || length + 1 + tag.Length > KbLimits.Tags) break;
            tags.Add(tag);
            length += 1 + tag.Length;
        }
        return string.Join(",", tags);
    }
}
