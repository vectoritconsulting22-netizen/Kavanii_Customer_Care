using System.Security.Cryptography;
using System.Text;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.ContactCentre;

// Conversational AI sales calls: campaigns of leads the AI agent calls one at a time, locked until an admin signs off
// the compliance review, with numbers washed against the Do Not Call Register first. Built on the outbound AI gate
// (OutboundAi.cs), so everything that gate refuses stays refused here.

// ---------- Compliance sign-off ----------

/// <summary>
/// An admin's record that the AI sales call programme was reviewed against Australian law before any campaign dials:
/// who, when, in what role, and each item they confirmed. Only the latest sign-off that isn't revoked, covers every item
/// and matches the current script counts. Revoking it locks campaigns again straight away.
/// </summary>
public sealed class SalesCallSignOff
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SignedById { get; set; }
    public string SignedByName { get; set; } = "";

    /// <summary>The signer's role or title as they gave it (for example "Director" or "Compliance officer").</summary>
    public string SignerRole { get; set; } = "";

    /// <summary>Spam Act 2003: identifying the business, consent, and no unsolicited electronic messages after the call.</summary>
    public bool SpamAct { get; set; }

    /// <summary>Do Not Call Register Act 2006: registered numbers washed and not called without consent.</summary>
    public bool DoNotCallRegisterAct { get; set; }

    /// <summary>Telecommunications (Telemarketing and Research Calls) Industry Standard 2017: identification, opt-out, conduct.</summary>
    public bool TelemarketingStandard { get; set; }

    /// <summary>Calling hours in the person's time zone: 9am-8pm weekdays, 9am-5pm Saturday, no Sunday or national holidays.</summary>
    public bool CallingHours { get; set; }

    /// <summary>The recording notice is right for every state called (all-party consent states included).</summary>
    public bool RecordingNotice { get; set; }

    /// <summary>The AI's script was read: what it says, the questions it asks, and how it opts out and hands over.</summary>
    public bool ScriptReviewed { get; set; }

    /// <summary>The version of <see cref="SalesCallScript"/> that was reviewed; a changed script needs a new sign-off.</summary>
    public string ScriptVersion { get; set; } = "";

    public string? Notes { get; set; }
    public DateTime SignedUtc { get; set; }

    public DateTime? RevokedUtc { get; set; }
    public string? RevokedBy { get; set; }
    public string? RevokeReason { get; set; }
}

public sealed class SalesCallSignOffConfiguration : IEntityTypeConfiguration<SalesCallSignOff>
{
    public void Configure(EntityTypeBuilder<SalesCallSignOff> e)
    {
        e.ToTable("SalesCallSignOff");
        e.HasKey(x => x.Id);
        e.Property(x => x.SignedByName).HasMaxLength(200).IsRequired();
        e.Property(x => x.SignerRole).HasMaxLength(100).IsRequired();
        e.Property(x => x.ScriptVersion).HasMaxLength(20).IsRequired();
        e.Property(x => x.Notes).HasMaxLength(2000);
        e.Property(x => x.RevokedBy).HasMaxLength(200);
        e.Property(x => x.RevokeReason).HasMaxLength(500);
        e.HasIndex(x => x.SignedUtc);
    }
}

// ---------- Do Not Call Register washing ----------

/// <summary>
/// One number's result from the Do Not Call Register wash service. ACMA treats a wash as valid for 30 days, so after
/// <see cref="ExpiresUtc"/> the number must be washed again before it's called.
/// </summary>
public sealed class DncrWashResult
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The national number, digits only (0412345678).</summary>
    public string PhoneDigits { get; set; } = "";

    /// <summary>True when the number is on the Register. Listed numbers are never called by the AI.</summary>
    public bool Registered { get; set; }

    public DateTime WashedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }

    /// <summary>The wash service's reference for the request, when it gives one.</summary>
    public string? Reference { get; set; }

    public string WashedBy { get; set; } = "";
}

public sealed class DncrWashResultConfiguration : IEntityTypeConfiguration<DncrWashResult>
{
    public void Configure(EntityTypeBuilder<DncrWashResult> e)
    {
        e.ToTable("DncrWashResult");
        e.HasKey(x => x.Id);
        e.Property(x => x.PhoneDigits).HasMaxLength(15).IsRequired();
        e.Property(x => x.Reference).HasMaxLength(100);
        e.Property(x => x.WashedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.PhoneDigits).IsUnique();
        e.HasIndex(x => x.ExpiresUtc);
    }
}

// ---------- Campaigns ----------

public static class SalesCampaignStatuses
{
    public const string Draft = "draft";
    public const string Active = "active";
    public const string Paused = "paused";
    public const string Finished = "finished";
    public static readonly string[] All = [Draft, Active, Paused, Finished];
}

/// <summary>A list of leads for the AI to call: chosen by status (and owner), with its own retry rules.</summary>
public sealed class SalesCallCampaign
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>Lead statuses to include, comma separated (new,contacted,interested,follow-up).</summary>
    public string LeadStatuses { get; set; } = "";

    /// <summary>Only leads this person owns, when set.</summary>
    public Guid? OwnerId { get; set; }

    public string Status { get; set; } = SalesCampaignStatuses.Draft;

    /// <summary>How many times one lead may be called (1 to 3).</summary>
    public int MaxAttempts { get; set; } = 2;

    /// <summary>Hours between attempts to the same lead (at least 4).</summary>
    public int RetryHours { get; set; } = 24;

    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public DateTime? LastDialUtc { get; set; }
}

public sealed class SalesCallCampaignConfiguration : IEntityTypeConfiguration<SalesCallCampaign>
{
    public void Configure(EntityTypeBuilder<SalesCallCampaign> e)
    {
        e.ToTable("SalesCallCampaign");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(200).IsRequired();
        e.Property(x => x.LeadStatuses).HasMaxLength(300).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.Status);
    }
}

public static class SalesTargetStates
{
    /// <summary>Waiting for its next attempt.</summary>
    public const string Pending = "pending";

    /// <summary>A call is in progress.</summary>
    public const string Calling = "calling";

    /// <summary>Finished: the conversation reached an outcome.</summary>
    public const string Done = "done";

    /// <summary>Stopped by a rule that won't change by itself (Do Not Call, on the Register, no number).</summary>
    public const string Blocked = "blocked";

    /// <summary>Every attempt was used without reaching anyone.</summary>
    public const string Exhausted = "exhausted";

    public static readonly string[] All = [Pending, Calling, Done, Blocked, Exhausted];
}

public static class SalesCallOutcomes
{
    public const string DemoBooked = "demo-booked";
    public const string Interested = "interested";
    public const string NotInterested = "not-interested";
    public const string OptedOut = "opted-out";
    public const string HandedOff = "handed-off";
    public const string NoAnswer = "no-answer";
    public const string Ended = "ended";
    public static readonly string[] All = [DemoBooked, Interested, NotInterested, OptedOut, HandedOff, NoAnswer, Ended];

    /// <summary>Outcomes a person should follow up.</summary>
    public static readonly string[] FollowUp = [Interested, HandedOff];

    public static string Label(string? o) => o switch
    {
        DemoBooked => "Demo booked",
        Interested => "Interested, no demo yet",
        NotInterested => "Not interested",
        OptedOut => "Asked not to be called (Do Not Call recorded)",
        HandedOff => "Handed to a person",
        NoAnswer => "No answer",
        Ended => "Call ended early",
        _ => o ?? "",
    };
}

/// <summary>One lead in a campaign: its attempts, where it is, and how the conversation went.</summary>
public sealed class SalesCallTarget
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CampaignId { get; set; }
    public Guid LeadId { get; set; }

    public string State { get; set; } = SalesTargetStates.Pending;
    public int Attempts { get; set; }
    public DateTime? LastAttemptUtc { get; set; }
    public DateTime? NextAttemptUtc { get; set; }

    /// <summary>Why it can't be called right now (or ever, when blocked).</summary>
    public string? BlockedReason { get; set; }

    public Guid? LastCallId { get; set; }

    /// <summary>One of <see cref="SalesCallOutcomes"/>.</summary>
    public string? Outcome { get; set; }

    /// <summary>Where the conversation is: permission, q1, q2, q3, demo, confirm or end.</summary>
    public string? Step { get; set; }

    /// <summary>The answers to the qualifying questions (patient identifiers masked), one per line.</summary>
    public string? Answers { get; set; }

    /// <summary>The AI's after-call summary (also in the lead's history).</summary>
    public string? Summary { get; set; }

    public DateTime? SummarisedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class SalesCallTargetConfiguration : IEntityTypeConfiguration<SalesCallTarget>
{
    public void Configure(EntityTypeBuilder<SalesCallTarget> e)
    {
        e.ToTable("SalesCallTarget");
        e.HasKey(x => x.Id);
        e.Property(x => x.State).HasMaxLength(20).IsRequired();
        e.Property(x => x.BlockedReason).HasMaxLength(500);
        e.Property(x => x.Outcome).HasMaxLength(30);
        e.Property(x => x.Step).HasMaxLength(20);
        e.Property(x => x.Answers).HasMaxLength(3000);
        e.Property(x => x.Summary).HasMaxLength(2000);
        e.HasIndex(x => new { x.CampaignId, x.LeadId }).IsUnique();
        e.HasIndex(x => new { x.State, x.NextAttemptUtc });
        e.HasIndex(x => x.LastCallId);
        e.HasOne<SalesCallCampaign>().WithMany().HasForeignKey(x => x.CampaignId).OnDelete(DeleteBehavior.Cascade);
    }
}

// ---------- The script ----------

/// <summary>
/// What the AI says. The admin reviews this text when signing off; its <see cref="Version"/> is stored with the sign-off,
/// so changing a word here locks calling until someone signs off the new script.
/// </summary>
public static class SalesCallScript
{
    public const string Opening =
        "Hello, this is Kavanii's AI assistant. I'm an automated caller, not a person, calling on behalf of Kavanii, " +
        "the practice management software for allied health. I'm calling about your enquiry with us, to ask a few quick " +
        "questions and offer a demo. Is it okay to continue? You can say stop calling, or press 2, at any time and we won't " +
        "call again. Say a person, or press 0, to talk to our team.";

    public static readonly string[] Questions =
    [
        "Thanks. First, what kind of practice do you run, and how many practitioners work there?",
        "And what do you use today for bookings, notes and billing?",
        "What's the main thing you'd like to be easier in your practice?",
    ];

    public const string DemoOffer =
        "Thanks, that's helpful. Would you like a free thirty minute online demo with our team? If so, tell me a day and " +
        "time that suits, for example Tuesday at 2pm.";

    public const string DemoAgain = "Sorry, I didn't catch a day and time. Which day and time would suit you for the demo?";

    public const string OptOut = "Understood. I've recorded that we won't call you again. Sorry to have bothered you. Goodbye.";
    public const string Declined = "No problem at all. Thanks for your time. Goodbye.";
    public const string NoDemo = "No problem. Someone from our team may follow up by email. Thanks for your time. Goodbye.";
    public const string HandOff = "Of course. Putting you through to someone from our team now.";

    public const string NoPatientInfo =
        "I can't discuss patient information on this call, and please don't share any. Let's keep to your practice.";

    public const string NoBilling =
        "I can't make any account or billing changes on this call. Someone from our team can help with that.";

    public static string Booked(string when) =>
        $"Great, I've booked your demo for {when}. Our team will send the details. Thanks for your time. Goodbye.";

    /// <summary>Every line, for review and for the version hash.</summary>
    public static IReadOnlyList<(string Key, string Text)> Lines =>
    [
        ("opening", Opening), ("question-1", Questions[0]), ("question-2", Questions[1]), ("question-3", Questions[2]),
        ("demo-offer", DemoOffer), ("demo-again", DemoAgain), ("opt-out", OptOut), ("declined", Declined),
        ("no-demo", NoDemo), ("hand-off", HandOff), ("no-patient-info", NoPatientInfo), ("no-billing", NoBilling),
        ("booked", Booked("<day and time>")),
    ];

    public static string Version { get; } =
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", Lines.Select(l => l.Text)))))[..12].ToLowerInvariant();
}

// ---------- Rules ----------

/// <summary>The automation activity for AI sales calls (advisory by default: nothing dials until someone changes it).</summary>
public static class SalesCallActivity
{
    public const string Key = AutomationActivities.AiSalesCalls;
}

public static class SalesCallRules
{
    /// <summary>ACMA's validity for a wash result.</summary>
    public const int WashValidDays = 30;

    public const int MaxAttemptsCap = 3;
    public const int MinRetryHours = 4;

    /// <summary>A call stays "in progress" for the one-at-a-time rule for at most this long, in case Twilio never reports back.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromMinutes(30);

    /// <summary>The statuses a campaign may call (never closed, do-not-contact or customers).</summary>
    public static readonly string[] CallableStatuses =
    [
        Marketing.LeadStatuses.New, Marketing.LeadStatuses.Researching, Marketing.LeadStatuses.Contacted,
        Marketing.LeadStatuses.Interested, Marketing.LeadStatuses.FollowUp, Marketing.LeadStatuses.TrialExpired,
    ];

    /// <summary>The sign-off that counts, or null with the reason calling is locked.</summary>
    public static (SalesCallSignOff? SignOff, string? Locked) Active(SalesCallSignOff? latest)
    {
        if (latest is null) return (null, "Locked until an admin completes the compliance sign-off.");
        if (latest.RevokedUtc is not null)
            return (null, $"Locked: the compliance sign-off was revoked{(latest.RevokedBy is { } by ? $" by {by}" : "")}" +
                          $"{(latest.RevokeReason is { Length: > 0 } r ? $" ({r})" : "")}.");
        if (!(latest.SpamAct && latest.DoNotCallRegisterAct && latest.TelemarketingStandard && latest.CallingHours &&
              latest.RecordingNotice && latest.ScriptReviewed))
            return (null, "Locked: the compliance sign-off doesn't cover every item.");
        if (latest.ScriptVersion != SalesCallScript.Version)
            return (null, "Locked: the call script has changed since the sign-off. An admin must review and sign off again.");
        return (latest, null);
    }

    public static async Task<(SalesCallSignOff? SignOff, string? Locked)> SignOffAsync(BackOfficeDbContext db, CancellationToken ct) =>
        Active(await db.Set<SalesCallSignOff>().AsNoTracking().OrderByDescending(s => s.SignedUtc).FirstOrDefaultAsync(ct));

    /// <summary>
    /// Whether a number may be called as far as the Do Not Call Register goes. On the Register: never. With the wash
    /// service set up: only with a result under 30 days old. Without it: allowed here, because the outbound gate already
    /// requires recorded express consent for every AI call (which the Act accepts for registered numbers).
    /// </summary>
    public static string? WashBlock(DncrWashResult? wash, bool washConfigured, DateTime now)
    {
        if (wash is { Registered: true })
            return wash.ExpiresUtc > now ? "On the Do Not Call Register."
                : "On the Do Not Call Register at the last wash (over 30 days ago); wash again to check.";
        if (!washConfigured) return null;
        if (wash is null) return "Not washed against the Do Not Call Register yet.";
        if (wash.ExpiresUtc <= now) return "The Do Not Call Register wash is over 30 days old; wash again.";
        return null;
    }

    /// <summary>The person's time zone from the lead's state (else the outbound gate works it out from the number).</summary>
    public static string? ZoneForState(string? state) => (state ?? "").Trim().ToUpperInvariant() switch
    {
        "NSW" or "ACT" => "Australia/Sydney",
        "VIC" => "Australia/Melbourne",
        "TAS" => "Australia/Hobart",
        "QLD" => "Australia/Brisbane",
        "SA" => "Australia/Adelaide",
        "NT" => "Australia/Darwin",
        "WA" => "Australia/Perth",
        _ => null,
    };

    /// <summary>
    /// National public holidays (the days every state observes): New Year's Day, Australia Day, Good Friday, Easter Monday,
    /// Anzac Day, Christmas Day and Boxing Day. State holidays and substitute days come from ContactCentre:PublicHolidays.
    /// </summary>
    public static IEnumerable<DateOnly> NationalHolidays(int year)
    {
        var easter = EasterSunday(year);
        return
        [
            new DateOnly(year, 1, 1), new DateOnly(year, 1, 26), easter.AddDays(-2), easter.AddDays(1),
            new DateOnly(year, 4, 25), new DateOnly(year, 12, 25), new DateOnly(year, 12, 26),
        ];
    }

    /// <summary>Easter Sunday (anonymous Gregorian algorithm).</summary>
    public static DateOnly EasterSunday(int year)
    {
        int a = year % 19, b = year / 100, c = year % 100, d = b / 4, e = b % 4, f = (b + 8) / 25, g = (b - f + 1) / 3;
        int h = (19 * a + b - d - g + 15) % 30, i = c / 4, k = c % 4, l = (32 + 2 * e + 2 * i - h - k) % 7;
        int m = (a + 11 * h + 22 * l) / 451, month = (h + l - 7 * m + 114) / 31, day = (h + l - 7 * m + 114) % 31 + 1;
        return new DateOnly(year, month, day);
    }

    /// <summary>Configured holidays plus national ones for last year, this year and next.</summary>
    public static IReadOnlySet<DateOnly> Holidays(string? configured, DateTime now)
    {
        var set = OutboundAiGate.Holidays(configured).ToHashSet();
        for (var y = now.Year - 1; y <= now.Year + 1; y++) set.UnionWith(NationalHolidays(y));
        return set;
    }

    public static IReadOnlyList<string> Statuses(string? csv) =>
        (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => CallableStatuses.Contains(s)).Distinct().ToList();

    /// <summary>After an attempt that reached nobody: the next try, or exhausted.</summary>
    public static void AfterNoAnswer(SalesCallTarget t, SalesCallCampaign c, DateTime now)
    {
        if (t.Attempts >= Math.Clamp(c.MaxAttempts, 1, MaxAttemptsCap))
        {
            t.State = SalesTargetStates.Exhausted;
            t.NextAttemptUtc = null;
        }
        else
        {
            t.State = SalesTargetStates.Pending;
            t.NextAttemptUtc = now.AddHours(Math.Max(c.RetryHours, MinRetryHours));
        }
        t.Outcome = SalesCallOutcomes.NoAnswer;
        t.UpdatedUtc = now;
    }
}
