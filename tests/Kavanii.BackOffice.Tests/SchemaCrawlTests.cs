using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Kavanii.BackOffice.Api.Marketing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kavanii.BackOffice.Tests;

/// <summary>Schema (JSON-LD) in published pages, and the crawl upgrades: JavaScript-shell and AI discoverability checks.</summary>
public sealed class SchemaCrawlTests
{
    private static readonly WebsiteSchemaInfo Info = new("Kavanii", "https://kavanii.com.au", "Practice software for allied health.");

    private static WebsiteSettings Settings(Dictionary<string, string?>? extra = null)
    {
        var values = new Dictionary<string, string?> { ["Website:SiteUrl"] = "https://kavanii.com.au" };
        foreach (var (k, v) in extra ?? []) values[k] = v;
        return WebsiteSettings.From(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }

    private static WebsiteDocument Article(string body, string? description = "How reminders cut no-shows.") =>
        new(WebsiteDocumentKinds.Blog, "Fewer no-shows: what works", description, "no-shows", body,
            new DateTime(2026, 12, 15), "Kavanii", new WebsiteImage([1, 2, 3], "png", "A calendar"), null, Info);

    private const string FaqBody = """
        Intro text.

        ## Why it works

        Timely messages.

        ## Frequently asked questions

        ### Do reminders cost extra?

        No. **SMS** reminders are included, see [pricing](/pricing).

        ### Can patients reply?

        Yes, they can reply to confirm.

        ## Next steps

        Book a demo.
        """;

    // ---------- Schema ----------

    [Fact]
    public void Article_with_an_faq_gets_blogposting_breadcrumbs_and_faqpage()
    {
        var result = WebsiteSchema.Generate(Article(FaqBody), Settings());
        Assert.Empty(result.Problems);
        var graph = JsonNode.Parse(result.Json!)!["@graph"]!.AsArray();
        var types = graph.Select(n => n!["@type"]!.GetValue<string>()).ToList();
        Assert.Equal(["Organization", "BlogPosting", "BreadcrumbList", "FAQPage"], types);

        var post = graph[1]!;
        Assert.Equal("https://kavanii.com.au/blog/fewer-no-shows-what-works", post["mainEntityOfPage"]!["@id"]!.GetValue<string>());
        Assert.Equal("2026-12-15", post["datePublished"]!.GetValue<string>());
        Assert.Equal("Kavanii", post["author"]!["name"]!.GetValue<string>());
        Assert.Equal("https://kavanii.com.au/images/marketing/fewer-no-shows-what-works.png", post["image"]![0]!.GetValue<string>());
        Assert.Equal(3, graph[2]!["itemListElement"]!.AsArray().Count);

        var faq = graph[3]!["mainEntity"]!.AsArray();
        Assert.Equal(2, faq.Count);
        Assert.Equal("Do reminders cost extra?", faq[0]!["name"]!.GetValue<string>());
        Assert.Equal("No. SMS reminders are included, see pricing.", faq[0]!["acceptedAnswer"]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void Article_without_an_faq_section_has_no_faqpage()
    {
        var result = WebsiteSchema.Generate(Article("## Why\n\nText.\n\n### Not a question?\n\nAnswer."), Settings());
        Assert.DoesNotContain("FAQPage", result.Json);
    }

    [Fact]
    public void Landing_page_has_organization_and_software_application_and_no_invented_price()
    {
        var page = new WebsiteDocument(WebsiteDocumentKinds.Page, "Reminders for physios", "Cut no-shows.", null, "Body",
            new DateTime(2026, 12, 15), "Kavanii", null, null, Info);
        var result = WebsiteSchema.Generate(page, Settings());
        Assert.Empty(result.Problems);
        var graph = JsonNode.Parse(result.Json!)!["@graph"]!.AsArray();
        var app = graph.Single(n => n!["@type"]!.GetValue<string>() == "SoftwareApplication")!;
        Assert.Equal("BusinessApplication", app["applicationCategory"]!.GetValue<string>());
        Assert.Equal("Web", app["operatingSystem"]!.GetValue<string>());
        Assert.Equal("https://kavanii.com.au/reminders-for-physios", app["url"]!.GetValue<string>());
        Assert.Null(app["offers"]);
        Assert.DoesNotContain("aggregateRating", result.Json);

        var priced = WebsiteSchema.Generate(page, Settings(new() { ["Website:PriceAud"] = "99" }));
        var offer = JsonNode.Parse(priced.Json!)!["@graph"]!.AsArray().Single(n => n!["@type"]!.GetValue<string>() == "SoftwareApplication")!["offers"]!;
        Assert.Equal("99", offer["price"]!.GetValue<string>());
        Assert.Equal("AUD", offer["priceCurrency"]!.GetValue<string>());
    }

    [Fact]
    public void Validation_flags_missing_fields_relative_urls_and_empty_strings()
    {
        var noDescription = WebsiteSchema.Generate(Article("Body", description: null), Settings());
        Assert.Null(noDescription.Json);
        Assert.Contains(noDescription.Problems, p => p.Contains("meta description"));

        var noSite = WebsiteSchema.Generate(Article("Body"), Settings(new() { ["Website:SiteUrl"] = null }));
        Assert.Null(noSite.Json);
        Assert.Contains(noSite.Problems, p => p.Contains("website address"));

        var bad = JsonNode.Parse("""{"@graph":[{"@type":"Organization","name":"","url":"/relative"}]}""")!;
        var problems = WebsiteSchema.Validate(bad);
        Assert.Contains(problems, p => p.Contains("\"name\" is empty"));
        Assert.Contains(problems, p => p.Contains("isn't a full web address"));
    }

    [Fact]
    public void Schema_can_be_turned_off()
    {
        var settings = Settings(new() { ["Website:Schema"] = "false" });
        var result = WebsiteSchema.Generate(Article(FaqBody), settings);
        Assert.False(result.Enabled);
        Assert.Null(result.Json);
        Assert.False(Settings().SchemaEnabled == false);
    }

    [Fact]
    public async Task Publishing_writes_the_schema_into_the_front_matter_unless_it_is_off()
    {
        async Task<string> Publish(WebsiteSettings s)
        {
            var handler = new RecordingGitHub();
            var publisher = new WebsitePublisher(new StubFactory(handler), NullLogger<WebsitePublisher>.Instance);
            await publisher.PublishAsync(s, Article(FaqBody), default);
            return handler.Files.Single(f => f.Key.EndsWith(".md")).Value;
        }
        var token = new Dictionary<string, string?> { ["Website:GitHub:Token"] = "t", ["Website:GitHub:Repository"] = "kavanii/website" };
        var on = await Publish(Settings(token));
        var line = on.Split('\n').Single(l => l.StartsWith("schema: "));
        Assert.NotNull(JsonNode.Parse(line["schema: ".Length..])); // valid JSON on one line
        Assert.Contains("\"FAQPage\"", line);
        Assert.True(on.IndexOf("schema: ") < on.IndexOf("source: "));

        token["Website:Schema"] = "false";
        Assert.DoesNotContain("schema:", await Publish(Settings(token)));
    }

    private sealed class RecordingGitHub : HttpMessageHandler
    {
        public Dictionary<string, string> Files { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Put)
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
                Files[request.RequestUri!.AbsolutePath] = Encoding.UTF8.GetString(Convert.FromBase64String(body["content"]!.GetValue<string>()));
                return new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent("""{"commit":{"html_url":"https://github.com/c/1"}}""", Encoding.UTF8, "application/json") };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    // ---------- Crawl ----------

    [Fact]
    public void The_crawl_default_is_200_pages_and_the_clamp_stays()
    {
        Assert.Equal(200, new SeoOptions().MaxPages);
        SeoOptions From(string? v) => SeoOptions.From(new ConfigurationBuilder()
            .AddInMemoryCollection(v is null ? [] : new Dictionary<string, string?> { ["Seo:MaxPages"] = v }).Build());
        Assert.Equal(200, From(null).MaxPages);
        Assert.Equal(500, From("9999").MaxPages);
        Assert.Equal(1, From("0").MaxPages);
    }

    private static async Task<List<SeoIssue>> Crawl(FakeSeoSite site, string origin)
    {
        var fetcher = new SeoFetcher(site, new FakeSeoResolver(), new SeoOptions { DelayMs = 0 });
        return (await new SeoCrawler(fetcher, TimeProvider.System).CrawlAsync(new Uri(origin + "/"), default)).Issues.ToList();
    }

    private static string Html(string body, string head = "") =>
        $"<html lang=\"en\"><head><title>A page about the clinic</title>{head}</head><body>{body}</body></html>";

    private static string Words(int n) => string.Join(' ', Enumerable.Repeat("word", n));

    [Fact]
    public async Task A_script_shell_page_is_flagged_as_needing_javascript_and_a_text_page_is_not()
    {
        var site = new FakeSeoSite();
        site.Text("https://app.example.com/robots.txt", "User-agent: *\nDisallow:\n");
        site.Html("https://app.example.com/", Html("<a href=\"/real\">r</a><div id=\"root\"></div><script src=\"/a.js\"></script>" +
            "<noscript>You need to enable JavaScript to run this app.</noscript>"));
        site.Html("https://app.example.com/real", Html($"<p>{Words(300)}</p><script src=\"/a.js\"></script>"));
        var issues = await Crawl(site, "https://app.example.com");
        var js = issues.Where(i => i.Check == SeoChecks.NeedsJavaScript).ToList();
        Assert.Single(js);
        Assert.Equal("https://app.example.com/", js[0].PageUrl);
        Assert.Contains("empty page", js[0].Message);
        Assert.Equal(SeoSeverities.Medium, js[0].Severity);
        Assert.Contains("HTML", SeoCheckGuide.For(SeoChecks.NeedsJavaScript).Fix);
    }

    [Fact]
    public async Task Blocking_ai_search_crawlers_is_a_finding_but_blocking_only_training_crawlers_is_not()
    {
        var site = new FakeSeoSite();
        site.Text("https://a.example.com/robots.txt", "User-agent: OAI-SearchBot\nDisallow: /\n\nUser-agent: *\nDisallow:\n");
        site.Html("https://a.example.com/", Html($"<p>{Words(300)}</p>"));
        var blocked = await Crawl(site, "https://a.example.com");
        var search = Assert.Single(blocked, i => i.Check == SeoChecks.AiSearchBlocked);
        Assert.Contains("OAI-SearchBot", search.Message);
        Assert.DoesNotContain("PerplexityBot", search.Message);
        Assert.Contains(blocked, i => i.Check == SeoChecks.AiPolicyInconsistent); // training bots are still allowed

        var site2 = new FakeSeoSite();
        site2.Text("https://b.example.com/robots.txt",
            "User-agent: GPTBot\nDisallow: /\nUser-agent: Google-Extended\nDisallow: /\nUser-agent: ClaudeBot\nDisallow: /\nUser-agent: CCBot\nDisallow: /\n\nUser-agent: *\nDisallow:\n");
        site2.Html("https://b.example.com/", Html($"<p>{Words(300)}</p>"));
        var training = await Crawl(site2, "https://b.example.com");
        Assert.DoesNotContain(training, i => i.Check is SeoChecks.AiSearchBlocked or SeoChecks.AiPolicyInconsistent);
    }

    [Fact]
    public async Task Noai_llms_txt_and_structured_data_checks_report_what_is_missing()
    {
        var site = new FakeSeoSite();
        site.Text("https://c.example.com/robots.txt", "User-agent: *\nDisallow:\n");
        site.Html("https://c.example.com/", Html($"<p>{Words(300)}</p>", "<meta name=\"robots\" content=\"noai, noimageai\">"));
        var missing = await Crawl(site, "https://c.example.com");
        Assert.Contains(missing, i => i.Check == SeoChecks.AiOptOut);
        Assert.Contains(missing, i => i.Check == SeoChecks.AiLlmsMissing);
        Assert.Contains(missing, i => i.Check == SeoChecks.AiNoStructuredData);
        Assert.All(missing.Where(i => SeoChecks.IsAiDiscoverability(i.Check)), i =>
            Assert.NotEqual("See the message for what to change.", SeoCheckGuide.For(i.Check).Fix));

        var site2 = new FakeSeoSite();
        site2.Text("https://d.example.com/robots.txt", "User-agent: *\nDisallow:\n");
        site2.Text("https://d.example.com/llms.txt", "# Example\n> What we do\n");
        site2.Html("https://d.example.com/", Html($"<p>{Words(300)}</p>", "<script type=\"application/ld+json\">{\"@type\":\"Organization\"}</script>"));
        var fine = await Crawl(site2, "https://d.example.com");
        Assert.DoesNotContain(fine, i => SeoChecks.IsAiDiscoverability(i.Check));
        Assert.True(SeoChecks.IsCanonical(SeoChecks.CanonicalMissing)); // existing helpers still work
    }

    [Fact]
    public void The_missing_json_ld_finding_says_studio_pages_now_include_it()
    {
        Assert.Contains("studio", SeoCheckGuide.For(SeoChecks.JsonLdMissing).Fix);
        var facts = SeoHtml.Parse(Html("<p>x</p>"), new Uri("https://e.example.com/"));
        var finding = SeoCrawler.PageIssues("https://e.example.com/", facts, null, "e.example.com").Single(i => i.Check == SeoChecks.JsonLdMissing);
        Assert.Contains("studio", finding.Message);
    }
}
