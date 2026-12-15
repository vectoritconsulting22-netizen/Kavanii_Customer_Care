using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>A quality check result. Errors block approval and queueing; warnings don't.</summary>
public sealed record StudioCheck(string Id, string Level, string Message)
{
    public const string Error = "error";
    public const string Warning = "warning";
}

/// <summary>The content fields kept in each version snapshot.</summary>
public sealed record StudioSnapshot(string? Headline, string? Body, string? ShortBody, string? Hashtags, string? Cta,
    string? LandingUrl, string? TargetKeyword, string? PageTitle, string? MetaDescription, string? Headings,
    string? InternalLinks, Guid? ImageId, string ImageSource, string CopySource, bool Paid, string Status);

/// <summary>The image facts the checks need.</summary>
public sealed record StudioImageFacts(Guid Id, string AltText);

/// <summary>A search result preview for an SEO article.</summary>
public sealed record SerpPreview(string Title, string DisplayUrl, string Description);

/// <summary>Per-channel length limits. Hard limits are errors; "Soft" body limits are warnings.</summary>
public sealed record ChannelLimits(int Headline, int Body, int ShortBody, int SoftBody);

/// <summary>
/// Deterministic content checks (no AI), channel rules and campaign tracking for the Campaign Studio.
/// </summary>
public static partial class StudioRules
{
    public const int SeoTitleMax = 60;
    public const int SeoMetaMax = 155;
    public const int SmsMax = 160;
    public const int InstagramHashtagMax = 30;
    public const int ThinContentWords = 300;

    public static ChannelLimits Limits(string channel) => channel switch
    {
        StudioChannels.LinkedIn => new(200, 3000, 300, 1300),
        StudioChannels.Facebook => new(100, 5000, 300, 500),
        StudioChannels.Instagram => new(100, 2200, 300, 300),
        StudioChannels.Email => new(150, 20000, 150, 20000),
        StudioChannels.LandingPage => new(100, 20000, 300, 20000),
        StudioChannels.Ads => new(30, 500, 90, 500),
        StudioChannels.SeoArticle => new(100, 100000, 300, 100000),
        StudioChannels.Sms => new(100, SmsMax, SmsMax, SmsMax),
        _ => new(300, 100000, 1000, 100000),
    };

    /// <summary>Channels where a landing link is required (error) or recommended (warning).</summary>
    private static readonly string[] LinkRequired = [StudioChannels.Email, StudioChannels.LandingPage, StudioChannels.Ads];

    private static readonly string[] LinkRecommended = [StudioChannels.LinkedIn, StudioChannels.Facebook, StudioChannels.Sms];

    /// <summary>Channels too short to carry a disclaimer.</summary>
    public static bool NeedsDisclaimer(string channel) => channel is not (StudioChannels.Sms or StudioChannels.Ads);

    [GeneratedRegex(@"(?<![\w#])(best|leading|guaranteed?|cheapest|unbeatable|world[- ]class|number one|no\.\s?1|most trusted|market[- ]leader|market[- ]leading)(?!\w)|#1(?!\d)|\b100\s?%",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Claims();

    [GeneratedRegex(@"#[\p{L}\p{N}_]+")]
    private static partial Regex Hashtag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonWord();

    /// <summary>The main text for the channel (SMS uses the short text when there is one).</summary>
    public static string? PrimaryText(StudioItem i) =>
        i.Channel == StudioChannels.Sms ? Blank(i.ShortBody) ?? Blank(i.Body) : Blank(i.Body);

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static string Norm(string? s) => Spaces().Replace((s ?? "").Trim(), " ").ToLowerInvariant();

    public static IReadOnlyList<string> HashtagList(string? hashtags) =>
        Hashtag().Matches(hashtags ?? "").Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Tidies typed hashtags into "#a #b" (adds a missing #).</summary>
    public static string? TidyHashtags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var tags = raw.Split([' ', ',', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.StartsWith('#') ? t : "#" + t)
            .Where(t => t.Length > 1)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var joined = string.Join(' ', tags);
        return joined.Length == 0 ? null : joined;
    }

    public static int WordCount(string? s) =>
        string.IsNullOrWhiteSpace(s) ? 0 : s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>Superlatives and other claims nobody can back up (best, #1, guaranteed, 100% ...).</summary>
    public static IReadOnlyList<StudioCheck> ClaimChecks(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var claims = Claims().Matches(text).Select(m => m.Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return claims.Count == 0 ? [] :
        [
            new StudioCheck("claims", StudioCheck.Error,
                $"Unverifiable claim: \"{string.Join("\", \"", claims)}\". Remove it or replace it with something you can back up."),
        ];
    }

    /// <summary>Runs every check for one item. <paramref name="siblings"/> are the campaign's other items.</summary>
    public static IReadOnlyList<StudioCheck> Check(StudioItem item, MarketingProgram program, StudioSettings settings,
        StudioImageFacts? image, IEnumerable<StudioItem> siblings)
    {
        var list = new List<StudioCheck>();
        void Err(string id, string message) => list.Add(new StudioCheck(id, StudioCheck.Error, message));
        void Warn(string id, string message) => list.Add(new StudioCheck(id, StudioCheck.Warning, message));
        var channel = item.Channel;
        var label = StudioChannels.Label(channel);
        var limits = Limits(channel);
        var primary = PrimaryText(item);
        var allText = string.Join("\n", new[]
        {
            item.Headline, item.Body, item.ShortBody, item.Cta, item.PageTitle, item.MetaDescription, item.Headings,
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

        // Text present.
        if (primary is null) Err("text-missing", channel == StudioChannels.Sms ? "Write the SMS text." : "Write the main text.");
        if (channel is StudioChannels.Ads or StudioChannels.Email or StudioChannels.LandingPage or StudioChannels.SeoArticle
            && string.IsNullOrWhiteSpace(item.Headline))
            Err("headline-missing", channel == StudioChannels.Email ? "Add a subject line (the headline)." : "Add a headline.");

        // Unverifiable claims, and the brand profile (restricted terms, features that aren't available yet).
        list.AddRange(ClaimChecks(allText));
        if (settings.Brand is { } brand) list.AddRange(BrandRules.Check(brand, allText));

        // Governance: forbidden terms and the disclaimer.
        var forbidden = settings.ForbiddenList().Where(t => allText.Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
        if (forbidden.Count > 0)
            Err("forbidden", $"Uses a term that isn't allowed: \"{string.Join("\", \"", forbidden)}\".");
        if (!string.IsNullOrWhiteSpace(settings.Disclaimer) && NeedsDisclaimer(channel) &&
            !Norm(item.Body).Contains(Norm(settings.Disclaimer)))
            Err("disclaimer", "Add the required disclaimer to the text: \"" + settings.Disclaimer!.Trim() + "\"");

        // Lengths.
        if ((item.Headline?.Length ?? 0) > limits.Headline)
            Err("headline-length", $"The {label} headline is {item.Headline!.Length} characters; the limit is {limits.Headline}.");
        if (channel == StudioChannels.Sms)
        {
            if ((primary?.Length ?? 0) > SmsMax) Err("sms-length", $"The SMS is {primary!.Length} characters; it must be {SmsMax} or fewer.");
        }
        else
        {
            if ((item.Body?.Length ?? 0) > limits.Body)
                Err("body-length", $"The {label} text is {item.Body!.Length} characters; the limit is {limits.Body}.");
            else if ((item.Body?.Length ?? 0) > limits.SoftBody)
                Warn("body-long", $"The {label} text is {item.Body!.Length} characters. Under {limits.SoftBody} reads better here.");
            if ((item.ShortBody?.Length ?? 0) > limits.ShortBody)
                Err("short-length", $"The short text is {item.ShortBody!.Length} characters; the limit is {limits.ShortBody}.");
        }
        if (channel == StudioChannels.Ads && string.IsNullOrWhiteSpace(item.ShortBody))
            Warn("ad-description", "Add a short description (up to 90 characters) for the ad.");

        // Images.
        if (channel == StudioChannels.Instagram && image is null) Err("image-missing", "Instagram posts need an image.");
        if (image is not null && string.IsNullOrWhiteSpace(image.AltText)) Err("alt-text", "The image needs alt text.");

        // Landing link.
        var link = item.LandingUrl ?? program.LandingUrl;
        if (link is null)
        {
            if (LinkRequired.Contains(channel)) Err("link-missing", $"Add a landing link: {label} needs somewhere to send people.");
            else if (LinkRecommended.Contains(channel)) Warn("link-missing", "Add a landing link so you can track results.");
        }
        else if (!IsWebUrl(link)) Err("link-invalid", "The landing link must start with http:// or https://.");

        // Hashtags.
        var tags = HashtagList(item.Hashtags);
        if (channel is StudioChannels.Email or StudioChannels.Sms or StudioChannels.Ads or StudioChannels.SeoArticle
            or StudioChannels.LandingPage)
        {
            if (tags.Count > 0) Warn("hashtags-unused", $"Hashtags aren't used in {label}; they'll be left out.");
        }
        else if (channel == StudioChannels.Instagram && tags.Count > InstagramHashtagMax)
            Err("hashtags-too-many", $"Instagram allows at most {InstagramHashtagMax} hashtags; this has {tags.Count}.");
        else if (tags.Count > settings.MaxHashtags)
            Warn("hashtags-many", $"{tags.Count} hashtags; keep to {settings.MaxHashtags} or fewer.");

        // Duplicates within the campaign.
        var mine = Norm(primary);
        if (mine.Length > 0 && siblings.Any(s => s.Id != item.Id && s.Status != StudioItemStatuses.Cancelled && Norm(PrimaryText(s)) == mine))
            Warn("duplicate", "The same text is used for another channel in this campaign. Tailor it to the channel.");

        // SEO article.
        if (channel == StudioChannels.SeoArticle) SeoChecks(item, Err, Warn);
        return list;
    }

    private static void SeoChecks(StudioItem item, Action<string, string> err, Action<string, string> warn)
    {
        var keyword = item.TargetKeyword?.Trim();
        if (string.IsNullOrWhiteSpace(keyword)) err("seo-keyword", "Add the target keyword.");
        if (string.IsNullOrWhiteSpace(item.PageTitle)) err("seo-title", "Add a page title for search results.");
        else if (item.PageTitle.Length > SeoTitleMax)
            err("seo-title-length", $"The page title is {item.PageTitle.Length} characters; keep it to {SeoTitleMax}.");
        if (string.IsNullOrWhiteSpace(item.MetaDescription)) err("seo-meta", "Add a meta description.");
        else if (item.MetaDescription.Length > SeoMetaMax)
            err("seo-meta-length", $"The meta description is {item.MetaDescription.Length} characters; keep it to {SeoMetaMax}.");
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            if (item.PageTitle is { } t && !t.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                warn("seo-keyword-title", "Use the target keyword in the page title.");
            if (!Intro(item.Body).Contains(keyword, StringComparison.OrdinalIgnoreCase))
                warn("seo-keyword-intro", "Use the target keyword in the first paragraph.");
        }
        var hasHeadings = !string.IsNullOrWhiteSpace(item.Headings) ||
                          (item.Body ?? "").Split('\n').Any(l => l.TrimStart().StartsWith("## "));
        if (!hasHeadings) warn("seo-headings", "Add headings (H2s) to break the article up.");
        var internalLinks = InternalLinkRules.Count(item.InternalLinks, item.Body);
        if (internalLinks == 0) warn("seo-links", "Add a link or two to other pages on our site.");
        else if (internalLinks < InternalLinkRules.Wanted) warn("seo-links", $"Only {internalLinks} link to another page on our site. Add at least {InternalLinkRules.Wanted}.");
        var words = WordCount(item.Body);
        if (words < ThinContentWords) warn("seo-thin", $"Only {words} words. Articles under {ThinContentWords} words rarely rank.");
    }

    /// <summary>The first paragraph that isn't a heading.</summary>
    private static string Intro(string? body)
    {
        foreach (var para in (body ?? "").Replace("\r", "").Split("\n\n"))
        {
            var p = para.Trim();
            if (p.Length > 0 && !p.StartsWith('#')) return p;
        }
        return "";
    }

    public static bool HasErrors(IEnumerable<StudioCheck> checks) => checks.Any(c => c.Level == StudioCheck.Error);

    public static bool IsWebUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host);

    // ---------- Tracking ----------

    public static string UtmMedium(StudioItem item) => item.Channel switch
    {
        StudioChannels.LinkedIn or StudioChannels.Facebook or StudioChannels.Instagram => item.Paid ? "paid_social" : "organic_social",
        StudioChannels.Email => "email",
        StudioChannels.Ads => "cpc",
        StudioChannels.SeoArticle => "organic",
        StudioChannels.Sms => "sms",
        _ => "web",
    };

    public static string CampaignSlug(MarketingProgram p)
    {
        var slug = NonWord().Replace(p.Name.ToLowerInvariant(), "-").Trim('-');
        if (slug.Length > 40) slug = slug[..40].TrimEnd('-');
        return (slug.Length == 0 ? "campaign" : slug) + "-" + p.Id.ToString("N")[..8];
    }

    public static string UtmContent(StudioItem item) => item.Id.ToString("N")[..8] + "-v" + item.Version;

    /// <summary>The landing link with utm_source, utm_medium, utm_campaign and utm_content (replacing any already there).</summary>
    public static string? TrackedLink(StudioItem item, MarketingProgram program)
    {
        var link = item.LandingUrl ?? program.LandingUrl;
        if (link is null || !IsWebUrl(link)) return null;
        var builder = new UriBuilder(link);
        var kept = builder.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.StartsWith("utm_", StringComparison.OrdinalIgnoreCase));
        var utm = new[]
        {
            "utm_source=" + Uri.EscapeDataString(item.Channel),
            "utm_medium=" + Uri.EscapeDataString(UtmMedium(item)),
            "utm_campaign=" + Uri.EscapeDataString(CampaignSlug(program)),
            "utm_content=" + Uri.EscapeDataString(UtmContent(item)),
        };
        builder.Query = string.Join('&', kept.Concat(utm));
        return builder.Uri.AbsoluteUri;
    }

    public static SerpPreview? Serp(StudioItem item, MarketingProgram program)
    {
        if (item.Channel != StudioChannels.SeoArticle) return null;
        var title = item.PageTitle ?? item.Headline ?? program.Name;
        if (title.Length > SeoTitleMax) title = title[..(SeoTitleMax - 1)] + "…";
        var link = item.LandingUrl ?? program.LandingUrl;
        var display = link is not null && Uri.TryCreate(link, UriKind.Absolute, out var u)
            ? u.Host + (u.AbsolutePath == "/" ? "" : " › " + string.Join(" › ", u.AbsolutePath.Trim('/').Split('/')))
            : "kavanii.com.au";
        var meta = item.MetaDescription ?? Intro(item.Body);
        if (meta.Length > SeoMetaMax) meta = meta[..(SeoMetaMax - 1)] + "…";
        return new SerpPreview(title, display, meta);
    }

    // ---------- Versions ----------

    public static StudioSnapshot Snapshot(StudioItem i) => new(i.Headline, i.Body, i.ShortBody, i.Hashtags, i.Cta,
        i.LandingUrl, i.TargetKeyword, i.PageTitle, i.MetaDescription, i.Headings, i.InternalLinks, i.ImageId,
        i.ImageSource, i.CopySource, i.Paid, i.Status);

    public static string SnapshotJson(StudioItem i) => JsonSerializer.Serialize(Snapshot(i), JsonSerializerOptions.Web);

    /// <summary>A disclaimer appended to AI copy when it's missing.</summary>
    public static string? WithDisclaimer(string? body, string channel, StudioSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Disclaimer) || !NeedsDisclaimer(channel)) return body;
        if (Norm(body).Contains(Norm(settings.Disclaimer))) return body;
        var sb = new StringBuilder(body?.TrimEnd() ?? "");
        if (sb.Length > 0) sb.Append("\n\n");
        sb.Append(settings.Disclaimer.Trim());
        return sb.ToString();
    }

    /// <summary>What the AI is told about each channel.</summary>
    public static string ChannelGuidance(string channel) => channel switch
    {
        StudioChannels.LinkedIn => "LinkedIn post for practice owners and managers: professional, practical, 120 to 250 words, up to 3 hashtags.",
        StudioChannels.Facebook => "Facebook post: friendly and conversational, under 80 words, up to 3 hashtags.",
        StudioChannels.Instagram => "Instagram caption: short and visual-first (the image carries the message), under 40 words, up to 5 hashtags.",
        StudioChannels.Email => "Marketing email to practice owners: headline is the subject line (under 60 characters), shortBody is the preview text, body is the email in plain paragraphs.",
        StudioChannels.LandingPage => "Landing page: headline under 70 characters, body with short sections using '## ' headings, a clear call to action.",
        StudioChannels.Ads => "Search ad: headline at most 30 characters, shortBody (description) at most 90 characters, body a second description at most 90 characters. No hashtags.",
        StudioChannels.SeoArticle => "SEO article of 600 to 900 words in Markdown with '## ' headings. Give targetKeyword, pageTitle (at most 60 characters, containing the keyword), metaDescription (at most 155 characters), headings (the H2s) and internalLinks (paths on kavanii.com.au such as /features). Use the keyword in the first paragraph.",
        StudioChannels.Sms => "SMS: shortBody at most 120 characters (a link is added later), plain text, no hashtags, no emojis.",
        _ => "Marketing copy.",
    };
}
