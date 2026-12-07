using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Notices;

/// <summary>
/// One billing notice trigger and how it is sent (decision D17: the Back Office owns notice rules, timing, templates and
/// triggers; Kavanii delivers them by bell, email and, for critical ones only, SMS).
/// </summary>
public sealed class NoticeRule
{
    /// <summary>One of <see cref="NoticeTriggers"/>. The primary key.</summary>
    public string Trigger { get; set; } = "";

    public bool Enabled { get; set; }

    /// <summary>info, warning or critical (<see cref="NoticeSeverities"/>).</summary>
    public string Severity { get; set; } = NoticeSeverities.Info;

    /// <summary>Comma-separated: bell, email, sms. SMS only when <see cref="Severity"/> is critical.</summary>
    public string Channels { get; set; } = "bell,email";

    /// <summary>How many days ahead, for the triggers that use it (grace ending, yearly renewal, card expiring).</summary>
    public int? Days { get; set; }

    /// <summary>The template version new notices use.</summary>
    public int TemplateVersion { get; set; } = 1;

    public string UpdatedBy { get; set; } = "";

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>A version of a trigger's wording. Never edited or deleted: a change makes a new version.</summary>
public sealed class NoticeTemplate
{
    public long Id { get; set; }

    public string Trigger { get; set; } = "";

    public int Version { get; set; }

    /// <summary>Up to 120 characters once filled in. May use placeholders.</summary>
    public string Title { get; set; } = "";

    /// <summary>Up to 1000 characters once filled in. May use placeholders.</summary>
    public string Message { get; set; } = "";

    /// <summary>A Kavanii path starting with /, for example /settings/subscription.</summary>
    public string Link { get; set; } = NoticeTriggers.DefaultLink;

    public string CreatedBy { get; set; } = "";

    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// One notice to one practice. <see cref="NoticeId"/> is deterministic (bo-&lt;trigger&gt;-&lt;account&gt;-&lt;period&gt;)
/// and unique, so a notice is never made twice. The words are filled in when it is made and kept as sent.
/// </summary>
public sealed class NoticeSend
{
    public long Id { get; set; }

    public string NoticeId { get; set; } = "";

    public Guid AccountId { get; set; }

    public Guid PracticeId { get; set; }

    public string Trigger { get; set; } = "";

    public string Period { get; set; } = "";

    public string Severity { get; set; } = NoticeSeverities.Info;

    /// <summary>Comma-separated channels asked for.</summary>
    public string Channels { get; set; } = "";

    public int TemplateVersion { get; set; }

    public string Title { get; set; } = "";

    public string Message { get; set; } = "";

    public string Link { get; set; } = NoticeTriggers.DefaultLink;

    /// <summary>
    /// The full web address for the direct email (an invoice's payment page, the app), or "portal" for a fresh Stripe
    /// customer portal link made when the email is sent. Null: the app address.
    /// </summary>
    public string? EmailLink { get; set; }

    /// <summary>kavanii (Kavanii's notices endpoint) or email (direct, only when the practice has no Kavanii owner to reach).</summary>
    public string? Route { get; set; }

    /// <summary>One of <see cref="NoticeSendStatuses"/>.</summary>
    public string Status { get; set; } = NoticeSendStatuses.Pending;

    public int Attempts { get; set; }

    public DateTime NextAttemptUtc { get; set; }

    public DateTime? LastAttemptUtc { get; set; }

    public DateTime? SentUtc { get; set; }

    public string? LastError { get; set; }

    /// <summary>What the notice is about, when it's one thing: a price move id or an invoice row id.</summary>
    public string? RelatedId { get; set; }

    /// <summary>The job, or the staff member who sent it by hand.</summary>
    public string CreatedBy { get; set; } = "";

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public List<NoticeDelivery> Deliveries { get; set; } = [];
}

/// <summary>One channel to one person, as Kavanii (or the direct email) reported it.</summary>
public sealed class NoticeDelivery
{
    public long Id { get; set; }

    public long SendId { get; set; }

    /// <summary>bell, email or sms.</summary>
    public string Channel { get; set; } = "";

    /// <summary>The Kavanii user it went to (null for a direct email).</summary>
    public string? UserId { get; set; }

    /// <summary>The email address, for a direct email.</summary>
    public string? Address { get; set; }

    /// <summary>sent, failed or skipped.</summary>
    public string Status { get; set; } = "";

    public string? Detail { get; set; }

    public int Attempts { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public static class NoticeSeverities
{
    public const string Info = "info";
    public const string Warning = "warning";
    public const string Critical = "critical";

    public static readonly string[] All = [Info, Warning, Critical];
}

public static class NoticeChannels
{
    public const string Bell = "bell";
    public const string Email = "email";
    public const string Sms = "sms";

    public static readonly string[] All = [Bell, Email, Sms];

    public static string[] Parse(string? text) =>
        (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToLowerInvariant()).Where(All.Contains).Distinct().OrderBy(c => Array.IndexOf(All, c)).ToArray();

    public static string Join(IEnumerable<string> channels) => string.Join(",", Parse(string.Join(",", channels)));
}

public static class NoticeSendStatuses
{
    public const string Pending = "pending";
    public const string Sent = "sent";
    public const string Retrying = "retrying";
    public const string Failed = "failed";
    public const string Held = "held";

    public static readonly string[] All = [Pending, Sent, Retrying, Failed, Held];

    /// <summary>Waiting to be tried, or tried again.</summary>
    public static readonly string[] Due = [Pending, Retrying];

    public static string Label(string status) => status switch
    {
        Pending => "Waiting to send",
        Sent => "Sent",
        Retrying => "Trying again",
        Failed => "Not sent",
        Held => "Held back",
        _ => status,
    };
}

public static class NoticeRoutes
{
    public const string Kavanii = "kavanii";
    public const string Email = "email";
}

public sealed class NoticeRuleConfiguration : IEntityTypeConfiguration<NoticeRule>
{
    public void Configure(EntityTypeBuilder<NoticeRule> e)
    {
        e.ToTable("NoticeRule");
        e.HasKey(x => x.Trigger);
        e.Property(x => x.Trigger).HasMaxLength(40);
        e.Property(x => x.Severity).HasMaxLength(10).IsRequired();
        e.Property(x => x.Channels).HasMaxLength(30).IsRequired();
        e.Property(x => x.UpdatedBy).HasMaxLength(200).IsRequired();
    }
}

public sealed class NoticeTemplateConfiguration : IEntityTypeConfiguration<NoticeTemplate>
{
    public void Configure(EntityTypeBuilder<NoticeTemplate> e)
    {
        e.ToTable("NoticeTemplate");
        e.HasKey(x => x.Id);
        e.Property(x => x.Trigger).HasMaxLength(40).IsRequired();
        e.HasIndex(x => new { x.Trigger, x.Version }).IsUnique();
        e.Property(x => x.Title).HasMaxLength(NoticeText.MaxTitle).IsRequired();
        e.Property(x => x.Message).HasMaxLength(NoticeText.MaxMessage).IsRequired();
        e.Property(x => x.Link).HasMaxLength(NoticeText.MaxLink).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
    }
}

public sealed class NoticeSendConfiguration : IEntityTypeConfiguration<NoticeSend>
{
    public void Configure(EntityTypeBuilder<NoticeSend> e)
    {
        e.ToTable("NoticeSend");
        e.HasKey(x => x.Id);
        e.Property(x => x.NoticeId).HasMaxLength(NoticeText.MaxNoticeId).IsRequired();
        e.HasIndex(x => x.NoticeId).IsUnique();
        e.Property(x => x.Trigger).HasMaxLength(40).IsRequired();
        e.Property(x => x.Period).HasMaxLength(40).IsRequired();
        e.Property(x => x.Severity).HasMaxLength(10).IsRequired();
        e.Property(x => x.Channels).HasMaxLength(30).IsRequired();
        e.Property(x => x.Title).HasMaxLength(NoticeText.MaxTitle).IsRequired();
        e.Property(x => x.Message).HasMaxLength(NoticeText.MaxMessage).IsRequired();
        e.Property(x => x.Link).HasMaxLength(NoticeText.MaxLink).IsRequired();
        e.Property(x => x.EmailLink).HasMaxLength(1000);
        e.Property(x => x.Route).HasMaxLength(10);
        e.Property(x => x.Status).HasMaxLength(10).IsRequired();
        e.Property(x => x.LastError).HasMaxLength(500);
        e.Property(x => x.RelatedId).HasMaxLength(64);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.Status, x.NextAttemptUtc });
        e.HasIndex(x => new { x.AccountId, x.CreatedUtc });
        e.HasIndex(x => new { x.Trigger, x.CreatedUtc });
        e.HasIndex(x => x.RelatedId);
        e.HasMany(x => x.Deliveries).WithOne().HasForeignKey(d => d.SendId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class NoticeDeliveryConfiguration : IEntityTypeConfiguration<NoticeDelivery>
{
    public void Configure(EntityTypeBuilder<NoticeDelivery> e)
    {
        e.ToTable("NoticeDelivery");
        e.HasKey(x => x.Id);
        e.Property(x => x.Channel).HasMaxLength(10).IsRequired();
        e.Property(x => x.UserId).HasMaxLength(64);
        e.Property(x => x.Address).HasMaxLength(254);
        e.Property(x => x.Status).HasMaxLength(10).IsRequired();
        e.Property(x => x.Detail).HasMaxLength(300);
        e.HasIndex(x => new { x.SendId, x.Channel });
    }
}
