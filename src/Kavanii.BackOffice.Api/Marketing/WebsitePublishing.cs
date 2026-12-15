using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Turns approved Growth content into website files: studio SEO articles and landing pages, and Content-tab blog posts
/// and landing pages. Only approved content under an approved, un-paused campaign is ever published.
/// </summary>
public static partial class WebsitePublishing
{
    public const string AutoPublisher = "Auto-publish";

    public static bool IsWebsiteChannel(string channel) => channel is StudioChannels.SeoArticle or StudioChannels.LandingPage;

    public static bool IsWebsiteContent(string type) => type is ContentTypes.Blog or ContentTypes.LandingPage;

    private static async Task<WebsiteImage?> ImageAsync(BackOfficeDbContext db, Guid? id, CancellationToken ct)
    {
        if (id is not { } imageId) return null;
        var image = await db.Set<MarketingImage>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == imageId, ct);
        if (image is null || image.IsSample) return null; // demo placeholders never go on the real website
        var ext = MediaRules.Sniff(image.Data).Extension ?? "png";
        return new WebsiteImage(image.Data, ext, image.AltText);
    }

    /// <summary>The website file for a studio item (also what the "Structured data" card previews).</summary>
    public static async Task<WebsiteDocument> StudioDocumentAsync(BackOfficeDbContext db, StudioItem item, MarketingProgram program,
        DateTime now, CancellationToken ct)
    {
        var body = (item.Body ?? item.ShortBody ?? "").Trim();
        if (StudioRules.TrackedLink(item, program) is { } link)
            body += $"\n\n[{item.Cta ?? program.CallToAction ?? "Find out more"}]({link})";
        var brand = await BrandRules.LoadAsync(db, ct);
        return new WebsiteDocument(
            item.Channel == StudioChannels.LandingPage ? WebsiteDocumentKinds.Page : WebsiteDocumentKinds.Blog,
            item.PageTitle ?? item.Headline ?? program.Name, item.MetaDescription, item.TargetKeyword, body, now, "Kavanii",
            await ImageAsync(db, item.ImageId, ct), item.Headline ?? item.PageTitle,
            new WebsiteSchemaInfo(string.IsNullOrWhiteSpace(brand.ProductName) ? "Kavanii" : brand.ProductName.Trim(),
                string.IsNullOrWhiteSpace(brand.WebsiteUrl) ? null : brand.WebsiteUrl.Trim(), brand.Summary));
    }

    /// <summary>Publishes a studio item now. Records where it went, or why it failed (and rethrows).</summary>
    public static async Task<WebsitePublishResult> PublishStudioItemAsync(BackOfficeDbContext db, WebsitePublisher publisher,
        WebsiteSettings settings, StudioItem item, MarketingProgram program, DateTime now, CancellationToken ct)
    {
        if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is { } stopped)
            throw new WebsitePublishException(stopped);
        var doc = await StudioDocumentAsync(db, item, program, now, ct);
        try
        {
            var result = await publisher.PublishAsync(settings, doc, ct);
            item.PublishedUrl = Cut(result.Url ?? result.ChangeUrl);
            item.PublishedChangeUrl = Cut(result.ChangeUrl);
            item.PublishedUtc = now;
            item.PublishError = null;
            return result;
        }
        catch (WebsitePublishException ex)
        {
            item.PublishError = Cut(ex.Message);
            throw;
        }
    }

    /// <summary>Publishes a Content-tab blog post or landing page. The leading "# Title" line becomes the front matter title.</summary>
    public static async Task<WebsitePublishResult> PublishDraftAsync(WebsitePublisher publisher, WebsiteSettings settings,
        ContentDraft draft, DateTime now, CancellationToken ct)
    {
        var body = LeadingHeading().Replace(draft.Body.Replace("\r\n", "\n").TrimStart(), "", 1).Trim();
        var description = body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim()).FirstOrDefault(p => !p.StartsWith('#') && !p.StartsWith('-') && !p.StartsWith('>'));
        if (description is { Length: > 160 }) description = description[..157].TrimEnd() + "...";
        var doc = new WebsiteDocument(
            draft.Type == ContentTypes.LandingPage ? WebsiteDocumentKinds.Page : WebsiteDocumentKinds.Blog,
            draft.Title, description, draft.TargetKeyword, body, now, "Kavanii", null);
        return await publisher.PublishAsync(settings, doc, ct);
    }

    /// <summary>
    /// The scheduled part (runs with the 15-minute marketing loop): queued website items whose time has come. Items that
    /// failed wait for someone to press "Publish again"; paused or unapproved campaigns are skipped.
    /// </summary>
    public static async Task<int> PublishDueAsync(IServiceProvider sp, CancellationToken ct)
    {
        var settings = WebsiteSettings.From(sp.GetRequiredService<IConfiguration>());
        if (!settings.Configured) return 0;
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var publisher = sp.GetRequiredService<WebsitePublisher>();
        var gate = sp.GetRequiredService<ICampaignGate>();
        var audit = sp.GetRequiredService<AuditLog>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        // Advisory mode or the emergency stop: scheduled posts wait (they aren't marked failed).
        if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is not null ||
            await Automation.ModeAsync(db, AutomationActivities.WebsitePublishing, ct) == AutomationModes.Advisory) return 0;
        var due = await db.Set<StudioItem>()
            .Where(i => i.Status == StudioItemStatuses.Queued && i.PublishedUtc == null && i.PublishError == null &&
                        (i.Channel == StudioChannels.SeoArticle || i.Channel == StudioChannels.LandingPage) &&
                        (i.ScheduledUtc == null || i.ScheduledUtc <= now))
            .OrderBy(i => i.ScheduledUtc).Take(20).ToListAsync(ct);
        var published = 0;
        foreach (var item in due)
        {
            var verdict = await gate.CheckAsync(item.ProgramId, item.Channel, ct);
            if (!verdict.Allowed) continue;
            var program = await db.Set<MarketingProgram>().AsNoTracking().FirstAsync(p => p.Id == item.ProgramId, ct);
            try
            {
                var result = await PublishStudioItemAsync(db, publisher, settings, item, program, now, ct);
                published++;
                await audit.WriteAsync("system", null, AutoPublisher, StudioAuditActions.Queue, $"content {item.Id}",
                    AuditStatus.Success, $"published to website (scheduled): {result.ChangeUrl}");
            }
            catch (WebsitePublishException ex)
            {
                await audit.WriteAsync("system", null, AutoPublisher, StudioAuditActions.Queue, $"content {item.Id}",
                    AuditStatus.Failure, "website publish failed: " + ex.Message);
            }
            await db.SaveChangesAsync(ct);
        }
        return published;
    }

    private static string? Cut(string? s) => s is null ? null : s.Length <= 500 ? s : s[..500];

    [GeneratedRegex(@"^#\s+[^\n]*\n?")]
    private static partial Regex LeadingHeading();
}
