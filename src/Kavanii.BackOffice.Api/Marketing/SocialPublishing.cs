using System.Security.Claims;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// ---------- Entities ----------

/// <summary>Where a studio item went on LinkedIn, Facebook or Instagram (one row per item).</summary>
public sealed class SocialPublication
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid StudioItemId { get; set; }
    public string Channel { get; set; } = "";

    /// <summary>The platform's id for the post (LinkedIn share or ugcPost URN, Facebook post id, Instagram media id).</summary>
    public string? PlatformPostId { get; set; }

    public string? Url { get; set; }
    public DateTime? PublishedUtc { get; set; }
    public string? Error { get; set; }
    public int Attempts { get; set; }
    public DateTime? LastAttemptUtc { get; set; }
    public DateTime? CommentsCheckedUtc { get; set; }
}

/// <summary>A comment someone left on one of our posts, and the reply a person drafted (and sent) for it.</summary>
public sealed class SocialComment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PublicationId { get; set; }
    public string Channel { get; set; } = "";
    public string PlatformCommentId { get; set; } = "";
    public string? Author { get; set; }
    public string Text { get; set; } = "";
    public DateTime? CommentedUtc { get; set; }
    public DateTime FetchedUtc { get; set; }

    /// <summary>One of <see cref="SocialReplyStatuses"/>.</summary>
    public string ReplyStatus { get; set; } = SocialReplyStatuses.None;

    public string? ReplyDraft { get; set; }
    public string? DraftedBy { get; set; }
    public bool DraftFromAi { get; set; }
    public string? RepliedBy { get; set; }
    public DateTime? RepliedUtc { get; set; }
    public string? ReplyError { get; set; }
}

public static class SocialReplyStatuses
{
    public const string None = "none";
    public const string Draft = "draft";
    public const string Sent = "sent";
    public const string Dismissed = "dismissed";
}

public sealed class SocialPublicationConfiguration : IEntityTypeConfiguration<SocialPublication>
{
    public void Configure(EntityTypeBuilder<SocialPublication> e)
    {
        e.ToTable("MarketingSocialPublication");
        e.HasKey(x => x.Id);
        e.HasIndex(x => x.StudioItemId).IsUnique();
        e.Property(x => x.Channel).HasMaxLength(30).IsRequired();
        e.Property(x => x.PlatformPostId).HasMaxLength(200);
        e.Property(x => x.Url).HasMaxLength(500);
        e.Property(x => x.Error).HasMaxLength(500);
    }
}

public sealed class SocialCommentConfiguration : IEntityTypeConfiguration<SocialComment>
{
    public void Configure(EntityTypeBuilder<SocialComment> e)
    {
        e.ToTable("MarketingSocialComment");
        e.HasKey(x => x.Id);
        e.HasIndex(x => new { x.Channel, x.PlatformCommentId }).IsUnique();
        e.HasIndex(x => new { x.ReplyStatus, x.CommentedUtc });
        e.Property(x => x.Channel).HasMaxLength(30).IsRequired();
        e.Property(x => x.PlatformCommentId).HasMaxLength(200).IsRequired();
        e.Property(x => x.Author).HasMaxLength(200);
        e.Property(x => x.Text).HasMaxLength(4000).IsRequired();
        e.Property(x => x.ReplyStatus).HasMaxLength(20).IsRequired();
        e.Property(x => x.ReplyDraft).HasMaxLength(2000);
        e.Property(x => x.DraftedBy).HasMaxLength(200);
        e.Property(x => x.RepliedBy).HasMaxLength(200);
        e.Property(x => x.ReplyError).HasMaxLength(500);
    }
}

// ---------- Publishing ----------

/// <summary>
/// Real posting for approved studio content on LinkedIn, Facebook and Instagram. Only approved, queued items under an
/// approved, un-paused campaign go out; the publishing emergency stop halts everything, and the "social-publishing"
/// activity's advisory mode holds scheduled posts. Without credentials, posting stays simulated and says so.
/// </summary>
public static class SocialPublishing
{
    public const string AutoPublisher = "Auto-post";
    public const string AuditAction = "marketing.social";

    public static bool IsSocialChannel(string channel) =>
        channel is StudioChannels.LinkedIn or StudioChannels.Facebook or StudioChannels.Instagram;

    /// <summary>Set on items queued while the network wasn't connected, so they aren't posted by surprise later.</summary>
    public static string NotConnectedNote(string channel) =>
        $"Simulated: {StudioChannels.Label(channel)} wasn't connected when this was queued, so nothing was posted. Post it by hand from the item (Post it yourself), or connect it in Admin → Settings and press Publish again.";

    /// <summary>The words that go out for each network, built from the approved item (and its tracked link).</summary>
    public static SocialPostContent Compose(StudioItem item, MarketingProgram program, SocialImage? image)
    {
        var link = StudioRules.TrackedLink(item, program);
        var tags = string.Join(' ', StudioRules.HashtagList(item.Hashtags));
        string text;
        switch (item.Channel)
        {
            case StudioChannels.Instagram:
                // Links in Instagram captions aren't clickable, so none is added.
                text = Join((item.ShortBody ?? item.Body ?? "").Trim(), tags);
                return new SocialPostContent(text, null, null, image);
            case StudioChannels.LinkedIn:
                text = Join((item.Body ?? item.ShortBody ?? "").Trim(), image is not null && link is not null ? link : null, tags);
                return new SocialPostContent(text, link, item.Headline ?? program.Name, image);
            default:
                text = Join((item.Body ?? item.ShortBody ?? "").Trim(), tags);
                return new SocialPostContent(text, link, item.Headline ?? program.Name, image);
        }
    }

    private static string Join(params string?[] parts) =>
        string.Join("\n\n", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static async Task<SocialImage?> ImageAsync(BackOfficeDbContext db, StudioItem item, CancellationToken ct)
    {
        if (item.ImageId is not { } id) return null;
        var image = await db.Set<MarketingImage>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (image is null) return null;
        if (image.IsSample)
            throw new SocialPublishException("The image is a demo placeholder, which is never posted. Choose a real image (or none) and approve the post again.");
        return new SocialImage(image.Id, image.Data, image.ContentType, image.AltText);
    }

    /// <summary>Posts a studio item now. Records where it went, or why it failed (and rethrows).</summary>
    public static async Task<SocialPostResult> PublishStudioItemAsync(BackOfficeDbContext db, SocialPublisher publisher,
        SocialSettings settings, StudioItem item, MarketingProgram program, DateTime now, CancellationToken ct)
    {
        var row = await db.Set<SocialPublication>().FirstOrDefaultAsync(p => p.StudioItemId == item.Id, ct);
        if (row is null) db.Set<SocialPublication>().Add(row = new SocialPublication { StudioItemId = item.Id, Channel = item.Channel });
        if (row.PublishedUtc is not null)
            throw new SocialPublishException("This was already posted, so it isn't posted again.");
        row.Attempts++;
        row.LastAttemptUtc = now;
        try
        {
            if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is { } stopped)
                throw new SocialPublishException(stopped);
            var content = Compose(item, program, await ImageAsync(db, item, ct));
            var result = await publisher.PublishAsync(settings, item.Channel, content, ct);
            row.PlatformPostId = Cut(result.PostId, 200);
            row.Url = Cut(result.Url, 500);
            row.PublishedUtc = now;
            row.Error = null;
            item.PublishedUrl = Cut(result.Url ?? result.PostId, 500);
            item.PublishedUtc = now;
            item.PublishError = null;
            return result;
        }
        catch (SocialPublishException ex)
        {
            row.Error = Cut(ex.Message, 500);
            item.PublishError = Cut(ex.Message, 500);
            throw;
        }
    }

    /// <summary>
    /// The scheduled part (the 15-minute marketing loop): queued social items whose time has come. Failed items wait for
    /// someone to press Publish again; paused or unapproved campaigns are skipped.
    /// </summary>
    public static async Task<int> PublishDueAsync(IServiceProvider sp, CancellationToken ct)
    {
        var settings = SocialSettings.From(sp.GetRequiredService<IConfiguration>());
        var channels = new[] { StudioChannels.LinkedIn, StudioChannels.Facebook, StudioChannels.Instagram }
            .Where(settings.Configured).ToList();
        if (channels.Count == 0) return 0;
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is not null ||
            await Automation.ModeAsync(db, AutomationActivities.SocialPublishing, ct) == AutomationModes.Advisory) return 0;
        var publisher = sp.GetRequiredService<SocialPublisher>();
        var gate = sp.GetRequiredService<ICampaignGate>();
        var audit = sp.GetRequiredService<AuditLog>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var due = await db.Set<StudioItem>()
            .Where(i => i.Status == StudioItemStatuses.Queued && i.PublishedUtc == null && i.PublishError == null &&
                        channels.Contains(i.Channel) && (i.ScheduledUtc == null || i.ScheduledUtc <= now))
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
                    AuditStatus.Success, $"posted to {item.Channel} (scheduled): {result.Url ?? result.PostId}");
            }
            catch (SocialPublishException ex)
            {
                await audit.WriteAsync("system", null, AutoPublisher, StudioAuditActions.Queue, $"content {item.Id}",
                    AuditStatus.Failure, $"{item.Channel} post failed: {ex.Message}");
            }
            await db.SaveChangesAsync(ct);
        }
        return published;
    }

    /// <summary>Command centre: failed posts to retry, and comments waiting for a reply.</summary>
    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var list = new List<RecommendationCandidate>();
        var failed = await db.Set<StudioItem>().AsNoTracking()
            .Where(i => i.Status == StudioItemStatuses.Queued && i.PublishedUtc == null && i.PublishError != null &&
                        (i.Channel == StudioChannels.LinkedIn || i.Channel == StudioChannels.Facebook || i.Channel == StudioChannels.Instagram))
            .OrderBy(i => i.QueuedUtc).Take(CommandCentre.MaxPerSource).ToListAsync(ct);
        foreach (var i in failed)
        {
            var simulated = i.PublishError!.StartsWith("Simulated:", StringComparison.Ordinal);
            list.Add(new RecommendationCandidate("social-post", $"social-post:{i.Id}", "content",
                simulated ? $"Post the queued {StudioChannels.Label(i.Channel)} content for real" : $"Retry the failed {StudioChannels.Label(i.Channel)} post",
                simulated
                    ? "It was queued while the network wasn't connected, so it was only simulated. Post it yourself from the item and record the link."
                    : "Approved content didn't go out. Fix the cause, then press Publish again on the item.",
                $"{i.Headline ?? "Untitled"}: {i.PublishError}", simulated ? RecommendationImpacts.Low : RecommendationImpacts.High,
                "none", false, true, $"#/marketing/board/{i.Id}", Urgency: simulated ? 0 : 8));
        }
        var waiting = await db.Set<SocialComment>().AsNoTracking()
            .Where(c => c.ReplyStatus == SocialReplyStatuses.None || c.ReplyStatus == SocialReplyStatuses.Draft)
            .Select(c => new { c.Channel, c.FetchedUtc }).ToListAsync(ct);
        foreach (var g in waiting.GroupBy(c => c.Channel))
            list.Add(new RecommendationCandidate("social-comment", $"social-comment:{g.Key}", "content",
                $"Answer {g.Count()} {StudioChannels.Label(g.Key)} comment{(g.Count() == 1 ? "" : "s")}",
                "People commented on our posts and haven't had a reply. Draft one, check it, and send it yourself.",
                $"Oldest fetched {g.Min(c => c.FetchedUtc):d MMM yyyy}.", RecommendationImpacts.Medium, "none", false, true,
                "#/marketing/social", Urgency: Math.Min(10, g.Count())));
        return list;
    }

    internal static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}

// ---------- Endpoints ----------

public sealed record SocialReplyRequest(string? Text);

public static partial class MarketingEndpoints
{
    private static void MapSocialEndpoints(IEndpointRouteBuilder app, RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/social", SocialOverview);
        view.MapGet("/social/inbox", SocialInbox);
        manage.MapPost("/social/inbox/refresh", RefreshSocialInbox);
        manage.MapPut("/social/inbox/{id:guid}/draft", DraftSocialReply);
        manage.MapPost("/social/inbox/{id:guid}/suggest", SuggestSocialReply);
        manage.MapPost("/social/inbox/{id:guid}/send", SendSocialReply);
        manage.MapPost("/social/inbox/{id:guid}/dismiss", DismissSocialComment);
        // Instagram fetches post images from here: a signed, expiring link to one image (no sign-in).
        app.MapGet(SocialPublisher.MediaPath + "/{token}", SocialMediaFile).AllowAnonymous()
            .RequireRateLimiting(EngageSetup.PublicPolicy).WithTags("Marketing: public links");
    }

    /// <summary>Called by QueueStudioItem for a connected network: posts now, or leaves it for the scheduled job.</summary>
    internal static async Task<string> QueueSocialAsync(BackOfficeDbContext db, SocialPublisher publisher, SocialSettings s,
        StudioItem item, MarketingProgram p, DateTime now, CancellationToken ct)
    {
        var label = StudioChannels.Label(item.Channel);
        if (item.ScheduledUtc is { } at)
            return $"Queued. It posts to {label} at {at:yyyy-MM-dd HH:mm} UTC (unless social publishing is set to advisory or stopped).";
        try
        {
            var result = await SocialPublishing.PublishStudioItemAsync(db, publisher, s, item, p, now, ct);
            return $"Posted to {label}{(result.Url is null ? "." : $": {result.Url}")}";
        }
        catch (SocialPublishException ex)
        {
            return $"Queued, but posting to {label} failed: {ex.Message} Fix it, then press Publish again.";
        }
    }

    /// <summary>Called by PublishStudioItemAgain for social items: retries a failed (or simulated) post.</summary>
    internal static async Task<IResult> PublishSocialAgain(StudioItem item, ClaimsPrincipal user, BackOfficeDbContext db,
        ICampaignGate gate, AuditLog audit, TimeProvider clock, SocialPublisher publisher, SocialSettings s, CancellationToken ct)
    {
        if (item.PublishedUtc is not null)
            return Problem(StatusCodes.Status409Conflict, "This was already posted, so it isn't posted again.");
        if (!s.Configured(item.Channel))
            return Problem(StatusCodes.Status503ServiceUnavailable,
                $"{StudioChannels.Label(item.Channel)} isn't connected. Add {string.Join(" and ", s.Missing(item.Channel))} in Admin → Settings.");
        var verdict = await gate.CheckAsync(item.ProgramId, item.Channel, ct);
        if (!verdict.Allowed) return ProgramCampaignGate.Refusal(verdict);
        var p = await db.Set<MarketingProgram>().AsNoTracking().FirstAsync(x => x.Id == item.ProgramId, ct);
        var now = Now(clock);
        string message;
        try
        {
            var result = await SocialPublishing.PublishStudioItemAsync(db, publisher, s, item, p, now, ct);
            message = $"Posted to {StudioChannels.Label(item.Channel)}{(result.Url is null ? "." : $": {result.Url}")}";
        }
        catch (SocialPublishException ex)
        {
            message = "Posting failed: " + ex.Message;
        }
        item.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Queue, $"content {item.Id}",
            item.PublishError is null ? AuditStatus.Success : AuditStatus.Failure,
            "publish again: " + (item.PublishError ?? item.PublishedUrl));
        return Results.Ok(new { detail = await StudioItemDetailAsync(db, item, user, ct), message });
    }

    private static async Task<IResult> SocialMediaFile(string token, SocialPublisher publisher, BackOfficeDbContext db,
        HttpContext http, CancellationToken ct)
    {
        if (publisher.ReadMediaToken(token) is not { } id) return Results.NotFound();
        var image = await db.Set<MarketingImage>().AsNoTracking().Where(i => i.Id == id && !i.IsSample)
            .Select(i => new { i.Data, i.ContentType }).FirstOrDefaultAsync(ct);
        if (image is null) return Results.NotFound();
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.CacheControl = "public, max-age=3600";
        return Results.File(image.Data, image.ContentType);
    }

    private static async Task<IResult> SocialOverview(ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        CancellationToken ct)
    {
        var s = SocialSettings.From(config);
        var networks = new[] { StudioChannels.LinkedIn, StudioChannels.Facebook, StudioChannels.Instagram }.Select(c => new
        {
            channel = c, label = StudioChannels.Label(c), connected = s.Configured(c), missing = s.Missing(c),
            note = c == StudioChannels.Instagram && s.Instagram && s.PublicBaseUrl is null
                ? "Instagram also needs Marketing:PublicBaseUrl so it can fetch images." : null,
        });
        var items = await db.Set<StudioItem>().AsNoTracking()
            .Where(i => i.Status == StudioItemStatuses.Queued &&
                        (i.Channel == StudioChannels.LinkedIn || i.Channel == StudioChannels.Facebook || i.Channel == StudioChannels.Instagram))
            .OrderByDescending(i => i.QueuedUtc).Take(60)
            .Select(i => new
            {
                i.Id, i.ProgramId, i.Channel, i.Headline, i.ScheduledUtc, i.QueuedUtc, i.QueuedBy, i.PublishedUrl, i.PublishedUtc,
                i.PublishError,
            }).ToListAsync(ct);
        var ids = items.Select(i => i.Id).ToList();
        var pubs = await db.Set<SocialPublication>().AsNoTracking().Where(p => ids.Contains(p.StudioItemId))
            .ToDictionaryAsync(p => p.StudioItemId, ct);
        var mode = await Automation.ModeAsync(db, AutomationActivities.SocialPublishing, ct);
        return Results.Ok(new
        {
            networks,
            mode,
            stopped = await Automation.StoppedAsync(db, AutomationStops.Publishing, ct),
            posts = items.Select(i => new
            {
                i.Id, i.ProgramId, i.Channel, i.Headline, i.ScheduledUtc, i.QueuedUtc, i.QueuedBy, i.PublishedUrl, i.PublishedUtc,
                i.PublishError,
                state = i.PublishedUtc is not null ? (pubs.GetValueOrDefault(i.Id) is { PlatformPostId: null } ? "posted-by-hand" : "posted")
                    : i.PublishError is null ? "waiting"
                    : i.PublishError.StartsWith("Simulated:", StringComparison.Ordinal) ? "simulated" : "failed",
                platformPostId = pubs.GetValueOrDefault(i.Id)?.PlatformPostId,
                attempts = pubs.GetValueOrDefault(i.Id)?.Attempts ?? 0,
            }),
            canManage = CanManageArea(user, "content"),
        });
    }

    private static async Task<IResult> SocialInbox(string? status, BackOfficeDbContext db, CancellationToken ct)
    {
        var q = db.Set<SocialComment>().AsNoTracking();
        q = status switch
        {
            "all" => q,
            "done" => q.Where(c => c.ReplyStatus == SocialReplyStatuses.Sent || c.ReplyStatus == SocialReplyStatuses.Dismissed),
            _ => q.Where(c => c.ReplyStatus == SocialReplyStatuses.None || c.ReplyStatus == SocialReplyStatuses.Draft),
        };
        var comments = await q.OrderByDescending(c => c.CommentedUtc ?? c.FetchedUtc).Take(200).ToListAsync(ct);
        var pubIds = comments.Select(c => c.PublicationId).Distinct().ToList();
        var pubs = await db.Set<SocialPublication>().AsNoTracking().Where(p => pubIds.Contains(p.Id)).ToListAsync(ct);
        var itemIds = pubs.Select(p => p.StudioItemId).ToList();
        var headlines = await db.Set<StudioItem>().AsNoTracking().Where(i => itemIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => i.Headline, ct);
        var lastChecked = await db.Set<SocialPublication>().AsNoTracking().MaxAsync(p => p.CommentsCheckedUtc, ct);
        return Results.Ok(new
        {
            lastChecked,
            note = "Comments are read from LinkedIn, Facebook and Instagram when you press Refresh. Replies are only sent when a person presses Send.",
            items = comments.Select(c =>
            {
                var pub = pubs.FirstOrDefault(p => p.Id == c.PublicationId);
                return new
                {
                    c.Id, c.Channel, c.Author, c.Text, c.CommentedUtc, c.ReplyStatus, c.ReplyDraft, c.DraftedBy, c.DraftFromAi,
                    c.RepliedBy, c.RepliedUtc, c.ReplyError,
                    postUrl = pub?.Url, postHeadline = pub is null ? null : headlines.GetValueOrDefault(pub.StudioItemId),
                };
            }),
        });
    }

    /// <summary>Reads comments on posts from the last 30 days (up to 30 posts). Nothing is sent.</summary>
    private static async Task<IResult> RefreshSocialInbox(ClaimsPrincipal user, BackOfficeDbContext db, SocialPublisher publisher,
        IConfiguration config, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var s = SocialSettings.From(config);
        var now = Now(clock);
        var since = now.AddDays(-30);
        var pubs = await db.Set<SocialPublication>()
            .Where(p => p.PublishedUtc != null && p.PlatformPostId != null && p.PublishedUtc >= since)
            .OrderByDescending(p => p.PublishedUtc).Take(30).ToListAsync(ct);
        pubs = pubs.Where(p => s.Configured(p.Channel)).ToList();
        if (pubs.Count == 0)
            return Results.Ok(new { added = 0, checkedPosts = 0, errors = Array.Empty<string>(), message = "No connected posts from the last 30 days to check." });
        var known = await db.Set<SocialComment>().Select(c => c.Channel + "|" + c.PlatformCommentId).ToListAsync(ct);
        var seen = known.ToHashSet(StringComparer.Ordinal);
        int added = 0;
        var errors = new List<string>();
        foreach (var p in pubs)
        {
            try
            {
                foreach (var c in await publisher.CommentsAsync(s, p.Channel, p.PlatformPostId!, ct))
                {
                    if (c.FromUs || !seen.Add(p.Channel + "|" + c.Id)) continue;
                    db.Set<SocialComment>().Add(new SocialComment
                    {
                        PublicationId = p.Id, Channel = p.Channel, PlatformCommentId = SocialPublishing.Cut(c.Id, 200)!,
                        Author = SocialPublishing.Cut(c.Author, 200), Text = SocialPublishing.Cut(c.Text, 4000)!,
                        CommentedUtc = c.CreatedUtc, FetchedUtc = now,
                    });
                    added++;
                }
                p.CommentsCheckedUtc = now;
            }
            catch (SocialPublishException ex)
            {
                if (!errors.Contains(ex.Message)) errors.Add(ex.Message);
            }
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SocialPublishing.AuditAction, "inbox", errors.Count == 0 ? AuditStatus.Success : AuditStatus.Failure,
            $"refresh: {pubs.Count} posts, {added} new comments");
        return Results.Ok(new
        {
            added, checkedPosts = pubs.Count, errors,
            message = $"{added} new comment{(added == 1 ? "" : "s")} from {pubs.Count} post{(pubs.Count == 1 ? "" : "s")}." +
                      (errors.Count > 0 ? " Some couldn't be read: " + string.Join(" ", errors) : ""),
        });
    }

    private static async Task<IResult> DraftSocialReply(Guid id, SocialReplyRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, CancellationToken ct)
    {
        var c = await db.Set<SocialComment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("comment");
        if (c.ReplyStatus == SocialReplyStatuses.Sent) return Problem(StatusCodes.Status409Conflict, "A reply was already sent.");
        var text = Clean(request?.Text, 1250);
        c.ReplyDraft = text;
        c.DraftedBy = text is null ? null : StaffName(user);
        c.DraftFromAi = false;
        c.ReplyStatus = text is null ? SocialReplyStatuses.None : SocialReplyStatuses.Draft;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SocialPublishing.AuditAction, $"comment {c.Id}", AuditStatus.Success, "draft saved");
        return Results.Ok(c);
    }

    /// <summary>An AI draft (Australian-hosted provider only: comments can come from customers). A person edits and sends it.</summary>
    private static async Task<IResult> SuggestSocialReply(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, IAiClient ai,
        AuditLog audit, CancellationToken ct)
    {
        var c = await db.Set<SocialComment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("comment");
        if (c.ReplyStatus == SocialReplyStatuses.Sent) return Problem(StatusCodes.Status409Conflict, "A reply was already sent.");
        if (!ai.IsConfigured) return AiUnavailable(AiResult.NotConnected);
        var brand = await BrandRules.LoadAsync(db, ct);
        var result = await ai.CompleteAsync(new AiRequest("social-reply",
            "You draft a short public reply from the Kavanii team to a comment on one of Kavanii's social media posts. " +
            "Kavanii is Australian practice management software. Plain, friendly Australian English, 1 to 3 sentences, " +
            "no hashtags, no hype. If it's a question you can't answer from the facts below, invite them to contact " +
            "hello@kavanii.com.au. Never mention or guess at anyone's health, patients or account details, never offer " +
            "anything in return, and don't invent facts or promises. Answer with the reply text only.\n\n" +
            BrandRules.PromptFacts(brand),
            [new AiMessage("user", $"Network: {StudioChannels.Label(c.Channel)}\nComment:\n{c.Text}")],
            MaxTokens: 300, CustomerSensitive: true), ct);
        if (!result.Ok) return AiUnavailable(result);
        c.ReplyDraft = SocialPublishing.Cut(result.Text.Trim(), 1250);
        c.DraftedBy = StaffName(user);
        c.DraftFromAi = true;
        c.ReplyStatus = SocialReplyStatuses.Draft;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SocialPublishing.AuditAction, $"comment {c.Id}", AuditStatus.Success, "ai draft");
        return Results.Ok(c);
    }

    /// <summary>Sends the saved draft, exactly as shown. Only a person does this; the publishing stop applies.</summary>
    private static async Task<IResult> SendSocialReply(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        SocialPublisher publisher, IConfiguration config, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var c = await db.Set<SocialComment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("comment");
        if (c.ReplyStatus == SocialReplyStatuses.Sent) return Problem(StatusCodes.Status409Conflict, "A reply was already sent.");
        if (string.IsNullOrWhiteSpace(c.ReplyDraft)) return Bad("Write the reply first.");
        if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is { } stopped)
            return Problem(StatusCodes.Status409Conflict, stopped);
        var s = SocialSettings.From(config);
        if (!s.Configured(c.Channel))
            return Problem(StatusCodes.Status503ServiceUnavailable, $"{StudioChannels.Label(c.Channel)} isn't connected.");
        var pub = await db.Set<SocialPublication>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == c.PublicationId, ct);
        if (pub?.PlatformPostId is null) return NotFound("post");
        try
        {
            await publisher.ReplyAsync(s, c.Channel, pub.PlatformPostId, c.PlatformCommentId, c.ReplyDraft, ct);
            c.ReplyStatus = SocialReplyStatuses.Sent;
            c.RepliedBy = StaffName(user);
            c.RepliedUtc = Now(clock);
            c.ReplyError = null;
        }
        catch (SocialPublishException ex)
        {
            c.ReplyError = SocialPublishing.Cut(ex.Message, 500);
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SocialPublishing.AuditAction, $"comment {c.Id}",
            c.ReplyError is null ? AuditStatus.Success : AuditStatus.Failure, c.ReplyError ?? $"reply sent on {c.Channel}");
        return c.ReplyError is null
            ? Results.Ok(new { comment = c, message = "Reply sent." })
            : Problem(StatusCodes.Status502BadGateway, "The reply wasn't sent: " + c.ReplyError);
    }

    private static async Task<IResult> DismissSocialComment(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, CancellationToken ct)
    {
        var c = await db.Set<SocialComment>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("comment");
        if (c.ReplyStatus == SocialReplyStatuses.Sent) return Problem(StatusCodes.Status409Conflict, "A reply was already sent.");
        c.ReplyStatus = c.ReplyStatus == SocialReplyStatuses.Dismissed
            ? (c.ReplyDraft is null ? SocialReplyStatuses.None : SocialReplyStatuses.Draft)
            : SocialReplyStatuses.Dismissed;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SocialPublishing.AuditAction, $"comment {c.Id}", AuditStatus.Success, c.ReplyStatus);
        return Results.Ok(c);
    }
}
