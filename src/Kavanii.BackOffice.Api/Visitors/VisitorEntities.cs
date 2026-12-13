using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Visitors;

/// <summary>
/// A browser that chose "remember me" on Kavanii's website (the chat's privacy panel). Only made after that opt-in;
/// without it a visit is counted for its tab only and never linked to another. No fingerprinting: the key is a random
/// value the browser keeps in localStorage and forgets when the visitor withdraws. Deleted 13 months after the last visit.
/// </summary>
public sealed class WebVisitor
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The browser's random key (16 to 40 letters, digits, - or _).</summary>
    public string Key { get; set; } = "";

    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }

    /// <summary>Sessions seen for this visitor (the first counts as 1).</summary>
    public int Visits { get; set; }

    /// <summary>When they chose "remember me".</summary>
    public DateTime ConsentUtc { get; set; }

    /// <summary>Set when they became a lead in a chat.</summary>
    public Guid? LeadId { get; set; }
}

/// <summary>
/// One visit to Kavanii's website (a browser tab, ending after 30 minutes without activity): where it came from, roughly
/// where and on what, and what it did. Never the IP address, the raw user agent, or query strings other than UTM tags.
/// </summary>
public sealed class WebSession
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The tab's random key (16 to 40 letters, digits, - or _).</summary>
    public string Key { get; set; } = "";

    public Guid? VisitorId { get; set; }

    public DateTime StartedUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }

    /// <summary>The first page's path (no query string).</summary>
    public string? LandingPath { get; set; }

    /// <summary>The referring site's host (never the full address); null for direct visits and internal links.</summary>
    public string? ReferrerHost { get; set; }

    /// <summary>One of the lead attribution channels (organic, paid, email, social, referral, direct).</summary>
    public string Channel { get; set; } = "direct";

    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }
    public string? UtmTerm { get; set; }
    public string? UtmContent { get; set; }

    /// <summary>Google Ads click id from the landing page (gclid), for reporting trials and paying practices back to Google Ads.</summary>
    public string? Gclid { get; set; }

    /// <summary>Meta click id from the landing page (fbclid), for the Meta Conversions API.</summary>
    public string? Fbclid { get; set; }

    /// <summary>When the ad click landed (the first page view carrying a click id).</summary>
    public DateTime? ClickAtUtc { get; set; }

    /// <summary>ISO country code (AU), from the hosting edge's location headers.</summary>
    public string? Country { get; set; }

    /// <summary>State or region code (NSW).</summary>
    public string? Region { get; set; }

    public string? City { get; set; }

    /// <summary>
    /// Who runs the network the visit came from (the internet provider, or an organisation with its own network), looked
    /// up from the IP address in memory. The IP address itself is never stored.
    /// </summary>
    public string? Network { get; set; }

    /// <summary>The browser's time zone (Australia/Sydney).</summary>
    public string? TimeZone { get; set; }

    /// <summary>desktop, mobile or tablet.</summary>
    public string Device { get; set; } = "desktop";

    public string? Os { get; set; }
    public string? Browser { get; set; }

    public int PageViews { get; set; }

    /// <summary>Seconds the page was open and in view (heartbeats), capped at an hour.</summary>
    public int EngagedSeconds { get; set; }

    public int PricingViews { get; set; }
    public int FeatureViews { get; set; }

    /// <summary>A remembered visitor's second or later visit.</summary>
    public bool Returning { get; set; }

    /// <summary>Looked like a bot after it started (too many pages too fast). Left out of every total.</summary>
    public bool IsBot { get; set; }

    /// <summary>The latest website chat started in this visit.</summary>
    public Guid? ChatId { get; set; }

    /// <summary>The lead this visit became (or was linked to) through its chat.</summary>
    public Guid? LeadId { get; set; }

    public bool ChatOpened { get; set; }
    public bool BookingClicked { get; set; }

    /// <summary>The practice type the chat learned, copied here so the dashboard can filter by it.</summary>
    public string? PracticeType { get; set; }
}

/// <summary>One thing a visit did: a page view or a chat step. Raw events are kept 90 days; totals outlive them.</summary>
public sealed class WebEvent
{
    public long Id { get; set; }
    public Guid SessionId { get; set; }
    public DateTime AtUtc { get; set; }

    /// <summary>One of <see cref="WebEventKinds"/>.</summary>
    public string Kind { get; set; } = WebEventKinds.PageView;

    public string? Path { get; set; }
    public string? Title { get; set; }

    /// <summary>The page group (pricing, features, trial) from <c>Web:PageGroups</c>.</summary>
    public string? Group { get; set; }
}

public static class WebEventKinds
{
    public const string PageView = "page_view";
    public const string Engaged = "engaged";
    public const string ChatOpen = "chat_open";
    public const string ChatStart = "chat_start";
    public const string ChatEnd = "chat_end";
    public const string BookingClick = "booking_click";

    /// <summary>The kinds kept as rows (heartbeats only add to the session's engaged time).</summary>
    public static readonly string[] Stored = [PageView, ChatOpen, ChatStart, ChatEnd, BookingClick];

    public static readonly string[] All = [PageView, Engaged, ChatOpen, ChatStart, ChatEnd, BookingClick];
}

/// <summary>
/// Daily totals by one dimension (channel, region, device...), rebuilt nightly from the sessions. Counts only, no person,
/// so they are kept after the sessions are deleted and give the long-term trend.
/// </summary>
public sealed class WebDailyStat
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The Sydney calendar day.</summary>
    public DateOnly Date { get; set; }

    /// <summary>One of <see cref="WebStatDimensions"/>.</summary>
    public string Dimension { get; set; } = WebStatDimensions.All;

    /// <summary>The value of the dimension ("organic", "NSW"...); empty for the all-sessions row.</summary>
    public string Key { get; set; } = "";

    public int Sessions { get; set; }
    public int Visitors { get; set; }
    public int PageViews { get; set; }
    public int EngagedSeconds { get; set; }
    public int PricingSessions { get; set; }
    public int Chats { get; set; }
    public int Leads { get; set; }
    public int BookingClicks { get; set; }
}

public static class WebStatDimensions
{
    public const string All = "all";
    public const string Channel = "channel";
    public const string Source = "source";
    public const string Campaign = "campaign";
    public const string Region = "region";
    public const string Device = "device";
    public const string Landing = "landing";
    public const string PracticeType = "practice-type";
    public static readonly string[] Each = [Channel, Source, Campaign, Region, Device, Landing, PracticeType];
}

internal sealed class WebVisitorConfiguration : IEntityTypeConfiguration<WebVisitor>
{
    public void Configure(EntityTypeBuilder<WebVisitor> e)
    {
        e.ToTable("WebVisitor");
        e.HasKey(x => x.Id);
        e.Property(x => x.Key).HasMaxLength(40).IsRequired();
        e.HasIndex(x => x.Key).IsUnique();
        e.HasIndex(x => x.LastSeenUtc);
        e.HasIndex(x => x.LeadId);
    }
}

internal sealed class WebSessionConfiguration : IEntityTypeConfiguration<WebSession>
{
    public void Configure(EntityTypeBuilder<WebSession> e)
    {
        e.ToTable("WebSession");
        e.HasKey(x => x.Id);
        e.Property(x => x.Key).HasMaxLength(40).IsRequired();
        e.HasIndex(x => x.Key).IsUnique();
        e.Property(x => x.LandingPath).HasMaxLength(300);
        e.Property(x => x.ReferrerHost).HasMaxLength(200);
        e.Property(x => x.Channel).HasMaxLength(20).IsRequired();
        e.Property(x => x.UtmSource).HasMaxLength(100);
        e.Property(x => x.UtmMedium).HasMaxLength(100);
        e.Property(x => x.UtmCampaign).HasMaxLength(200);
        e.Property(x => x.UtmTerm).HasMaxLength(200);
        e.Property(x => x.UtmContent).HasMaxLength(200);
        e.Property(x => x.Gclid).HasMaxLength(200);
        e.Property(x => x.Fbclid).HasMaxLength(300);
        e.Property(x => x.Country).HasMaxLength(2);
        e.Property(x => x.Region).HasMaxLength(10);
        e.Property(x => x.City).HasMaxLength(100);
        e.Property(x => x.Network).HasMaxLength(120);
        e.Property(x => x.TimeZone).HasMaxLength(50);
        e.Property(x => x.Device).HasMaxLength(10).IsRequired();
        e.Property(x => x.Os).HasMaxLength(20);
        e.Property(x => x.Browser).HasMaxLength(20);
        e.Property(x => x.PracticeType).HasMaxLength(40);
        e.HasIndex(x => x.StartedUtc);
        e.HasIndex(x => x.LastSeenUtc);
        e.HasIndex(x => x.VisitorId);
        e.HasIndex(x => x.ChatId);
        e.HasIndex(x => x.LeadId);
    }
}

internal sealed class WebEventConfiguration : IEntityTypeConfiguration<WebEvent>
{
    public void Configure(EntityTypeBuilder<WebEvent> e)
    {
        e.ToTable("WebEvent");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.Path).HasMaxLength(300);
        e.Property(x => x.Title).HasMaxLength(200);
        e.Property(x => x.Group).HasMaxLength(20);
        e.HasIndex(x => new { x.SessionId, x.AtUtc });
        e.HasIndex(x => x.AtUtc);
        e.HasOne<WebSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class WebDailyStatConfiguration : IEntityTypeConfiguration<WebDailyStat>
{
    public void Configure(EntityTypeBuilder<WebDailyStat> e)
    {
        e.ToTable("WebDailyStat");
        e.HasKey(x => x.Id);
        e.Property(x => x.Dimension).HasMaxLength(20).IsRequired();
        e.Property(x => x.Key).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.Date, x.Dimension, x.Key }).IsUnique();
    }
}
