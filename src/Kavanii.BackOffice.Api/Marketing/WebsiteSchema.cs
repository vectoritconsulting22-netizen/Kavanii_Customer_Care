using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>What the schema needs to know about the business (from the Brand profile and settings).</summary>
public sealed record WebsiteSchemaInfo(string OrganisationName, string? OrganisationUrl, string? OrganisationDescription);

/// <param name="Json">The compact JSON-LD, or null when it's off or has problems.</param>
/// <param name="Problems">Why it can't be used (empty when valid).</param>
public sealed record WebsiteSchemaResult(string? Json, bool Enabled, IReadOnlyList<string> Problems);

/// <summary>
/// Builds the JSON-LD (schema.org) that goes in a published page's front matter as <c>schema</c>, and checks it. Nothing is
/// invented: prices only come from settings, there are no ratings, and a page that fails the checks goes out without it.
/// </summary>
public static partial class WebsiteSchema
{
    public static WebsiteSchemaResult Generate(WebsiteDocument doc, WebsiteSettings s)
    {
        if (doc.SchemaInfo is not { } info) return new(null, false, []);
        if (!s.SchemaEnabled) return new(null, false, []);
        var problems = new List<string>();
        if (s.SiteUrl is null)
        {
            problems.Add("Add the website address in Admin → Settings so the schema can use full web addresses.");
            return new(null, true, problems);
        }

        var slug = WebsitePublisher.Slug(doc.SlugHint ?? doc.Title);
        var isPage = doc.Kind == WebsiteDocumentKinds.Page;
        var prefix = isPage ? s.PagesUrlPrefix : s.BlogUrlPrefix;
        var site = s.SiteUrl;
        var url = $"{site}{prefix}/{slug}";
        var orgUrl = (info.OrganisationUrl ?? site).TrimEnd('/');
        var orgId = orgUrl + "/#organization";
        var date = doc.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string? imageUrl = doc.Image is { } img ? $"{site}{s.ImagesUrl}/{slug}.{img.Extension}" : null;

        var org = Obj(("@type", "Organization"), ("@id", orgId), ("name", info.OrganisationName), ("url", orgUrl),
            ("description", Clean(info.OrganisationDescription)));
        var graph = new JsonArray { org };

        if (isPage)
        {
            var app = Obj(("@type", "SoftwareApplication"), ("@id", url + "#software"), ("name", info.OrganisationName),
                ("url", url), ("description", Clean(doc.Description)), ("applicationCategory", "BusinessApplication"),
                ("operatingSystem", "Web"));
            if (s.PriceAud is { } price)
                app["offers"] = Obj(("@type", "Offer"), ("price", price.ToString("0.##", CultureInfo.InvariantCulture)),
                    ("priceCurrency", "AUD"), ("url", url));
            graph.Add(app);
            graph.Add(Breadcrumbs([("Home", site), (doc.Title, url)]));
        }
        else
        {
            var post = Obj(("@type", "BlogPosting"), ("@id", url + "#article"), ("headline", Cut(doc.Title, 110)),
                ("description", Clean(doc.Description)), ("datePublished", date), ("dateModified", date),
                ("inLanguage", "en-AU"), ("url", url), ("keywords", Clean(doc.Keyword)));
            post["author"] = Obj(("@type", "Organization"), ("name", info.OrganisationName), ("url", orgUrl));
            post["publisher"] = Obj(("@id", orgId));
            if (imageUrl is not null) post["image"] = new JsonArray(imageUrl);
            post["mainEntityOfPage"] = Obj(("@type", "WebPage"), ("@id", url));
            graph.Add(post);
            var crumbs = new List<(string, string)> { ("Home", site) };
            if (prefix.Length > 0) crumbs.Add(("Blog", site + prefix));
            crumbs.Add((doc.Title, url));
            graph.Add(Breadcrumbs(crumbs));
            if (Faq(doc.Body) is { Count: > 0 } faq)
            {
                var entities = new JsonArray();
                foreach (var (q, a) in faq)
                    entities.Add(Obj(("@type", "Question"), ("name", q),
                        ("acceptedAnswer", Obj(("@type", "Answer"), ("text", a)))));
                graph.Add(new JsonObject { ["@type"] = "FAQPage", ["@id"] = url + "#faq", ["mainEntity"] = entities });
            }
        }

        var root = new JsonObject { ["@context"] = "https://schema.org", ["@graph"] = graph };
        problems.AddRange(Validate(root));
        return new(problems.Count == 0 ? root.ToJsonString() : null, true, problems);
    }

    /// <summary>The questions and answers under an H2 "FAQ" or "Frequently asked questions" (H3 per question).</summary>
    public static List<(string Question, string Answer)> Faq(string body)
    {
        var result = new List<(string, string)>();
        var inFaq = false;
        string? question = null;
        var answer = new List<string>();
        void Flush()
        {
            if (question is not null && Plain(string.Join(" ", answer)) is { Length: > 0 } text) result.Add((Plain(question), text));
            question = null;
            answer.Clear();
        }
        foreach (var raw in body.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("## ") || line == "##")
            {
                Flush();
                inFaq = FaqHeading().IsMatch(line);
            }
            else if (!inFaq) continue;
            else if (line.StartsWith("### "))
            {
                Flush();
                question = line[4..];
            }
            else if (question is not null && line.Length > 0) answer.Add(line);
        }
        Flush();
        return result;
    }

    /// <summary>Required fields present, web addresses absolute, nothing empty. Returns plain-language problems.</summary>
    public static List<string> Validate(JsonNode root)
    {
        var problems = new List<string>();
        var graph = root["@graph"] as JsonArray;
        if (graph is null || graph.Count == 0)
        {
            problems.Add("The schema has nothing in it.");
            return problems;
        }
        foreach (var node in graph.OfType<JsonObject>())
        {
            var type = node["@type"]?.GetValue<string>() ?? "";
            string[] required = type switch
            {
                "Organization" => ["name", "url"],
                "BlogPosting" => ["headline", "description", "datePublished", "dateModified", "author", "publisher", "mainEntityOfPage"],
                "SoftwareApplication" => ["name", "applicationCategory", "operatingSystem", "url"],
                "BreadcrumbList" => ["itemListElement"],
                "FAQPage" => ["mainEntity"],
                _ => [],
            };
            foreach (var field in required)
                if (node[field] is null)
                    problems.Add(field == "description" && type == "BlogPosting"
                        ? "The article has no meta description. Add one so the schema has a description."
                        : $"{type}: \"{field}\" is missing.");
            if (type == "SoftwareApplication" && node["offers"] is JsonObject offer &&
                (offer["price"] is null || offer["priceCurrency"] is null)) problems.Add("Offer: price and currency are both needed.");
        }
        Walk(root, "", problems);
        return problems.Distinct().ToList();
    }

    private static readonly string[] UrlFields = ["url", "item", "@id", "image", "logo"];

    private static void Walk(JsonNode? node, string key, List<string> problems)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o) Walk(v, k, problems);
                break;
            case JsonArray a:
                foreach (var v in a) Walk(v, key, problems);
                break;
            case JsonValue v when v.TryGetValue<string>(out var text):
                if (string.IsNullOrWhiteSpace(text)) problems.Add($"\"{key}\" is empty.");
                else if (UrlFields.Contains(key) && !(Uri.TryCreate(text, UriKind.Absolute, out var u) &&
                                                      u.Scheme is "http" or "https"))
                    problems.Add($"\"{key}\" isn't a full web address ({text}).");
                break;
        }
    }

    private static JsonObject Breadcrumbs(IEnumerable<(string Name, string Url)> crumbs)
    {
        var items = new JsonArray();
        var position = 1;
        foreach (var (name, url) in crumbs)
            items.Add(Obj(("@type", "ListItem"), ("position", position++), ("name", name), ("item", url)));
        return new JsonObject { ["@type"] = "BreadcrumbList", ["itemListElement"] = items };
    }

    /// <summary>An object of the given properties; null values are left out (an empty string is kept, so validation can flag it).</summary>
    private static JsonObject Obj(params (string Key, object? Value)[] props)
    {
        var o = new JsonObject();
        foreach (var (k, v) in props)
            if (v is not null) o[k] = v switch { string s => s, int i => i, JsonNode n => n, _ => v.ToString() };
        return o;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : Regex.Replace(s.Trim(), @"\s+", " ");

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 3)].TrimEnd() + "...";

    /// <summary>Markdown to plain text for an answer.</summary>
    private static string Plain(string md)
    {
        var t = MdLink().Replace(md, "$1");
        t = Regex.Replace(t, @"[*_`>#]|^\s*[-+]\s+", "", RegexOptions.Multiline);
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    [GeneratedRegex(@"^##\s+(faqs?|frequently asked questions)\s*[?:]?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex FaqHeading();

    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MdLink();
}
