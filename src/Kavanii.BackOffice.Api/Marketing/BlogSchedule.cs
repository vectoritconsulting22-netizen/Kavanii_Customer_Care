using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// The blog schedule (docs/blog-schedule-plan.md): regular blog posts on chosen days. Each post is an SEO article in a
// standing "Blog" campaign, drafted by AI from a topic a person accepted, a few days before its slot. A person always
// approves it; it then goes to the website at its slot. Nothing is ever published unapproved, in any automation mode.

// ---------- Data ----------

/// <summary>The schedule's settings (one row).</summary>
public sealed class BlogScheduleSettings
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;

    /// <summary>Off until someone saves the schedule for the first time.</summary>
    public bool Enabled { get; set; }

    public bool Paused { get; set; }

    /// <summary>The standing Blog campaign (created when the schedule is first saved).</summary>
    public Guid? ProgramId { get; set; }

    /// <summary>Comma-separated days: mon,tue,wed,thu,fri,sat,sun.</summary>
    public string Days { get; set; } = "tue";

    /// <summary>Minutes after midnight, Sydney time.</summary>
    public int TimeMinutes { get; set; } = 9 * 60;

    /// <summary>One of <see cref="BlogCadences"/>.</summary>
    public string Cadence { get; set; } = BlogCadences.Weekly;

    /// <summary>Fortnightly: the week this date falls in is an "on" week.</summary>
    public DateOnly AnchorDate { get; set; }

    public int LeadDays { get; set; } = 5;
    public int ReminderDays { get; set; } = 2;

    /// <summary>One of <see cref="BlogImageModes"/>.</summary>
    public string ImageMode { get; set; } = BlogImageModes.Ai;

    public int MonthlyCap { get; set; } = 12;

    /// <summary>Comma-separated addresses for reminders. Empty: the campaign owner, else the automation alert address.</summary>
    public string? ReminderEmails { get; set; }

    /// <summary>The website's blog folder, as file names without ".md" (refreshed daily), for the "already written" check.</summary>
    public string? WebsitePosts { get; set; }

    public DateTime? WebsitePostsCheckedUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class BlogCadences
{
    public const string Weekly = "weekly";
    public const string Fortnightly = "fortnightly";
    public const string Monthly = "monthly";
    public static readonly string[] All = [Weekly, Fortnightly, Monthly];
}

public static class BlogImageModes
{
    public const string Ai = "ai";
    public const string Default = "default";
    public const string None = "none";
    public static readonly string[] All = [Ai, Default, None];
}

/// <summary>A blog topic: suggested (by AI or a person), then accepted or rejected by a person.</summary>
public sealed class BlogTopic
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string? Keyword { get; set; }
    public string? Notes { get; set; }

    /// <summary>One of <see cref="BlogTopicSources"/>.</summary>
    public string Source { get; set; } = BlogTopicSources.Staff;

    /// <summary>One of <see cref="BlogTopicStatuses"/>.</summary>
    public string Status { get; set; } = BlogTopicStatuses.Suggested;

    /// <summary>Accepted topics are used in this order (lowest first).</summary>
    public int Position { get; set; }

    /// <summary>An existing post or topic this looks close to, if any.</summary>
    public string? SimilarTo { get; set; }

    public string? Why { get; set; }
    public Guid? UsedSlotId { get; set; }
    public string CreatedBy { get; set; } = "";
    public string? DecidedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class BlogTopicStatuses
{
    public const string Suggested = "suggested";
    public const string Accepted = "accepted";
    public const string Used = "used";
    public const string Rejected = "rejected";
    public static readonly string[] All = [Suggested, Accepted, Used, Rejected];
}

public static class BlogTopicSources
{
    public const string Staff = "staff";
    public const string Ai = "ai";
}

/// <summary>One publishing time. Its post is an ordinary SEO article (<see cref="ItemId"/>).</summary>
public sealed class BlogSlot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime SlotUtc { get; set; }

    /// <summary>A topic chosen for this slot (pinned by a person, or taken from the list when drafted).</summary>
    public Guid? TopicId { get; set; }

    public Guid? ItemId { get; set; }
    public bool Skipped { get; set; }
    public string? SkippedBy { get; set; }

    /// <summary>Its post wasn't approved in time and moved on to <see cref="MovedToSlotId"/>.</summary>
    public bool Missed { get; set; }

    public Guid? MovedToSlotId { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTime? DraftedUtc { get; set; }
    public DateTime? ReminderSentUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class BlogScheduleSettingsConfiguration : IEntityTypeConfiguration<BlogScheduleSettings>
{
    public void Configure(EntityTypeBuilder<BlogScheduleSettings> e)
    {
        e.ToTable("BlogScheduleSettings");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.Days).HasMaxLength(40).IsRequired();
        e.Property(x => x.Cadence).HasMaxLength(20).IsRequired();
        e.Property(x => x.ImageMode).HasMaxLength(20).IsRequired();
        e.Property(x => x.ReminderEmails).HasMaxLength(1000);
        e.Property(x => x.WebsitePosts).HasMaxLength(20000);
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

public sealed class BlogTopicConfiguration : IEntityTypeConfiguration<BlogTopic>
{
    public void Configure(EntityTypeBuilder<BlogTopic> e)
    {
        e.ToTable("BlogTopics");
        e.HasKey(x => x.Id);
        e.Property(x => x.Title).HasMaxLength(200).IsRequired();
        e.Property(x => x.Keyword).HasMaxLength(120);
        e.Property(x => x.Notes).HasMaxLength(2000);
        e.Property(x => x.Source).HasMaxLength(20).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.SimilarTo).HasMaxLength(300);
        e.Property(x => x.Why).HasMaxLength(500);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.Property(x => x.DecidedBy).HasMaxLength(200);
        e.HasIndex(x => new { x.Status, x.Position });
    }
}

public sealed class BlogSlotConfiguration : IEntityTypeConfiguration<BlogSlot>
{
    public void Configure(EntityTypeBuilder<BlogSlot> e)
    {
        e.ToTable("BlogSlots");
        e.HasKey(x => x.Id);
        e.HasIndex(x => x.SlotUtc).IsUnique();
        e.HasIndex(x => x.ItemId);
        e.Property(x => x.SkippedBy).HasMaxLength(200);
        e.Property(x => x.LastError).HasMaxLength(500);
    }
}

// ---------- Rules ----------

public static partial class BlogRules
{
    public const string Actor = "Blog schedule";
    public const int HorizonWeeks = 8;
    public const int MaxAttempts = 3;
    public const int MaxRewrites = 3;
    public const int MaxPerWeek = 3;
    public const int LowTopics = 2;

    public static readonly TimeZoneInfo Zone = SupportHours.FindZone("Australia/Sydney") ?? TimeZoneInfo.Utc;

    private static readonly string[] DayNames = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];

    public static IReadOnlyList<DayOfWeek> ParseDays(string? days) =>
        (days ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => Array.IndexOf(DayNames, d.ToLowerInvariant())).Where(i => i >= 0).Distinct()
            .Select(i => (DayOfWeek)i).OrderBy(d => ((int)d + 6) % 7).ToList();

    public static string FormatDays(IEnumerable<DayOfWeek> days) =>
        string.Join(',', days.Distinct().OrderBy(d => ((int)d + 6) % 7).Select(d => DayNames[(int)d]));

    /// <summary>Sydney local date and time to UTC. A time in the spring-forward gap moves an hour later.</summary>
    public static DateTime ToUtc(DateOnly date, int minutes)
    {
        var local = date.ToDateTime(new TimeOnly(minutes / 60, minutes % 60), DateTimeKind.Unspecified);
        if (Zone.IsInvalidTime(local)) local = local.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(local, Zone);
    }

    public static DateOnly LocalDate(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, Zone));

    private static DateOnly WeekStart(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    /// <summary>Slot times from <paramref name="fromUtc"/> (exclusive) to <paramref name="toUtc"/> (inclusive), in order.</summary>
    public static List<DateTime> Occurrences(BlogScheduleSettings s, DateTime fromUtc, DateTime toUtc)
    {
        var days = ParseDays(s.Days);
        var list = new List<DateTime>();
        if (days.Count == 0) return list;
        var anchorWeek = WeekStart(s.AnchorDate);
        for (var d = LocalDate(fromUtc); d <= LocalDate(toUtc).AddDays(1); d = d.AddDays(1))
        {
            if (!days.Contains(d.DayOfWeek)) continue;
            var on = s.Cadence switch
            {
                BlogCadences.Fortnightly => (WeekStart(d).DayNumber - anchorWeek.DayNumber) / 7 % 2 == 0,
                BlogCadences.Monthly => d.Day <= 7, // the first of each chosen weekday in the month
                _ => true,
            };
            if (!on) continue;
            var utc = ToUtc(d, s.TimeMinutes);
            if (utc > fromUtc && utc <= toUtc) list.Add(utc);
        }
        return list;
    }

    /// <summary>Why the settings can't be saved, or null.</summary>
    public static string? Validate(IReadOnlyList<DayOfWeek> days, string cadence, int minutes, int lead, int reminder, int cap,
        string imageMode)
    {
        if (days.Count == 0) return "Choose at least one day.";
        if (days.Count > MaxPerWeek) return $"Choose at most {MaxPerWeek} days a week.";
        if (!BlogCadences.All.Contains(cadence)) return "Choose weekly, fortnightly or monthly.";
        if (minutes is < 0 or >= 24 * 60) return "Choose a time of day.";
        if (lead is < 1 or > 21) return "Draft between 1 and 21 days before each post.";
        if (reminder < 0 || reminder >= lead) return "The reminder must come after the draft (fewer days before the post than the draft).";
        if (cap is < 1 or > 60) return "The monthly limit must be between 1 and 60 drafts.";
        if (!BlogImageModes.All.Contains(imageMode)) return "Choose AI images, the default image or no image.";
        return null;
    }

    public static List<string> Emails(string? text) =>
        (text ?? "").Split([',', ';', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(e => EmailShape().IsMatch(e)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailShape();

    // ---------- Similarity (D7) ----------

    private static readonly HashSet<string> Stop =
    [
        "a", "an", "and", "the", "of", "for", "to", "in", "on", "with", "your", "you", "how", "what", "why", "is", "are",
        "do", "does", "can", "from", "by", "at", "or", "it", "its", "this", "that", "our", "we", "md", "guide", "tips",
    ];

    public static HashSet<string> Words(string? text) =>
        WordSplit().Split((text ?? "").ToLowerInvariant()).Where(w => w.Length > 1 && !Stop.Contains(w))
            .Select(w => w.Length > 4 && w.EndsWith('s') ? w[..^1] : w).ToHashSet();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex WordSplit();

    /// <summary>The first existing title that looks like the same post, or null.</summary>
    public static string? SimilarTo(string title, string? keyword, IEnumerable<(string Title, string? Keyword)> existing)
    {
        var words = Words(title + " " + keyword);
        var key = (keyword ?? "").Trim().ToLowerInvariant();
        foreach (var (t, k) in existing)
        {
            if (key.Length > 0 && string.Equals(key, (k ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return t;
            var other = Words(t + " " + k);
            if (words.Count == 0 || other.Count == 0) continue;
            var shared = words.Intersect(other).Count();
            if ((double)shared / Math.Min(words.Count, other.Count) >= 0.75 && shared >= 2) return t;
        }
        return null;
    }

    /// <summary>Everything already written or planned, for the similarity check.</summary>
    public static async Task<List<(string Title, string? Keyword)>> ExistingAsync(BackOfficeDbContext db, Guid? exceptTopic,
        CancellationToken ct)
    {
        var list = new List<(string, string?)>();
        var items = await db.Set<StudioItem>().AsNoTracking()
            .Where(i => i.Channel == StudioChannels.SeoArticle && i.Status != StudioItemStatuses.Cancelled)
            .Select(i => new { i.PageTitle, i.Headline, i.TargetKeyword }).ToListAsync(ct);
        list.AddRange(items.Select(i => (i.PageTitle ?? i.Headline ?? "", i.TargetKeyword)).Where(x => x.Item1.Length > 0));
        var drafts = await db.Set<ContentDraft>().AsNoTracking().Where(d => d.Type == ContentTypes.Blog)
            .Select(d => new { d.Title, d.TargetKeyword }).ToListAsync(ct);
        list.AddRange(drafts.Select(d => (d.Title, d.TargetKeyword)));
        var topics = await db.Set<BlogTopic>().AsNoTracking()
            .Where(t => t.Id != exceptTopic && (t.Status == BlogTopicStatuses.Accepted || t.Status == BlogTopicStatuses.Used))
            .Select(t => new { t.Title, t.Keyword }).ToListAsync(ct);
        list.AddRange(topics.Select(t => (t.Title, t.Keyword)));
        var s = await db.Set<BlogScheduleSettings>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == BlogScheduleSettings.SingletonId, ct);
        foreach (var slug in (s?.WebsitePosts ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            list.Add(("On the website: " + slug, null));
        return list;
    }

    /// <summary>The settings row, created (not saved) when missing.</summary>
    public static async Task<BlogScheduleSettings> SettingsAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var s = await db.Set<BlogScheduleSettings>().FirstOrDefaultAsync(x => x.Id == BlogScheduleSettings.SingletonId, ct);
        if (s is not null) return s;
        s = new BlogScheduleSettings { AnchorDate = LocalDate(now), UpdatedUtc = now };
        db.Set<BlogScheduleSettings>().Add(s);
        return s;
    }

    /// <summary>Adds slot rows for the coming weeks and drops future empty ones the schedule no longer has.</summary>
    public static async Task SyncSlotsAsync(BackOfficeDbContext db, BlogScheduleSettings s, DateTime now, CancellationToken ct)
    {
        var until = now.AddDays(7 * HorizonWeeks);
        var wanted = s.Enabled ? Occurrences(s, now, until).ToHashSet() : [];
        var future = await db.Set<BlogSlot>().Where(x => x.SlotUtc > now).ToListAsync(ct);
        foreach (var slot in future.Where(x => !wanted.Contains(x.SlotUtc) && x.ItemId is null && x.TopicId is null && !x.Missed))
            db.Set<BlogSlot>().Remove(slot);
        var have = future.Select(x => x.SlotUtc).ToHashSet();
        foreach (var when in wanted.Where(w => !have.Contains(w)))
            db.Set<BlogSlot>().Add(new BlogSlot { SlotUtc = when, CreatedUtc = now, UpdatedUtc = now });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Drafts used this Sydney month.</summary>
    public static async Task<int> DraftsThisMonthAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(now, Zone);
        var start = ToUtc(new DateOnly(local.Year, local.Month, 1), 0);
        return await db.Set<BlogSlot>().CountAsync(x => x.DraftedUtc != null && x.DraftedUtc >= start, ct);
    }

    /// <summary>The slot holding this post, if it's a scheduled blog post.</summary>
    public static Task<BlogSlot?> SlotForItemAsync(BackOfficeDbContext db, Guid itemId, CancellationToken ct) =>
        db.Set<BlogSlot>().Where(x => x.ItemId == itemId && !x.Missed).FirstOrDefaultAsync(ct);

    /// <summary>The topic text added to the AI brief when a blog post is written (or written again).</summary>
    public static string Brief(BlogTopic topic, IEnumerable<string> avoid) =>
        "\n\nWrite one blog post for the Kavanii blog.\n" +
        $"Topic: {topic.Title}\n" +
        (topic.Keyword is { Length: > 0 } k ? $"Target keyword: {k}\n" : "") +
        (topic.Notes is { Length: > 0 } n ? $"Notes from the team: {n}\n" : "") +
        "Make it practical and useful for allied health practice owners and managers. Don't repeat these existing posts:\n" +
        string.Join("\n", avoid.Take(30).Select(a => "- " + a));

    public static async Task<string?> BriefForItemAsync(BackOfficeDbContext db, Guid itemId, CancellationToken ct)
    {
        var slot = await SlotForItemAsync(db, itemId, ct);
        if (slot?.TopicId is not { } topicId) return null;
        var topic = await db.Set<BlogTopic>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == topicId, ct);
        return topic is null ? null : Brief(topic, []);
    }
}

// ---------- The loop ----------

public sealed record BlogRunResult(int Drafted, int Reminded, int Missed, int Published, IReadOnlyList<string> Notes);

/// <summary>Runs with the 15-minute marketing loop: website list, slots, drafts, reminders, missed slots, publishing.</summary>
public static class BlogRunner
{
    public static async Task<BlogRunResult> RunAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var s = await db.Set<BlogScheduleSettings>().FirstOrDefaultAsync(x => x.Id == BlogScheduleSettings.SingletonId, ct);
        if (s is not { Enabled: true }) return new BlogRunResult(0, 0, 0, 0, []);
        var notes = new List<string>();
        await RefreshWebsitePostsAsync(sp, s, now, force: false, ct);
        await BlogRules.SyncSlotsAsync(db, s, now, ct);
        var published = await PublishDueAsync(sp, s, now, notes, ct);
        var missed = await RollMissedAsync(db, s, now, ct);
        var drafted = 0;
        if (!s.Paused)
        {
            var due = await db.Set<BlogSlot>()
                .Where(x => x.ItemId == null && !x.Skipped && !x.Missed && x.SlotUtc > now && x.SlotUtc <= now.AddDays(s.LeadDays) &&
                            x.Attempts < BlogRules.MaxAttempts)
                .OrderBy(x => x.SlotUtc).ToListAsync(ct);
            foreach (var slot in due)
            {
                var r = await DraftSlotAsync(sp, s, slot, BlogRules.Actor, now, ct);
                if (r is null) drafted++;
                else notes.Add(r);
            }
        }
        var reminded = await RemindAsync(sp, s, now, ct);
        return new BlogRunResult(drafted, reminded, missed, published, notes);
    }

    /// <summary>Reads the website's blog folder once a day (or now), for the "already written" check.</summary>
    public static async Task RefreshWebsitePostsAsync(IServiceProvider sp, BlogScheduleSettings s, DateTime now, bool force,
        CancellationToken ct)
    {
        if (!force && s.WebsitePostsCheckedUtc is { } at && now - at < TimeSpan.FromDays(1)) return;
        var website = WebsiteSettings.From(sp.GetRequiredService<IConfiguration>());
        if (!website.Configured) return;
        try
        {
            var names = await sp.GetRequiredService<WebsitePublisher>().ListFolderAsync(website, website.BlogPath, ct);
            var slugs = names.Where(n => n.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase))
                .Select(n => Path.GetFileNameWithoutExtension(n)).Take(1000);
            var text = string.Join('\n', slugs);
            s.WebsitePosts = text.Length > 20000 ? text[..20000] : text;
            s.WebsitePostsCheckedUtc = now;
            await sp.GetRequiredService<BackOfficeDbContext>().SaveChangesAsync(ct);
        }
        catch (WebsitePublishException) { /* tried again tomorrow; the settings screen's test shows the problem */ }
    }

    /// <summary>Why the schedule can't draft now (shown on the slot), or null.</summary>
    private static async Task<string?> BlockedAsync(IServiceProvider sp, BlogScheduleSettings s, CancellationToken ct)
    {
        if (s.ProgramId is not { } programId) return "The Blog campaign hasn't been set up. Save the schedule first.";
        var gate = await sp.GetRequiredService<ICampaignGate>().CheckAsync(programId, StudioChannels.SeoArticle, ct);
        if (!gate.Allowed) return "The Blog campaign isn't ready: " + gate.Reason;
        if (!sp.GetRequiredService<IAiClient>().IsConfigured) return "AI isn't connected, so posts can't be drafted.";
        return null;
    }

    /// <summary>Drafts one slot's post. Returns null on success, else why not (also kept on the slot).</summary>
    public static async Task<string?> DraftSlotAsync(IServiceProvider sp, BlogScheduleSettings s, BlogSlot slot, string by,
        DateTime now, CancellationToken ct)
    {
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        string? Fail(string reason)
        {
            slot.LastError = reason.Length > 500 ? reason[..500] : reason;
            slot.UpdatedUtc = now;
            return slot.LastError;
        }

        if (slot.ItemId is not null) return "This slot already has a post.";
        if (await BlockedAsync(sp, s, ct) is { } blocked)
        {
            var r = Fail(blocked);
            await db.SaveChangesAsync(ct);
            return r;
        }
        if (await BlogRules.DraftsThisMonthAsync(db, now, ct) >= s.MonthlyCap)
        {
            var r = Fail($"This month's limit of {s.MonthlyCap} drafts is reached. Raise it in the schedule settings, or wait for next month.");
            await db.SaveChangesAsync(ct);
            return r;
        }

        var topic = slot.TopicId is { } pinned
            ? await db.Set<BlogTopic>().FirstOrDefaultAsync(t => t.Id == pinned, ct)
            : null;
        if (topic is null)
        {
            var pinnedIds = await db.Set<BlogSlot>().Where(x => x.TopicId != null && x.Id != slot.Id).Select(x => x.TopicId!.Value).ToListAsync(ct);
            topic = await db.Set<BlogTopic>().Where(t => t.Status == BlogTopicStatuses.Accepted && !pinnedIds.Contains(t.Id))
                .OrderBy(t => t.Position).ThenBy(t => t.CreatedUtc).FirstOrDefaultAsync(ct);
        }
        if (topic is null)
        {
            var r = Fail("Needs a topic: accept or add one in Topics.");
            await db.SaveChangesAsync(ct);
            return r;
        }

        var program = await db.Set<MarketingProgram>().AsNoTracking().FirstAsync(p => p.Id == s.ProgramId, ct);
        var settings = await MarketingEndpoints.StudioSettingsAsync(db, ct);
        var avoid = (await BlogRules.ExistingAsync(db, topic.Id, ct)).Select(e => e.Title).ToList();
        var links = await InternalLinkRules.PickAsync(db, WebsiteSettings.From(sp.GetRequiredService<IConfiguration>()),
            $"{topic.Title} {topic.Keyword}", topic.Keyword, null, ct);
        slot.Attempts++;
        var (copy, failure) = await MarketingEndpoints.WriteCopyAsync(sp.GetRequiredService<IAiClient>(), program,
            StudioChannels.SeoArticle, settings, ct, BlogRules.Brief(topic, avoid), links);
        if (failure is not null)
        {
            var r = Fail("The AI couldn't write it: " + (failure.Error ?? "no answer") + (slot.Attempts < BlogRules.MaxAttempts ? " It tries again on the next run." : " Use Draft now to try again."));
            await db.SaveChangesAsync(ct);
            return r;
        }

        // The image: AI, else the default one. A failed AI image never stops the post.
        Guid? imageId = null;
        var imageSource = ImageSources.None;
        if (s.ImageMode == BlogImageModes.Ai)
        {
            var images = sp.GetRequiredService<IImageGenerator>();
            if (images.IsConfigured)
            {
                try
                {
                    imageId = (await MarketingEndpoints.StoreGeneratedAsync(db, images,
                        $"A clean, modern header image for a blog post titled \"{topic.Title}\", for allied health practice owners. No text, no logos, no people's faces.",
                        $"Header image for the post: {topic.Title}", by, now, ct)).Id;
                    imageSource = ImageSources.Ai;
                }
                catch (Exception ex) when (ex is ImageGenerationException or InvalidOperationException) { }
            }
        }
        if (imageId is null && s.ImageMode != BlogImageModes.None)
        {
            imageId = await MarketingEndpoints.DefaultImageIdAsync(db, by, now, ct);
            imageSource = ImageSources.Default;
        }

        var item = new StudioItem
        {
            ProgramId = program.Id, Channel = StudioChannels.SeoArticle, CopySource = CopySources.Ai, ImageSource = imageSource,
            ImageId = imageId, ScheduledUtc = slot.SlotUtc, Status = StudioItemStatuses.InReview,
            SubmittedById = Guid.Empty, SubmittedByName = by, SubmittedUtc = now,
            CreatedById = Guid.Empty, CreatedBy = by, CreatedUtc = now, UpdatedUtc = now,
        };
        MarketingEndpoints.ApplyCopy(item, copy!);
        if (string.IsNullOrWhiteSpace(item.TargetKeyword)) item.TargetKeyword = topic.Keyword;
        db.Set<StudioItem>().Add(item);
        MarketingEndpoints.AddStudioVersion(db, item, "generated", by, now);
        topic.Status = BlogTopicStatuses.Used;
        topic.UsedSlotId = slot.Id;
        topic.UpdatedUtc = now;
        slot.TopicId = topic.Id;
        slot.ItemId = item.Id;
        slot.DraftedUtc = now;
        slot.LastError = null;
        slot.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await sp.GetRequiredService<AuditLog>().WriteAsync(AuditActorTypes.System, null, by, StudioAuditActions.Studio,
            $"content {item.Id}", AuditStatus.Success, $"blog post drafted for {slot.SlotUtc:yyyy-MM-dd HH:mm} UTC: {topic.Title}");

        // The ranking check runs on its own when DataForSEO is connected. It's advice: a failure never stops the draft.
        try
        {
            var ranking = sp.GetRequiredService<RankingAnalyser>();
            if (ranking.CanCompare) await ranking.RunAsync(item, null, by, auto: true, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            sp.GetRequiredService<ILogger<RankingAnalyser>>().LogWarning(e, "The automatic ranking check for a blog draft failed.");
        }
        return null;
    }

    /// <summary>
    /// Approved posts whose slot has come go to the website: queued and published now. Waits (without failing) while
    /// the website isn't connected, publishing is stopped or in Advisory, or the campaign is paused.
    /// </summary>
    private static async Task<int> PublishDueAsync(IServiceProvider sp, BlogScheduleSettings s, DateTime now, List<string> notes,
        CancellationToken ct)
    {
        if (s.ProgramId is not { } programId) return 0;
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var due = await db.Set<StudioItem>()
            .Where(i => i.ProgramId == programId && i.Status == StudioItemStatuses.Approved && i.ScheduledUtc != null && i.ScheduledUtc <= now)
            .ToListAsync(ct);
        if (due.Count == 0) return 0;
        var website = WebsiteSettings.From(sp.GetRequiredService<IConfiguration>());
        if (!website.Configured) { notes.Add("The website isn't connected, so approved posts are waiting."); return 0; }
        if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is not null ||
            await Automation.ModeAsync(db, AutomationActivities.WebsitePublishing, ct) == AutomationModes.Advisory) return 0;
        var gate = await sp.GetRequiredService<ICampaignGate>().CheckAsync(programId, StudioChannels.SeoArticle, ct);
        if (!gate.Allowed) return 0;
        var program = await db.Set<MarketingProgram>().AsNoTracking().FirstAsync(p => p.Id == programId, ct);
        var publisher = sp.GetRequiredService<WebsitePublisher>();
        var audit = sp.GetRequiredService<AuditLog>();
        var published = 0;
        foreach (var item in due)
        {
            item.Status = StudioItemStatuses.Queued;
            item.QueuedUtc = now;
            item.QueuedBy = BlogRules.Actor;
            item.UpdatedUtc = now;
            try
            {
                var result = await WebsitePublishing.PublishStudioItemAsync(db, publisher, website, item, program, now, ct);
                published++;
                await audit.WriteAsync(AuditActorTypes.System, null, BlogRules.Actor, StudioAuditActions.Queue, $"content {item.Id}",
                    AuditStatus.Success, $"blog post published to website: {result.ChangeUrl}");
            }
            catch (WebsitePublishException ex)
            {
                await audit.WriteAsync(AuditActorTypes.System, null, BlogRules.Actor, StudioAuditActions.Queue, $"content {item.Id}",
                    AuditStatus.Failure, "blog post publish failed: " + ex.Message);
            }
            await db.SaveChangesAsync(ct);
        }
        return published;
    }

    /// <summary>A post not approved by its slot moves to the next free slot; the slot is marked missed.</summary>
    private static async Task<int> RollMissedAsync(BackOfficeDbContext db, BlogScheduleSettings s, DateTime now, CancellationToken ct)
    {
        var passed = await db.Set<BlogSlot>().Where(x => x.SlotUtc <= now && x.ItemId != null && !x.Missed).ToListAsync(ct);
        var missed = 0;
        foreach (var slot in passed)
        {
            var item = await db.Set<StudioItem>().FirstOrDefaultAsync(i => i.Id == slot.ItemId, ct);
            if (item is null || item.Status is not (StudioItemStatuses.Draft or StudioItemStatuses.InReview or StudioItemStatuses.Rejected))
                continue;
            var next = await db.Set<BlogSlot>()
                .Where(x => x.SlotUtc > now && x.ItemId == null && x.TopicId == null && !x.Skipped && !x.Missed)
                .OrderBy(x => x.SlotUtc).FirstOrDefaultAsync(ct);
            slot.Missed = true;
            slot.UpdatedUtc = now;
            if (next is not null)
            {
                next.ItemId = item.Id;
                next.TopicId = slot.TopicId;
                next.DraftedUtc = null; // the draft was counted on the first slot
                next.UpdatedUtc = now;
                slot.MovedToSlotId = next.Id;
                item.ScheduledUtc = next.SlotUtc;
            }
            else item.ScheduledUtc = null; // no free slot yet: someone schedules it by hand
            item.UpdatedUtc = now;
            missed++;
        }
        await db.SaveChangesAsync(ct);
        return missed;
    }

    /// <summary>One reminder per post still waiting for approval close to its slot.</summary>
    private static async Task<int> RemindAsync(IServiceProvider sp, BlogScheduleSettings s, DateTime now, CancellationToken ct)
    {
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var slots = await db.Set<BlogSlot>()
            .Where(x => x.ItemId != null && !x.Missed && x.ReminderSentUtc == null && x.SlotUtc > now && x.SlotUtc <= now.AddDays(s.ReminderDays))
            .ToListAsync(ct);
        if (slots.Count == 0) return 0;
        var to = await RecipientsAsync(db, s, ct);
        var email = sp.GetRequiredService<IEmailSender>();
        var sent = 0;
        foreach (var slot in slots)
        {
            var item = await db.Set<StudioItem>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == slot.ItemId, ct);
            if (item?.Status is not (StudioItemStatuses.InReview or StudioItemStatuses.Draft or StudioItemStatuses.Rejected)) continue;
            var when = TimeZoneInfo.ConvertTimeFromUtc(slot.SlotUtc, BlogRules.Zone);
            foreach (var address in to)
                await email.SendAsync(new OutboundEmail(address, null, $"Blog post waiting for approval: {item.PageTitle ?? item.Headline}",
                    $"The blog post \"{item.PageTitle ?? item.Headline}\" is scheduled for {when:dddd d MMMM 'at' h:mm tt} (Sydney time) " +
                    "and hasn't been approved yet.\n\nOpen it in Back Office → Growth → Campaigns & content → Blog schedule to " +
                    "review, edit or approve it. If it isn't approved by then, it moves to the next free slot.",
                    $"<blog-{slot.Id:N}@backoffice>", null), ct);
            slot.ReminderSentUtc = now;
            sent++;
        }
        await db.SaveChangesAsync(ct);
        return sent;
    }

    private static async Task<List<string>> RecipientsAsync(BackOfficeDbContext db, BlogScheduleSettings s, CancellationToken ct)
    {
        var list = BlogRules.Emails(s.ReminderEmails);
        if (list.Count > 0) return list;
        if (s.ProgramId is { } pid)
        {
            var ownerId = await db.Set<MarketingProgram>().Where(p => p.Id == pid).Select(p => p.OwnerId ?? p.CreatedById).FirstOrDefaultAsync(ct);
            var owner = await db.StaffUsers.Where(u => u.Id == ownerId && u.IsActive).Select(u => u.Email).FirstOrDefaultAsync(ct);
            if (owner is { Length: > 0 }) return [owner];
        }
        var alert = (await Automation.LoadAsync(db, ct)).AlertEmail;
        return alert is { Length: > 0 } ? [alert] : [];
    }

    // ---------- Command centre ----------

    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var list = new List<RecommendationCandidate>();
        var s = await db.Set<BlogScheduleSettings>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == BlogScheduleSettings.SingletonId, ct);
        if (s is not { Enabled: true }) return list;
        var slots = await db.Set<BlogSlot>().AsNoTracking()
            .Where(x => x.ItemId != null && x.SlotUtc > now.AddDays(-14)).OrderBy(x => x.SlotUtc).ToListAsync(ct);
        var itemIds = slots.Select(x => x.ItemId!.Value).ToList();
        var items = await db.Set<StudioItem>().AsNoTracking().Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        foreach (var slot in slots.Where(x => !x.Missed && x.SlotUtc > now))
        {
            if (!items.TryGetValue(slot.ItemId!.Value, out var item) || item.Status != StudioItemStatuses.InReview) continue;
            var when = TimeZoneInfo.ConvertTimeFromUtc(slot.SlotUtc, BlogRules.Zone);
            list.Add(new(RecommendationSources.BlogReview, $"blog-review:{item.Id}", "content",
                $"Approve the blog post “{item.PageTitle ?? item.Headline}” (publishes {when:ddd d MMM h:mm tt})",
                "It goes to the website at its slot once approved. If it isn't approved in time, it moves to the next free slot.",
                $"Drafted {slot.DraftedUtc:d MMM yyyy}.", RecommendationImpacts.Medium, "none", false, true,
                "#/marketing/blog", Urgency: Math.Clamp(10 - (int)(slot.SlotUtc - now).TotalDays * 2, 0, 15)));
        }
        foreach (var slot in slots.Where(x => x.Missed && x.SlotUtc > now.AddDays(-7)))
            list.Add(new(RecommendationSources.BlogMissed, $"blog-missed:{slot.Id}", "content",
                $"A blog slot was missed ({TimeZoneInfo.ConvertTimeFromUtc(slot.SlotUtc, BlogRules.Zone):ddd d MMM})",
                "Its post wasn't approved in time and moved to the next free slot. Approve it so the next one isn't missed too.",
                null, RecommendationImpacts.Medium, "none", false, true, "#/marketing/blog", Urgency: 5));
        var accepted = await db.Set<BlogTopic>().CountAsync(t => t.Status == BlogTopicStatuses.Accepted, ct);
        if (accepted < BlogRules.LowTopics)
            list.Add(new(RecommendationSources.BlogTopics, "blog-topics-low", "content",
                accepted == 0 ? "The blog has no topics left" : $"Blog topics are running low ({accepted} left)",
                "Posts can't be drafted without accepted topics. Add some, or ask for suggestions and accept the good ones.",
                null, RecommendationImpacts.Medium, "none", false, true, "#/marketing/blog", Urgency: accepted == 0 ? 8 : 4));
        return list;
    }
}

// ---------- Endpoints ----------

public sealed record BlogSettingsRequest(string[]? Days, string? Time, string? Cadence, int? LeadDays, int? ReminderDays,
    string? ImageMode, int? MonthlyCap, string? ReminderEmails, bool? Paused);

public sealed record BlogTopicRequest(string? Title, string? Keyword, string? Notes);

public sealed record BlogReorderRequest(Guid[]? Ids);

public sealed record BlogSlotTopicRequest(Guid? TopicId);

public static partial class MarketingEndpoints
{
    private static void MapBlogEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/blog", BlogOverview);
        manage.MapPut("/blog/settings", SaveBlogSettings);
        manage.MapPost("/blog/slots/{id:guid}/skip", (Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
            SkipBlogSlot(id, true, user, db, audit, clock, ct));
        manage.MapPost("/blog/slots/{id:guid}/unskip", (Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
            SkipBlogSlot(id, false, user, db, audit, clock, ct));
        manage.MapPut("/blog/slots/{id:guid}/topic", SetBlogSlotTopic);
        manage.MapPost("/blog/slots/{id:guid}/draft-now", DraftBlogSlotNow);
        view.MapGet("/blog/topics", BlogTopics);
        manage.MapPost("/blog/topics", AddBlogTopic);
        manage.MapPut("/blog/topics/{id:guid}", UpdateBlogTopic);
        manage.MapPost("/blog/topics/{id:guid}/accept", (Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
            DecideBlogTopic(id, true, user, db, audit, clock, ct));
        manage.MapPost("/blog/topics/{id:guid}/reject", (Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
            DecideBlogTopic(id, false, user, db, audit, clock, ct));
        manage.MapPost("/blog/topics/reorder", ReorderBlogTopics);
        manage.MapPost("/blog/topics/suggest", SuggestBlogTopics);
    }

    private const string BlogAudit = "marketing.blog";

    private static object SlotDto(BlogSlot x, StudioItem? item, BlogTopic? topic, DateTime now, int leadDays, DraftRankingCheck? ranking = null)
    {
        string state;
        if (x.Skipped) state = "skipped";
        else if (x.Missed) state = "missed";
        else if (item is null) state = x.LastError is not null && x.SlotUtc - now <= TimeSpan.FromDays(leadDays) ? "needs-attention" : "planned";
        else state = item.Status switch
        {
            StudioItemStatuses.Queued when item.PublishedUtc is not null => "published",
            StudioItemStatuses.Queued when item.PublishError is not null => "publish-failed",
            StudioItemStatuses.Queued => "publishing",
            StudioItemStatuses.Approved => x.SlotUtc <= now ? "waiting" : "approved",
            StudioItemStatuses.Cancelled => "cancelled",
            StudioItemStatuses.Rejected => "rejected",
            _ => "to-review",
        };
        return new
        {
            x.Id, x.SlotUtc, Local = TimeZoneInfo.ConvertTimeFromUtc(x.SlotUtc, BlogRules.Zone).ToString("yyyy-MM-ddTHH:mm"),
            State = state, x.Skipped, x.Missed, x.MovedToSlotId, x.Attempts, x.LastError, x.DraftedUtc, x.ReminderSentUtc,
            DraftsFrom = x.SlotUtc.AddDays(-leadDays),
            Topic = topic is null ? null : new { topic.Id, topic.Title, topic.Keyword },
            Item = item is null ? null : new
            {
                item.Id, item.Status, Title = item.PageTitle ?? item.Headline, item.PublishedUrl, item.PublishError,
                item.ApprovedByName, item.ScheduledUtc,
                Ranking = ranking is null ? null : new { ranking.Score, ranking.ComparisonUsed, Stale = ranking.ItemVersion != item.Version },
            },
        };
    }

    private static async Task<IResult> BlogOverview(ClaimsPrincipal user, BackOfficeDbContext db, IAiClient ai, IImageGenerator images,
        IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var s = await BlogRules.SettingsAsync(db, now, ct);
        if (s.Enabled) await BlogRules.SyncSlotsAsync(db, s, now, ct);
        var website = WebsiteSettings.From(config);
        var program = s.ProgramId is { } pid ? await db.Set<MarketingProgram>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == pid, ct) : null;
        var gate = ProgramCampaignGate.Evaluate(program, StudioChannels.SeoArticle);
        var mode = await Automation.ModeAsync(db, AutomationActivities.WebsitePublishing, ct);
        var stopped = await Automation.StoppedAsync(db, AutomationStops.Publishing, ct);
        var accepted = await db.Set<BlogTopic>().CountAsync(t => t.Status == BlogTopicStatuses.Accepted, ct);
        var checklist = new[]
        {
            new { Key = "schedule", Ok = s.Enabled, Label = "Schedule saved", Fix = s.Enabled ? null : "Choose the days and time below and save.", Link = (string?)null },
            new { Key = "website", Ok = website.Configured, Label = "Website connected (GitHub)", Fix = website.Configured ? null : "Add the website's GitHub token and repository, then test it.", Link = (string?)"#/settings" },
            new { Key = "campaign", Ok = gate.Allowed, Label = "Blog campaign approved and not paused", Fix = gate.Allowed ? null : program is null ? "Save the schedule to create the Blog campaign, then submit it for approval." : gate.Reason, Link = program is null ? null : (string?)$"#/marketing/programs/{program.Id}" },
            new { Key = "publishing", Ok = mode != AutomationModes.Advisory && stopped is null, Label = "Website publishing allowed", Fix = stopped ?? (mode == AutomationModes.Advisory ? "Website publishing is in Advisory mode, so approved posts wait. Set it to Approval or Autopilot." : null), Link = (string?)"#/marketing/automation" },
            new { Key = "ai", Ok = ai.IsConfigured, Label = "AI connected for drafts", Fix = ai.IsConfigured ? null : "Connect AI in Admin → Settings. Without it, nothing is drafted.", Link = (string?)"#/settings" },
            new { Key = "topics", Ok = accepted >= BlogRules.LowTopics, Label = "At least 2 accepted topics", Fix = accepted >= BlogRules.LowTopics ? null : "Add topics, or ask for suggestions and accept the good ones.", Link = (string?)null },
        };
        var slots = await db.Set<BlogSlot>().AsNoTracking()
            .Where(x => x.SlotUtc > now.AddDays(-28) && x.SlotUtc <= now.AddDays(7 * BlogRules.HorizonWeeks)).OrderBy(x => x.SlotUtc).ToListAsync(ct);
        var itemIds = slots.Where(x => x.ItemId != null).Select(x => x.ItemId!.Value).ToList();
        var items = await db.Set<StudioItem>().AsNoTracking().Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var rankings = await db.Set<DraftRankingCheck>().AsNoTracking().Where(r => itemIds.Contains(r.ItemId)).ToDictionaryAsync(r => r.ItemId, ct);
        var topicIds = slots.Where(x => x.TopicId != null).Select(x => x.TopicId!.Value).ToList();
        var topics = await db.Set<BlogTopic>().AsNoTracking().Where(t => topicIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        // Preview: the accepted topics in order fill the empty future slots that have no pinned topic.
        var queue = new Queue<BlogTopic>(await db.Set<BlogTopic>().AsNoTracking()
            .Where(t => t.Status == BlogTopicStatuses.Accepted && !topicIds.Contains(t.Id)).OrderBy(t => t.Position).ThenBy(t => t.CreatedUtc).ToListAsync(ct));
        var rows = slots.Select(x =>
        {
            var item = x.ItemId is { } iid ? items.GetValueOrDefault(iid) : null;
            var topic = x.TopicId is { } tid ? topics.GetValueOrDefault(tid) : null;
            var next = topic is null && item is null && !x.Skipped && !x.Missed && x.SlotUtc > now && queue.Count > 0 ? queue.Dequeue() : null;
            return new { slot = SlotDto(x, item, topic, now, s.LeadDays, item is null ? null : rankings.GetValueOrDefault(item.Id)), nextTopic = next is null ? null : new { next.Id, next.Title, next.Keyword } };
        }).ToList();
        return Results.Ok(new
        {
            settings = new
            {
                s.Enabled, s.Paused, s.ProgramId, Days = BlogRules.ParseDays(s.Days).Select(d => d.ToString()[..3].ToLowerInvariant()),
                Time = $"{s.TimeMinutes / 60:00}:{s.TimeMinutes % 60:00}", s.Cadence, s.LeadDays, s.ReminderDays, s.ImageMode,
                s.MonthlyCap, s.ReminderEmails, s.WebsitePostsCheckedUtc,
                WebsitePosts = (s.WebsitePosts ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length,
            },
            campaign = program is null ? null : new { program.Id, program.Name, program.Status, program.Paused, Ready = gate.Allowed, gate.Reason },
            checklist,
            draftsThisMonth = await BlogRules.DraftsThisMonthAsync(db, now, ct),
            acceptedTopics = accepted,
            imagesConfigured = images.IsConfigured,
            aiConfigured = ai.IsConfigured,
            canManage = CanManageArea(user, "content"),
            slots = rows,
        });
    }

    private static async Task<IResult> SaveBlogSettings(BlogSettingsRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Bad("Choose the days and time.");
        var now = Now(clock);
        var s = await BlogRules.SettingsAsync(db, now, ct);
        var days = BlogRules.ParseDays(string.Join(',', request.Days ?? []));
        var minutes = TimeOnly.TryParse(request.Time ?? "", out var t) ? t.Hour * 60 + t.Minute : -1;
        var cadence = (request.Cadence ?? s.Cadence).Trim().ToLowerInvariant();
        var lead = request.LeadDays ?? s.LeadDays;
        var reminder = request.ReminderDays ?? s.ReminderDays;
        var cap = request.MonthlyCap ?? s.MonthlyCap;
        var imageMode = (request.ImageMode ?? s.ImageMode).Trim().ToLowerInvariant();
        if (BlogRules.Validate(days, cadence, minutes, lead, reminder, cap, imageMode) is { } problem) return Bad(problem);
        var emails = Clean(request.ReminderEmails, 1000);
        if (emails is not null && BlogRules.Emails(emails).Count != emails.Split([',', ';', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Length)
            return Bad("Enter reminder email addresses separated by commas.");

        var changedPattern = s.Days != BlogRules.FormatDays(days) || s.Cadence != cadence || s.TimeMinutes != minutes;
        s.Days = BlogRules.FormatDays(days);
        s.TimeMinutes = minutes;
        if (s.Cadence != cadence || !s.Enabled) s.AnchorDate = BlogRules.LocalDate(now);
        s.Cadence = cadence;
        s.LeadDays = lead;
        s.ReminderDays = reminder;
        s.MonthlyCap = cap;
        s.ImageMode = imageMode;
        s.ReminderEmails = emails is null ? null : string.Join(", ", BlogRules.Emails(emails));
        if (request.Paused is { } paused) s.Paused = paused;
        s.Enabled = true;
        s.UpdatedBy = StaffName(user);
        s.UpdatedUtc = now;

        // The standing Blog campaign, created once (as a draft: it's submitted and approved like any campaign).
        if (s.ProgramId is null || !await db.Set<MarketingProgram>().AnyAsync(p => p.Id == s.ProgramId && p.Status != ProgramStatuses.Archived, ct))
        {
            var program = new MarketingProgram
            {
                Name = "Blog", Channels = StudioChannels.SeoArticle, Status = ProgramStatuses.Draft, ContentMode = ContentModes.AiFull,
                Objective = "Regular, useful blog posts that bring practice owners to kavanii.com.au from search and AI answers.",
                Audience = "Owners and managers of allied health practices in Australia.",
                Offer = "Kavanii practice management software", CallToAction = "Start a free trial",
                OwnerId = StaffId(user), CreatedById = StaffId(user), CreatedBy = StaffName(user), CreatedUtc = now, UpdatedUtc = now,
            };
            db.Set<MarketingProgram>().Add(program);
            s.ProgramId = program.Id;
        }
        await db.SaveChangesAsync(ct);
        if (changedPattern)
        {
            // Future empty slots that no longer fit are dropped; ones with a post or pinned topic stay as they are.
            await BlogRules.SyncSlotsAsync(db, s, now, ct);
        }
        await audit.WriteStaffAsync(user, BlogAudit, "blog schedule", AuditStatus.Success,
            $"{s.Cadence} {s.Days} {s.TimeMinutes / 60:00}:{s.TimeMinutes % 60:00}, lead {s.LeadDays}d, reminder {s.ReminderDays}d, cap {s.MonthlyCap}, image {s.ImageMode}{(s.Paused ? ", paused" : "")}");
        return Results.Ok(new { saved = true });
    }

    private static async Task<IResult> SkipBlogSlot(Guid id, bool skip, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var slot = await db.Set<BlogSlot>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (slot is null) return NotFound("slot");
        if (slot.SlotUtc <= now) return Problem(StatusCodes.Status409Conflict, "This slot has passed.");
        if (skip && slot.ItemId is not null)
            return Problem(StatusCodes.Status409Conflict, "This slot already has a post. Reject the post, or change its time, before skipping the slot.");
        slot.Skipped = skip;
        slot.SkippedBy = skip ? StaffName(user) : null;
        slot.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BlogAudit, $"blog slot {slot.SlotUtc:yyyy-MM-dd HH:mm}", AuditStatus.Success, skip ? "skipped" : "un-skipped");
        return Results.Ok(new { slot.Id, slot.Skipped });
    }

    private static async Task<IResult> SetBlogSlotTopic(Guid id, BlogSlotTopicRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var slot = await db.Set<BlogSlot>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (slot is null) return NotFound("slot");
        if (slot.ItemId is not null) return Problem(StatusCodes.Status409Conflict, "This slot's post is already drafted.");
        if (slot.SlotUtc <= now) return Problem(StatusCodes.Status409Conflict, "This slot has passed.");
        if (request?.TopicId is { } topicId)
        {
            var topic = await db.Set<BlogTopic>().FirstOrDefaultAsync(t => t.Id == topicId, ct);
            if (topic is not { Status: BlogTopicStatuses.Accepted }) return Bad("Choose an accepted topic.");
            if (await db.Set<BlogSlot>().AnyAsync(x => x.TopicId == topicId && x.Id != id, ct))
                return Problem(StatusCodes.Status409Conflict, "That topic is already pinned to another slot.");
        }
        slot.TopicId = request?.TopicId;
        slot.LastError = null;
        slot.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BlogAudit, $"blog slot {slot.SlotUtc:yyyy-MM-dd HH:mm}", AuditStatus.Success,
            slot.TopicId is null ? "topic unpinned" : $"topic pinned {slot.TopicId}");
        return Results.Ok(new { slot.Id, slot.TopicId });
    }

    private static async Task<IResult> DraftBlogSlotNow(Guid id, ClaimsPrincipal user, IServiceProvider sp, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var slot = await db.Set<BlogSlot>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (slot is null) return NotFound("slot");
        if (slot.SlotUtc <= now) return Problem(StatusCodes.Status409Conflict, "This slot has passed.");
        if (slot.Skipped) return Problem(StatusCodes.Status409Conflict, "This slot is skipped. Un-skip it first.");
        if (slot.ItemId is not null) return Problem(StatusCodes.Status409Conflict, "This slot already has a post.");
        var s = await BlogRules.SettingsAsync(db, now, ct);
        if (!s.Enabled) return Problem(StatusCodes.Status409Conflict, "Save the schedule first.");
        slot.Attempts = 0;
        var problem = await BlogRunner.DraftSlotAsync(sp, s, slot, StaffName(user), now, ct);
        await audit.WriteStaffAsync(user, BlogAudit, $"blog slot {slot.SlotUtc:yyyy-MM-dd HH:mm}",
            problem is null ? AuditStatus.Success : AuditStatus.Failure, problem ?? "drafted now");
        return problem is null ? Results.Ok(new { slot.Id, slot.ItemId }) : Problem(StatusCodes.Status409Conflict, problem);
    }

    private static async Task<IResult> BlogTopics(string? status, BackOfficeDbContext db, CancellationToken ct)
    {
        var st = BlogTopicStatuses.All.Contains(status) ? status! : BlogTopicStatuses.Accepted;
        var all = await db.Set<BlogTopic>().AsNoTracking().ToListAsync(ct);
        var pinned = await db.Set<BlogSlot>().AsNoTracking().Where(x => x.TopicId != null && x.ItemId == null)
            .Select(x => new { x.TopicId, x.SlotUtc }).ToListAsync(ct);
        return Results.Ok(new
        {
            status = st,
            counts = BlogTopicStatuses.All.ToDictionary(x => x, x => all.Count(t => t.Status == x)),
            items = all.Where(t => t.Status == st)
                .OrderBy(t => st == BlogTopicStatuses.Accepted ? t.Position : 0).ThenByDescending(t => t.UpdatedUtc)
                .Select(t => new
                {
                    t.Id, t.Title, t.Keyword, t.Notes, t.Source, t.Status, t.Position, t.SimilarTo, t.Why, t.CreatedBy,
                    t.DecidedBy, t.DecidedUtc, t.CreatedUtc,
                    PinnedTo = pinned.FirstOrDefault(p => p.TopicId == t.Id)?.SlotUtc,
                }),
        });
    }

    private static (string? Title, string? Keyword, string? Notes, string? Error) TopicFields(BlogTopicRequest? r)
    {
        var title = Clean(r?.Title, 201);
        if (title is null || title.Length < 5) return (null, null, null, "Give the topic a working title.");
        if (title.Length > 200) return (null, null, null, "Keep the title under 200 characters.");
        var keyword = Clean(r?.Keyword, 121)?.ToLowerInvariant();
        if (keyword is { Length: > 120 }) return (null, null, null, "Keep the keyword under 120 characters.");
        var notes = Clean(r?.Notes, 2001);
        if (notes is { Length: > 2000 }) return (null, null, null, "Keep the notes under 2,000 characters.");
        return (title, keyword, notes, null);
    }

    private static async Task<int> NextPositionAsync(BackOfficeDbContext db, CancellationToken ct) =>
        (await db.Set<BlogTopic>().Where(t => t.Status == BlogTopicStatuses.Accepted).MaxAsync(t => (int?)t.Position, ct) ?? 0) + 1;

    /// <summary>A topic a person adds is accepted straight away (they chose it).</summary>
    private static async Task<IResult> AddBlogTopic(BlogTopicRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var (title, keyword, notes, error) = TopicFields(request);
        if (error is not null) return Bad(error);
        var now = Now(clock);
        var topic = new BlogTopic
        {
            Title = title!, Keyword = keyword, Notes = notes, Source = BlogTopicSources.Staff, Status = BlogTopicStatuses.Accepted,
            Position = await NextPositionAsync(db, ct), SimilarTo = Cut(BlogRules.SimilarTo(title!, keyword, await BlogRules.ExistingAsync(db, null, ct)), 300),
            CreatedBy = StaffName(user), DecidedBy = StaffName(user), DecidedUtc = now, CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<BlogTopic>().Add(topic);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BlogAudit, $"blog topic {topic.Id}", AuditStatus.Success, "added: " + topic.Title);
        return Results.Ok(topic);
    }

    private static async Task<IResult> UpdateBlogTopic(Guid id, BlogTopicRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var topic = await db.Set<BlogTopic>().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (topic is null) return NotFound("topic");
        if (topic.Status == BlogTopicStatuses.Used) return Problem(StatusCodes.Status409Conflict, "This topic has been written. Edit the post instead.");
        var (title, keyword, notes, error) = TopicFields(request);
        if (error is not null) return Bad(error);
        topic.Title = title!;
        topic.Keyword = keyword;
        topic.Notes = notes;
        topic.SimilarTo = Cut(BlogRules.SimilarTo(title!, keyword, await BlogRules.ExistingAsync(db, topic.Id, ct)), 300);
        topic.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BlogAudit, $"blog topic {topic.Id}", AuditStatus.Success, "edited");
        return Results.Ok(topic);
    }

    private static async Task<IResult> DecideBlogTopic(Guid id, bool accept, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var topic = await db.Set<BlogTopic>().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (topic is null) return NotFound("topic");
        if (topic.Status == BlogTopicStatuses.Used) return Problem(StatusCodes.Status409Conflict, "This topic has already been written.");
        var now = Now(clock);
        if (accept && topic.Status != BlogTopicStatuses.Accepted) topic.Position = await NextPositionAsync(db, ct);
        topic.Status = accept ? BlogTopicStatuses.Accepted : BlogTopicStatuses.Rejected;
        topic.DecidedBy = StaffName(user);
        topic.DecidedUtc = now;
        topic.UpdatedUtc = now;
        if (!accept)
            foreach (var slot in await db.Set<BlogSlot>().Where(x => x.TopicId == id && x.ItemId == null).ToListAsync(ct))
                slot.TopicId = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BlogAudit, $"blog topic {topic.Id}", AuditStatus.Success, accept ? "accepted" : "rejected");
        return Results.Ok(topic);
    }

    private static async Task<IResult> ReorderBlogTopics(BlogReorderRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var ids = request?.Ids ?? [];
        if (ids.Length == 0 || ids.Distinct().Count() != ids.Length) return Bad("Send the accepted topics in their new order.");
        var topics = await db.Set<BlogTopic>().Where(t => t.Status == BlogTopicStatuses.Accepted).ToListAsync(ct);
        if (ids.Any(i => topics.All(t => t.Id != i))) return Bad("Only accepted topics can be reordered.");
        var position = 1;
        foreach (var topicId in ids) topics.First(t => t.Id == topicId).Position = position++;
        foreach (var t in topics.Where(t => !ids.Contains(t.Id)).OrderBy(t => t.Position)) t.Position = position++;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BlogAudit, "blog topics", AuditStatus.Success, "reordered");
        return Results.Ok(new { reordered = ids.Length });
    }

    /// <summary>
    /// AI topic ideas from approved SEO keyword ideas, tracked keywords and AI-visibility prompts. They wait as
    /// "suggested" until a person accepts them. Growth facts only: no customer data goes into the prompt.
    /// </summary>
    private static async Task<IResult> SuggestBlogTopics(ClaimsPrincipal user, IServiceProvider sp, BackOfficeDbContext db, IAiClient ai,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!ai.IsConfigured) return AiUnavailable(AiResult.Failed("AI isn't set up on this server, so it can't suggest topics. You can add topics yourself."));
        var now = Now(clock);
        var s = await BlogRules.SettingsAsync(db, now, ct);
        await BlogRunner.RefreshWebsitePostsAsync(sp, s, now, force: true, ct);
        var keywords = await db.Set<SeoKeywordSuggestion>().AsNoTracking().Where(k => k.Status == SeoSuggestionStatuses.Approved)
            .Select(k => k.Keyword).Take(40).ToListAsync(ct);
        keywords.AddRange(await db.Set<KeywordTrack>().AsNoTracking().Select(k => k.Keyword).Take(40).ToListAsync(ct));
        var prompts = await db.Set<VisibilityPrompt>().AsNoTracking().Where(p => p.Active).Select(p => p.Text).Take(20).ToListAsync(ct);
        var existing = await BlogRules.ExistingAsync(db, null, ct);
        var pending = await db.Set<BlogTopic>().AsNoTracking().Where(t => t.Status == BlogTopicStatuses.Suggested || t.Status == BlogTopicStatuses.Rejected)
            .Select(t => t.Title).ToListAsync(ct);
        var brand = await BrandRules.LoadAsync(db, ct);
        var system = "You suggest blog topics for Kavanii, practice management software for allied health practices in Australia. " +
                     CopyRules + "\n\n" + BrandRules.PromptFacts(brand ?? BrandRules.Default()) + "\n\n" +
                     "Answer with ONLY a JSON array of up to 8 objects with keys: title (a working title under 90 characters), " +
                     "keyword (the search phrase it targets, lower case), why (one sentence: who it helps and why now). " +
                     "Practical topics practice owners and managers search for. Don't repeat anything listed as existing or already suggested.";
        var userText = "Keywords we want to rank for:\n" + string.Join("\n", keywords.Distinct().Select(k => "- " + k)) +
                       "\n\nQuestions people ask AI assistants that we want to be the answer to:\n" + string.Join("\n", prompts.Select(p => "- " + p)) +
                       "\n\nExisting posts and topics (don't repeat):\n" + string.Join("\n", existing.Take(80).Select(e => "- " + e.Title)) +
                       "\n\nAlready suggested or rejected (don't repeat):\n" + string.Join("\n", pending.Take(40).Select(p => "- " + p));
        var result = await ai.CompleteAsync(new AiRequest(AiPurposes.MarketingStudio, system, [new AiMessage("user", userText)], MaxTokens: 1500), ct);
        if (!result.Ok) return AiUnavailable(result);
        var created = new List<BlogTopic>();
        var start = result.Text.IndexOf('[');
        var end = result.Text.LastIndexOf(']');
        if (start >= 0 && end > start)
        {
            try
            {
                using var doc = JsonDocument.Parse(result.Text[start..(end + 1)]);
                foreach (var el in doc.RootElement.EnumerateArray().Take(8))
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    string? Str(string k) => el.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    var (title, keyword, _, error) = TopicFields(new BlogTopicRequest(Str("title"), Str("keyword"), null));
                    if (error is not null || SeoProposalRules.Claim(title!) is not null) continue;
                    if (pending.Concat(created.Select(c => c.Title)).Any(p => string.Equals(p, title, StringComparison.OrdinalIgnoreCase))) continue;
                    var topic = new BlogTopic
                    {
                        Title = title!, Keyword = keyword, Source = BlogTopicSources.Ai, Status = BlogTopicStatuses.Suggested,
                        Why = Cut(Clean(Str("why"), 500), 500), SimilarTo = Cut(BlogRules.SimilarTo(title!, keyword, existing), 300),
                        CreatedBy = StaffName(user), CreatedUtc = now, UpdatedUtc = now,
                    };
                    db.Set<BlogTopic>().Add(topic);
                    created.Add(topic);
                }
            }
            catch (JsonException) { }
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BlogAudit, "blog topics", AuditStatus.Success, $"suggested {created.Count}");
        return Results.Ok(new
        {
            created = created.Count,
            message = created.Count == 0 ? "The AI didn't come up with new topics this time. Try again, or add your own." : null,
        });
    }
}
