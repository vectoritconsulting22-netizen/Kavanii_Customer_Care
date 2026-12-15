using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>One thing on the content calendar. <see cref="Local"/> is Sydney time ("yyyy-MM-ddTHH:mm"), or just the date for all-day entries.</summary>
public sealed record ContentCalendarEntry(string Key, string Kind, string Title, string? Channel, string Status, string Date,
    string? Local, DateTime? AtUtc, string? Link, Guid? CampaignId, string? CampaignName, Guid? ItemId, bool CanMove);

public static class ContentCalendarRules
{
    public const int MaxDays = 62;

    /// <summary>Studio items can be moved while they are draft, in review or approved (never queued, cancelled or rejected).</summary>
    public static bool CanMove(string status) =>
        status is StudioItemStatuses.Draft or StudioItemStatuses.InReview or StudioItemStatuses.Approved;

    private static string LocalText(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), BlogRules.Zone).ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Everything dated between two Sydney dates (inclusive), optionally for one channel and/or one campaign.</summary>
    public static async Task<(List<ContentCalendarEntry> Entries, List<object> Campaigns)> BuildAsync(BackOfficeDbContext db,
        DateOnly from, DateOnly to, string? channel, Guid? campaign, DateTime now, CancellationToken ct)
    {
        var fromUtc = BlogRules.ToUtc(from, 0);
        var toUtc = BlogRules.ToUtc(to.AddDays(1), 0);
        var programs = await db.Set<MarketingProgram>().AsNoTracking().ToListAsync(ct);
        var byId = programs.ToDictionary(p => p.Id);
        string? NameOf(Guid? id) => id is { } k && byId.TryGetValue(k, out var p) ? p.Name : null;
        var list = new List<ContentCalendarEntry>();

        // Blog slots first: their posts are shown once, as the slot.
        var slotItemIds = new HashSet<Guid>();
        var slots = await db.Set<BlogSlot>().AsNoTracking().Where(s => s.SlotUtc >= fromUtc && s.SlotUtc < toUtc).ToListAsync(ct);
        var allSlotItems = await db.Set<BlogSlot>().AsNoTracking().Where(s => s.ItemId != null).Select(s => s.ItemId!.Value).ToListAsync(ct);
        foreach (var id in allSlotItems) slotItemIds.Add(id);
        var settings = await db.Set<BlogScheduleSettings>().AsNoTracking().FirstOrDefaultAsync(ct);
        var slotItems = await db.Set<StudioItem>().AsNoTracking()
            .Where(i => slots.Select(s => s.ItemId).Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var topicIds = slots.Where(s => s.TopicId != null).Select(s => s.TopicId!.Value).ToList();
        var topics = await db.Set<BlogTopic>().AsNoTracking().Where(t => topicIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Title, ct);
        foreach (var s in slots)
        {
            var item = s.ItemId is { } iid && slotItems.TryGetValue(iid, out var found) ? found : null;
            string state = s.Skipped ? "skipped" : s.Missed ? "missed"
                : item is null ? "empty"
                : item.Status == StudioItemStatuses.Queued && item.PublishedUtc is not null ? "published"
                : item.Status;
            var title = item is not null ? item.PageTitle ?? item.Headline ?? "Blog post"
                : s.TopicId is { } t && topics.TryGetValue(t, out var tt) ? $"Blog slot: {tt}"
                : s.Skipped ? "Blog slot (skipped)" : "Blog slot (no topic yet)";
            list.Add(new($"slot:{s.Id}", "blog-slot", title, StudioChannels.SeoArticle, state, Day(BlogRules.LocalDate(s.SlotUtc)),
                LocalText(s.SlotUtc), s.SlotUtc, "#/marketing/blog", item?.ProgramId ?? settings?.ProgramId, NameOf(item?.ProgramId ?? settings?.ProgramId),
                item?.Id, false));
        }

        // Studio items.
        var items = await db.Set<StudioItem>().AsNoTracking()
            .Where(i => i.Status != StudioItemStatuses.Cancelled &&
                        ((i.ScheduledUtc >= fromUtc && i.ScheduledUtc < toUtc) || (i.PublishedUtc >= fromUtc && i.PublishedUtc < toUtc)))
            .ToListAsync(ct);
        foreach (var i in items.Where(i => !slotItemIds.Contains(i.Id)))
        {
            var published = i.PublishedUtc is not null;
            var when = i.PublishedUtc ?? i.ScheduledUtc!.Value;
            if (when < fromUtc || when >= toUtc) continue;
            var program = byId.GetValueOrDefault(i.ProgramId);
            list.Add(new($"item:{i.Id}", "content", i.Headline ?? i.PageTitle ?? program?.Name ?? "Content", i.Channel,
                published ? "published" : i.Status, Day(BlogRules.LocalDate(when)), LocalText(when), when,
                $"#/marketing/board/{i.ProgramId}", i.ProgramId, program?.Name, i.Id,
                !published && CanMove(i.Status) && program is { Status: not ProgramStatuses.Archived }));
        }

        // Campaign dates (all day).
        foreach (var p in programs.Where(p => p.Status != ProgramStatuses.Archived))
        {
            var state = p.Paused ? "paused" : p.Status;
            if (p.StartDate is { } s && s >= from && s <= to)
                list.Add(new($"start:{p.Id}", "campaign-start", $"{p.Name} starts", null, state, Day(s), null, null,
                    $"#/marketing/programs/{p.Id}", p.Id, p.Name, null, false));
            if (p.EndDate is { } e && e >= from && e <= to)
                list.Add(new($"end:{p.Id}", "campaign-end", $"{p.Name} ends", null, state, Day(e), null, null,
                    $"#/marketing/programs/{p.Id}", p.Id, p.Name, null, false));
        }

        // A/B tests: when they started and ended.
        var tests = await db.Set<AbTest>().AsNoTracking().Where(t => (t.StartedUtc >= fromUtc && t.StartedUtc < toUtc) ||
            (t.EndedUtc >= fromUtc && t.EndedUtc < toUtc)).ToListAsync(ct);
        foreach (var t in tests)
        {
            if (t.StartedUtc is { } s && s >= fromUtc && s < toUtc)
                list.Add(new($"abs:{t.Id}", "ab-test", $"A/B test “{t.Name}” starts", null, t.Status, Day(BlogRules.LocalDate(s)),
                    LocalText(s), s, $"#/marketing/ab-tests/{t.Id}", null, null, null, false));
            if (t.EndedUtc is { } e && e >= fromUtc && e < toUtc)
                list.Add(new($"abe:{t.Id}", "ab-test", $"A/B test “{t.Name}” ends", null, t.Status, Day(BlogRules.LocalDate(e)),
                    LocalText(e), e, $"#/marketing/ab-tests/{t.Id}", null, null, null, false));
        }

        // Email and SMS sends (broadcasts and review requests) that went out. Sequences have no fixed dates, so they aren't shown.
        var batches = await db.Set<MarketingBatch>().AsNoTracking().Where(b => b.CreatedUtc >= fromUtc && b.CreatedUtc < toUtc).ToListAsync(ct);
        foreach (var b in batches)
            list.Add(new($"batch:{b.Id}", "email", $"{(b.Channel == "sms" ? "SMS" : "Email")} to “{b.Tag}” ({b.Sent} sent)", b.Channel,
                b.Simulated ? "recorded" : "sent", Day(BlogRules.LocalDate(b.CreatedUtc)), LocalText(b.CreatedUtc), b.CreatedUtc,
                "#/marketing/engage", b.CampaignId, b.CampaignName ?? NameOf(b.CampaignId), null, false));

        IEnumerable<ContentCalendarEntry> q = list;
        if (!string.IsNullOrWhiteSpace(channel))
        {
            var c = channel.Trim().ToLowerInvariant();
            q = q.Where(e => e.Channel == c || (e.Kind.StartsWith("campaign-", StringComparison.Ordinal) && e.CampaignId is { } k &&
                                               byId.TryGetValue(k, out var p) && p.ChannelList().Contains(c, StringComparer.OrdinalIgnoreCase)));
        }
        if (campaign is { } cid) q = q.Where(e => e.CampaignId == cid);
        var campaigns = programs.Where(p => p.Status != ProgramStatuses.Archived).OrderBy(p => p.Name)
            .Select(p => (object)new { p.Id, p.Name }).ToList();
        return (q.OrderBy(e => e.Local ?? e.Date + "T00:00").ThenBy(e => e.Kind).ThenBy(e => e.Title).ToList(), campaigns);
    }

    // ---------- Repurpose ----------

    public static readonly string[] SocialChannels = [StudioChannels.LinkedIn, StudioChannels.Facebook, StudioChannels.Instagram];

    /// <summary>The first real paragraph of an article, as plain text, cut at a word to fit <paramref name="max"/> characters.</summary>
    public static string Excerpt(string? body, int max)
    {
        foreach (var raw in Regex.Split(body ?? "", @"\r?\n\s*\r?\n"))
        {
            var p = raw.Trim();
            if (p.Length == 0 || p.StartsWith('#') || p.StartsWith("---", StringComparison.Ordinal) || p.StartsWith("![", StringComparison.Ordinal)) continue;
            p = Regex.Replace(p, @"\[([^\]]+)\]\([^)]*\)", "$1");
            p = Regex.Replace(p, @"[*_`>]+", "");
            p = Regex.Replace(p, @"\s+", " ").Trim();
            if (p.Length == 0) continue;
            if (p.Length <= max) return p;
            var cut = p[..max];
            var space = cut.LastIndexOf(' ');
            return (space > max / 2 ? cut[..space] : cut).TrimEnd(',', ';', ':', '.', ' ') + "…";
        }
        return "";
    }

    public static string? Truncate(string? s, int max) =>
        s is null ? null : s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
}

public sealed record RepurposeRequest(string[]? Channels, Guid? CampaignId);

public static partial class MarketingEndpoints
{
    private static void MapContentCalendarEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/calendar", ContentCalendarView);
        view.MapGet("/studio/items/{id:guid}/repurpose-options", RepurposeOptions);
        manage.MapPost("/studio/items/{id:guid}/repurpose", RepurposeItem);
    }

    private static async Task<IResult> ContentCalendarView(string? from, string? to, string? channel, Guid? campaign,
        BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var today = BlogRules.LocalDate(now);
        var start = new DateOnly(today.Year, today.Month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        if (from is not null && !DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out start))
            return Bad("Choose a start date as YYYY-MM-DD.");
        if (to is not null && !DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out end))
            return Bad("Choose an end date as YYYY-MM-DD.");
        if (from is not null && to is null) end = start.AddDays(6);
        if (end < start) return Bad("The end date is before the start date.");
        if (end.DayNumber - start.DayNumber + 1 > ContentCalendarRules.MaxDays)
            return Bad($"Choose {ContentCalendarRules.MaxDays} days or fewer.");
        if (!string.IsNullOrWhiteSpace(channel) && !StudioChannels.All.Contains(channel.Trim().ToLowerInvariant()))
            return Bad("That channel isn't one we use.");
        var (entries, campaigns) = await ContentCalendarRules.BuildAsync(db, start, end, channel, campaign, now, ct);
        return Results.Ok(new
        {
            from = start.ToString("yyyy-MM-dd"), to = end.ToString("yyyy-MM-dd"), timeZone = "Australia/Sydney",
            today = today.ToString("yyyy-MM-dd"), nowUtc = now, entries, campaigns,
        });
    }

    // ================= Repurpose a blog post into social drafts =================

    private static (string? Problem, StudioItem? Item) CheckRepurposeSource(StudioItem? item)
    {
        if (item is null) return ("That content wasn't found.", null);
        if (item.Channel != StudioChannels.SeoArticle) return ("Only blog posts (SEO articles) can be turned into social posts.", null);
        if (item.Status is not (StudioItemStatuses.Approved or StudioItemStatuses.Queued))
            return ("The blog post needs to be approved first.", null);
        return (null, item);
    }

    private static async Task<IResult> RepurposeOptions(Guid id, BackOfficeDbContext db, IAiClient ai, CancellationToken ct)
    {
        var item = await db.Set<StudioItem>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return NotFound("content");
        var (problem, _) = CheckRepurposeSource(item);
        var programs = await db.Set<MarketingProgram>().AsNoTracking()
            .Where(p => p.Status == ProgramStatuses.Approved && !p.Paused).OrderBy(p => p.Name).ToListAsync(ct);
        var source = programs.FirstOrDefault(p => p.Id == item.ProgramId) ?? await db.Set<MarketingProgram>().AsNoTracking().FirstAsync(p => p.Id == item.ProgramId, ct);
        var made = await db.Set<StudioItem>().AsNoTracking()
            .Where(i => i.SourceItemId == id && i.Status != StudioItemStatuses.Cancelled)
            .Select(i => new { i.Id, i.Channel, i.ProgramId, i.Status }).ToListAsync(ct);
        return Results.Ok(new
        {
            canRepurpose = problem is null, reason = problem,
            articleUrl = item.PublishedUrl, aiAvailable = ai.IsConfigured,
            sourceCampaign = new { source.Id, source.Name, Channels = source.ChannelList() },
            channels = ContentCalendarRules.SocialChannels.Select(c => new { channel = c, label = StudioChannels.Label(c) }),
            campaigns = programs.Select(p => new { p.Id, p.Name, Channels = p.ChannelList(), p.ContentMode }),
            existing = made,
        });
    }

    private static async Task<IResult> RepurposeItem(Guid id, RepurposeRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        IAiClient ai, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var source = await db.Set<StudioItem>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        var (problem, _) = CheckRepurposeSource(source);
        if (problem is not null) return source is null ? NotFound("content") : Problem(StatusCodes.Status409Conflict, problem);
        var channels = (request?.Channels ?? []).Select(c => (c ?? "").Trim().ToLowerInvariant()).Distinct().ToList();
        if (channels.Count == 0) return Bad("Choose at least one of LinkedIn, Facebook and Instagram.");
        if (channels.Any(c => !ContentCalendarRules.SocialChannels.Contains(c))) return Bad("Only LinkedIn, Facebook and Instagram are supported.");

        var targetId = request?.CampaignId ?? source!.ProgramId;
        var target = await db.Set<MarketingProgram>().FirstOrDefaultAsync(p => p.Id == targetId, ct);
        if (target is null || target.Status == ProgramStatuses.Archived) return NotFound("campaign");
        if (target.Status != ProgramStatuses.Approved)
            return Problem(StatusCodes.Status409Conflict, $"“{target.Name}” isn't approved yet, so it can't take new content. Choose an approved campaign.");
        if (target.Paused)
            return Problem(StatusCodes.Status409Conflict, $"“{target.Name}” is paused. Resume it or choose another campaign.");
        var missing = channels.Where(c => !target.ChannelList().Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();
        if (missing.Count > 0)
        {
            var others = await db.Set<MarketingProgram>().AsNoTracking()
                .Where(p => p.Status == ProgramStatuses.Approved && !p.Paused && p.Id != target.Id).ToListAsync(ct);
            var alternatives = others.Where(p => channels.All(c => p.ChannelList().Contains(c, StringComparer.OrdinalIgnoreCase)))
                .Select(p => new { p.Id, p.Name }).ToList();
            var labels = string.Join(", ", missing.Select(StudioChannels.Label));
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: $"“{target.Name}” doesn't include {labels}. Choose another approved campaign that does" +
                       (alternatives.Count == 0 ? " (none has all of them yet), or leave those channels out." : ", or leave those channels out.") +
                       " An approved campaign is never changed from here.",
                extensions: new Dictionary<string, object?> { ["code"] = "channels_missing", ["missing"] = missing, ["alternatives"] = alternatives });
        }
        var already = await db.Set<StudioItem>().AsNoTracking()
            .Where(i => i.SourceItemId == id && i.ProgramId == target.Id && i.Status != StudioItemStatuses.Cancelled && channels.Contains(i.Channel))
            .Select(i => i.Channel).ToListAsync(ct);
        if (already.Count > 0)
            return Problem(StatusCodes.Status409Conflict,
                $"There is already a draft from this post for {string.Join(", ", already.Select(StudioChannels.Label))} in this campaign. Edit that one instead.");

        var url = !string.IsNullOrWhiteSpace(source!.PublishedUrl) && StudioRules.IsWebUrl(source.PublishedUrl) ? source.PublishedUrl : null;
        var now = Now(clock);
        var me = StaffName(user);
        var settings = await StudioSettingsAsync(db, ct);
        var useAi = ai.IsConfigured && target.ContentMode != ContentModes.Manual;
        string? aiNote = null;
        if (!ai.IsConfigured) aiNote = "AI isn't set up on this server, so these drafts use the post's headline and first paragraph. Rewrite them before approving.";
        else if (!useAi) aiNote = "This campaign is set to fully manual, so no AI was used. The drafts use the post's headline and first paragraph.";

        var brief = "\n\nTurn this blog post into one social post. Don't copy it word for word; write it for the network. " +
                    (url is null ? "" : $"The post links to the article at {url}, so don't paste the address into the text. ") +
                    $"\nArticle title: {source.PageTitle ?? source.Headline}\nArticle text:\n{ContentCalendarRules.Truncate(source.Body, 6000)}";
        var created = new List<StudioItem>();
        var aiFailed = false;
        foreach (var channel in channels)
        {
            var item = new StudioItem
            {
                ProgramId = target.Id, Channel = channel, SourceItemId = source.Id, ImageId = source.ImageId,
                ImageSource = source.ImageId is null ? ImageSources.None : source.ImageSource, LandingUrl = url,
                CreatedById = StaffId(user), CreatedBy = me, CreatedUtc = now, UpdatedUtc = now,
            };
            AiCopy? copy = null;
            if (useAi)
            {
                var (c, failure) = await WriteCopyAsync(ai, target, channel, settings, ct, brief);
                if (failure is null) copy = c; else aiFailed = true;
            }
            if (copy is not null)
            {
                item.CopySource = CopySources.Ai;
                ApplyCopy(item, copy with { TargetKeyword = null, PageTitle = null, MetaDescription = null, Headings = null, InternalLinks = null });
                item.Headline = ContentCalendarRules.Truncate(item.Headline, StudioRules.Limits(channel).Headline);
            }
            else
            {
                var limits = StudioRules.Limits(channel);
                item.CopySource = CopySources.User;
                item.Headline = ContentCalendarRules.Truncate(source.Headline ?? source.PageTitle, limits.Headline);
                item.Body = StudioRules.WithDisclaimer(ContentCalendarRules.Excerpt(source.Body, Math.Min(limits.SoftBody, 600)), channel, settings);
                item.Cta = ContentCalendarRules.Truncate(target.CallToAction ?? "Read the article", 200);
            }
            created.Add(item);
        }
        if (aiFailed) aiNote = "The AI service didn't answer for some posts, so those use the post's headline and first paragraph. Rewrite them before approving.";

        foreach (var item in created)
        {
            db.Set<StudioItem>().Add(item);
            AddStudioVersion(db, item, item.CopySource == CopySources.Ai ? "generated" : "created", me, now);
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Studio, $"content {source.Id}", AuditStatus.Success,
            $"repurpose: {created.Count} drafts ({string.Join(",", channels)}) into campaign {target.Id}");
        return Results.Ok(new
        {
            campaignId = target.Id, campaignName = target.Name,
            items = created.Select(i => new { i.Id, i.Channel, i.Headline, i.CopySource, i.Status }),
            note = aiNote,
            warning = url is null ? "The blog post isn't live yet, so the drafts have no link. Add it before approving." : null,
            link = $"#/marketing/board/{target.Id}",
        });
    }
}
