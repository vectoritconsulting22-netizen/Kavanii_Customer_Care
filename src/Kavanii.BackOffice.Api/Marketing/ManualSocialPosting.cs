using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Posting by hand on LinkedIn, Facebook or Instagram: a person copies the approved words and graphic, posts them
/// on the network themselves, then records where the post went. Works whether or not the network is connected, and
/// a recorded post is never posted again by the scheduled job.
/// </summary>
public static class ManualSocialPosting
{
    public const string AuditAction = "marketing.social.manual";

    /// <summary>Where to post from on each network (the company page or Meta Business Suite composer).</summary>
    public static string OpenUrl(string channel, SocialSettings s) => channel switch
    {
        StudioChannels.LinkedIn when s.LinkedInOrganizationId is { } org && !org.StartsWith("urn:", StringComparison.Ordinal)
            => $"https://www.linkedin.com/company/{Uri.EscapeDataString(org)}/admin/page-posts/published/",
        StudioChannels.LinkedIn => "https://www.linkedin.com/feed/",
        _ => "https://business.facebook.com/latest/composer",
    };

    private static readonly Dictionary<string, string[]> Hosts = new()
    {
        [StudioChannels.LinkedIn] = ["linkedin.com", "lnkd.in"],
        [StudioChannels.Facebook] = ["facebook.com", "fb.com", "fb.watch"],
        [StudioChannels.Instagram] = ["instagram.com"],
    };

    /// <summary>The post's public address must be an https link on the network it was posted to.</summary>
    public static string? ValidatePostUrl(string channel, string? raw, out string url)
    {
        url = (raw ?? "").Trim();
        var label = StudioChannels.Label(channel);
        if (url.Length == 0) return $"Paste the link to the {label} post.";
        if (url.Length > 500) return "That link is too long (500 characters at most).";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return $"Paste the full https:// link to the {label} post.";
        var host = uri.Host.ToLowerInvariant();
        if (!Hosts[channel].Any(h => host == h || host.EndsWith("." + h, StringComparison.Ordinal)))
            return $"That isn't a {label} link. Open the post on {label} and copy its address.";
        if (uri.AbsolutePath.Trim('/').Length == 0)
            return $"That's the {label} home page. Copy the address of the post itself.";
        url = uri.ToString();
        return null;
    }

    /// <summary>Approved or queued (and not yet posted by the connection) under a campaign that allows the channel.</summary>
    public static string? CannotPost(StudioItem item, SocialPublication? row)
    {
        if (!SocialPublishing.IsSocialChannel(item.Channel)) return "Only LinkedIn, Facebook and Instagram content can be posted by hand.";
        if (item.Status is not (StudioItemStatuses.Approved or StudioItemStatuses.Queued))
            return "Only approved content can be posted.";
        if (row is { PublishedUtc: not null, PlatformPostId: not null })
            return $"This was already posted to {StudioChannels.Label(item.Channel)} automatically.";
        return null;
    }
}

public sealed record ManualPostRequest(string? Url);

public static partial class MarketingEndpoints
{
    private static void MapManualPostEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/studio/items/{id:guid}/post-kit", StudioPostKit);
        manage.MapPost("/studio/items/{id:guid}/mark-posted", MarkStudioItemPosted);
        manage.MapPost("/studio/items/{id:guid}/unmark-posted", UnmarkStudioItemPosted);
    }

    /// <summary>Everything a person needs to post an approved item by hand: the exact words, the graphic and where to go.</summary>
    private static async Task<IResult> StudioPostKit(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, SocialSettings s,
        CancellationToken ct)
    {
        var item = await db.Set<StudioItem>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return NotFound("content");
        if (!SocialPublishing.IsSocialChannel(item.Channel))
            return Problem(StatusCodes.Status409Conflict, "Only LinkedIn, Facebook and Instagram content can be posted by hand.");
        var p = await db.Set<MarketingProgram>().AsNoTracking().FirstAsync(x => x.Id == item.ProgramId, ct);
        var image = item.ImageId is { } imgId
            ? await db.Set<MarketingImage>().AsNoTracking().Where(i => i.Id == imgId)
                .Select(i => new { i.Id, i.ContentType, i.AltText, i.IsSample, i.FileName }).FirstOrDefaultAsync(ct)
            : null;
        var content = SocialPublishing.Compose(item, p,
            image is null ? null : new SocialImage(image.Id, [], image.ContentType, image.AltText));
        var row = await db.Set<SocialPublication>().AsNoTracking().FirstOrDefaultAsync(r => r.StudioItemId == item.Id, ct);
        var gate = ProgramCampaignGate.Evaluate(p, item.Channel);
        var blocked = ManualSocialPosting.CannotPost(item, row) ?? (gate.Allowed ? null : gate.Reason);
        var warnings = new List<string>();
        if (image?.IsSample == true)
            warnings.Add("The graphic is a demo placeholder. Don't post it: choose a real image (or none) first.");
        if (item.Channel == StudioChannels.Instagram && image is null)
            warnings.Add("Instagram posts need an image. Add a graphic before posting.");
        if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is { } stopped)
            warnings.Add("Publishing is stopped (" + stopped + "). Check with your lead before posting by hand.");
        if (item.ScheduledUtc is { } at && s.Configured(item.Channel) && item.PublishedUtc is null)
            warnings.Add($"It's also scheduled to post automatically at {at:yyyy-MM-dd HH:mm} UTC. Recording it as posted stops that.");
        var manual = row is { PublishedUtc: not null, PlatformPostId: null };
        // Posted by hand, the link isn't attached separately, so it goes in the words (Instagram captions get none).
        var text = content.Link is { } link && !content.Text.Contains(link, StringComparison.Ordinal)
            ? content.Text + "\n\n" + link
            : content.Text;
        return Results.Ok(new
        {
            channel = item.Channel,
            label = StudioChannels.Label(item.Channel),
            text,
            link = content.Link,
            title = content.Title,
            imageUrl = image is null ? null : MediaUrl(image.Id),
            imageAlt = image?.AltText,
            imageFileName = image?.FileName,
            openUrl = ManualSocialPosting.OpenUrl(item.Channel, s),
            connected = s.Configured(item.Channel),
            limit = StudioRules.Limits(item.Channel),
            warnings,
            canPost = blocked is null && CanManageArea(user, "content"),
            blockedReason = blocked,
            posted = item.PublishedUtc is not null,
            postedByHand = manual,
            postedUrl = item.PublishedUrl,
            postedUtc = item.PublishedUtc,
        });
    }

    /// <summary>Records that a person posted the item themselves, with the link to the post.</summary>
    private static async Task<IResult> MarkStudioItemPosted(Guid id, ManualPostRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var item = await db.Set<StudioItem>().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return NotFound("content");
        var row = await db.Set<SocialPublication>().FirstOrDefaultAsync(r => r.StudioItemId == item.Id, ct);
        if (ManualSocialPosting.CannotPost(item, row) is { } blocked) return Problem(StatusCodes.Status409Conflict, blocked);
        if (ManualSocialPosting.ValidatePostUrl(item.Channel, request?.Url, out var url) is { } invalid) return Bad(invalid);
        var verdict = await gate.CheckAsync(item.ProgramId, item.Channel, ct);
        if (!verdict.Allowed) return ProgramCampaignGate.Refusal(verdict);
        var now = Now(clock);
        var name = StaffName(user);
        var corrected = item.PublishedUtc is not null;
        if (item.Status == StudioItemStatuses.Approved)
        {
            item.Status = StudioItemStatuses.Queued;
            item.QueuedUtc = now;
            item.QueuedBy = name;
        }
        if (row is null) db.Set<SocialPublication>().Add(row = new SocialPublication { StudioItemId = item.Id, Channel = item.Channel });
        row.Url = url;
        row.PlatformPostId = null;
        row.PublishedUtc ??= now;
        row.Error = null;
        item.PublishedUrl = url;
        item.PublishedUtc ??= now;
        item.PublishError = null;
        item.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ManualSocialPosting.AuditAction, $"content {item.Id}", AuditStatus.Success,
            $"{(corrected ? "post link corrected" : "posted by hand")} on {item.Channel}: {url}");
        return Results.Ok(new
        {
            detail = await StudioItemDetailAsync(db, item, user, ct),
            message = corrected
                ? "Post link updated."
                : $"Recorded as posted to {StudioChannels.Label(item.Channel)} by {name}. It won't be posted again automatically.",
        });
    }

    /// <summary>Undoes a hand-posted record (wrong item, or the post was deleted). Automatic posts can't be undone here.</summary>
    private static async Task<IResult> UnmarkStudioItemPosted(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        SocialSettings s, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var item = await db.Set<StudioItem>().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return NotFound("content");
        var row = await db.Set<SocialPublication>().FirstOrDefaultAsync(r => r.StudioItemId == item.Id, ct);
        if (row is not { PublishedUtc: not null, PlatformPostId: null } || item.PublishedUtc is null)
            return Problem(StatusCodes.Status409Conflict, "Only a post recorded by hand can be undone.");
        var now = Now(clock);
        var old = item.PublishedUrl;
        db.Set<SocialPublication>().Remove(row);
        item.PublishedUrl = null;
        item.PublishedUtc = null;
        // Not posted again by surprise: it waits for someone to press Publish or post it by hand.
        item.PublishError = s.Configured(item.Channel)
            ? "Hand-posted record undone. Press Publish to post it, or post it by hand again."
            : SocialPublishing.NotConnectedNote(item.Channel);
        item.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ManualSocialPosting.AuditAction, $"content {item.Id}", AuditStatus.Success,
            $"hand-posted record undone on {item.Channel} (was {old})");
        return Results.Ok(new { detail = await StudioItemDetailAsync(db, item, user, ct), message = "The posted record was removed." });
    }
}
