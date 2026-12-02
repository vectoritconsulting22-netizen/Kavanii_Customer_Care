namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Backlink helpers: generic "where to look" ideas (never invented websites), pasted-list import and a factual
/// outreach draft that is never sent.
/// </summary>
public static class SeoBacklinkIdeas
{
    public sealed record Idea(string Kind, string Title, string Guidance, string Pitch);

    public static readonly IReadOnlyList<Idea> All =
    [
        new("local-chamber", "Local chamber of commerce or business association",
            "Many chambers and business associations list members with a link. Look up the one for your area and check its member directory.",
            "We're a member of the local business community and would like to be listed in your member directory."),
        new("health-directories", "Health-industry directories",
            "Well-known directories of health-industry suppliers and services. Stick to reputable, relevant ones and avoid paid link schemes.",
            "We provide services to health practices and would like to be considered for your directory."),
        new("associations", "Professional association or partner pages",
            "Associations, peak bodies and partners you already work with often have supplier, sponsor or partner pages.",
            "We work with your members and would like to ask whether we could be included on your partner or supplier page."),
        new("case-studies", "Customer case studies",
            "A customer who is happy to be named may link to a short write-up of how they use your service.",
            "We'd love to write a short, factual case study about how you use our service, and link to each other's sites."),
        new("guest-articles", "Guest articles",
            "Offer a genuinely useful, non-promotional article to an industry publication or blog, with a link back in your author details.",
            "We'd like to offer a practical, non-promotional article for your readers."),
        new("supplier-pages", "Supplier and integration pages",
            "Companies you integrate with or buy from may list you as a partner, integration or customer.",
            "We use or integrate with your products and would like to ask whether we could be listed on your partners or customers page."),
        new("own-profiles", "Your own profiles",
            "Check your own business profiles (Google Business Profile, LinkedIn, social accounts, industry listings) all link to the site.",
            "This is one of our own profiles: update its website link directly."),
    ];

    public static Idea? Find(string kind) => All.FirstOrDefault(i => i.Kind == kind);

    /// <summary>The domain (lower case, no "www.") from a pasted URL or bare domain, or null if it isn't one.</summary>
    public static (string Domain, string? PageUrl)? ParseEntry(string raw)
    {
        var text = raw.Trim().Trim(',', ';', '"', '\'', '<', '>');
        if (text.Length is 0 or > 2000) return null;
        var hasScheme = text.Contains("://");
        if (!Uri.TryCreate(hasScheme ? text : "https://" + text, UriKind.Absolute, out var uri)) return null;
        if (SeoUrlGuard.CheckUri(uri) is not null) return null;
        var host = uri.IdnHost;
        if (!host.Contains('.') || uri.HostNameType != UriHostNameType.Dns) return null;
        var isPage = hasScheme || uri.AbsolutePath.Length > 1;
        return (SeoCrawler.HostKey(host), isPage ? uri.ToString() : null);
    }

    /// <summary>A short, factual, claims-free email for staff to copy. It is never sent by the Back Office.</summary>
    public static string OutreachDraft(SeoSite site, SeoBacklink b)
    {
        var pitch = Find(b.Kind)?.Pitch ?? "We'd like to ask whether a link to our website would be useful on your site.";
        var where = b.PageUrl ?? (b.Domain is null ? "your website" : $"your website ({b.Domain})");
        return $"Subject: A link to {site.Name} on {(b.Domain ?? "your website")}\n\n" +
               "Hi,\n\n" +
               $"I'm getting in touch from {site.Name} ({site.BaseUrl}). {pitch}\n\n" +
               $"If it's a good fit, would you consider adding a link to {site.BaseUrl} on {where}? " +
               "I'm happy to send any details you need.\n\n" +
               "Thanks for your time,\n[Your name]\n" + site.Name;
    }
}
