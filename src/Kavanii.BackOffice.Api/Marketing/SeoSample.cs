namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// The built-in demo site used when Seo:SampleMode is true. Nothing leaves the server: any registered host is answered
/// with the same small set of pages, each with typical problems, so the whole flow can be shown. Everything a sample
/// crawl produces is marked "sample" and is never exported.
/// </summary>
public sealed class SampleSeoSite : ISeoHttp
{
    private const string Head = """
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta property="og:title" content="Sample practice software">
        <meta property="og:description" content="A sample page for the SEO demo.">
        """;

    private const string OrganizationJsonLd =
        """<script type="application/ld+json">{"@context":"https://schema.org","@type":"Organization","name":"Sample"}</script>""";

    private const string BlogJsonLd =
        """<script type="application/ld+json">{"@context":"https://schema.org","@type":"Blog"}</script>""";

    private static readonly string Words = string.Join(' ', Enumerable.Repeat(
        "Practice software helps allied health clinics manage bookings, notes, invoices and reminders in one place.", 30));

    public Task<SeoHttpResponse> GetAsync(Uri url, CancellationToken ct)
    {
        var origin = url.GetLeftPart(UriPartial.Authority);
        var response = url.AbsolutePath switch
        {
            "/robots.txt" => Text($"User-agent: *\nDisallow: /admin/\nSitemap: {origin}/sitemap.xml\n", "text/plain"),
            "/sitemap.xml" => Text($"""
                <?xml version="1.0" encoding="UTF-8"?>
                <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
                  <url><loc>{origin}/</loc></url>
                  <url><loc>{origin}/features</loc></url>
                  <url><loc>{origin}/pricing</loc></url>
                  <url><loc>{origin}/about</loc></url>
                  <url><loc>{origin}/old-blog</loc></url>
                </urlset>
                """, "application/xml"),
            "/" => Html($"""
                <!doctype html><html lang="en-AU"><head>
                <title>Sample Practice Software for Allied Health Clinics</title>
                <meta name="description" content="Bookings, clinical notes, invoices and reminders for allied health clinics in Australia, all in one place.">
                <link rel="canonical" href="{origin}/">
                {Head}
                {OrganizationJsonLd}
                </head><body><h1>Practice software for allied health</h1>
                <p>{Words}</p>
                <a href="/features">Features</a> <a href="/pricing">Pricing</a> <a href="/about">About</a>
                <a href="/old-blog">Blog</a> <a href="/contact-us">Contact</a> <a href="/admin/">Admin</a>
                <img src="/hero.png">
                </body></html>
                """),
            "/features" => Html($"""
                <!doctype html><html lang="en-AU"><head>
                <title>Features</title>
                {Head}
                </head><body><h1>Features</h1><h1>Everything you need</h1>
                <p>Online bookings, notes and invoices.</p>
                <a href="/">Home</a> <a href="/pricing">Pricing</a>
                </body></html>
                """),
            "/pricing" => Html($"""
                <!doctype html><html><head>
                <title>Pricing plans for clinics of every size, from solo practitioners to large multi-site groups</title>
                <meta name="description" content="Simple pricing.">
                <link rel="canonical" href="{origin}/pricing">
                </head><body>
                <p>{Words}</p><a href="/">Home</a>
                </body></html>
                """),
            "/about" => Html($"""
                <!doctype html><html lang="en-AU"><head>
                <title>Features</title>
                <meta name="robots" content="noindex">
                {Head}
                </head><body><h1>About us</h1><p>{Words}</p></body></html>
                """),
            "/old-blog" => Redirect($"{origin}/blog-2023"),
            "/blog-2023" => Redirect($"{origin}/blog"),
            "/blog" => Html($"""
                <!doctype html><html lang="en-AU"><head>
                <title>Blog: running a better clinic</title>
                <meta name="description" content="Practical articles for allied health practice owners on bookings, billing and running a clinic.">
                <link rel="canonical" href="{origin}/blog">
                {Head}
                {BlogJsonLd}
                </head><body><h1>Blog</h1><p>{Words}</p><a href="/">Home</a></body></html>
                """),
            _ => new SeoHttpResponse(404, null, "text/html", "<html><body>Not found</body></html>"),
        };
        return Task.FromResult(response);
    }

    private static SeoHttpResponse Html(string body) => new(200, null, "text/html", body);

    private static SeoHttpResponse Text(string body, string type) => new(200, null, type, body);

    private static SeoHttpResponse Redirect(string to) => new(301, to, "text/html", "");
}
