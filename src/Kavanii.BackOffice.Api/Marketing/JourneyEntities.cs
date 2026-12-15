using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// A journey: a graph of steps (email, SMS, staff task, waits and if/else branches) that people walk through after a
/// trigger. Journeys sit alongside the linear nurture sequences and never change them.
/// </summary>
public sealed class Journey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>One of <see cref="SequenceStatuses"/> (draft, active, paused).</summary>
    public string Status { get; set; } = SequenceStatuses.Draft;

    /// <summary>One of <see cref="JourneyTriggers"/>.</summary>
    public string TriggerKind { get; set; } = JourneyTriggers.TrialState;

    /// <summary>The tag, lead status or trial state (Trials.TrialStates) that enrols people.</summary>
    public string TriggerValue { get; set; } = "";

    public Guid? CampaignId { get; set; }
    public string? CampaignName { get; set; }

    /// <summary>People leave when they become a paying customer (unsubscribing and losing consent always end it).</summary>
    public bool ExitOnCustomer { get; set; } = true;

    /// <summary>The key of the first step.</summary>
    public string StartKey { get; set; } = "";

    /// <summary>1 for a new journey, +1 each "copy to new version".</summary>
    public int Version { get; set; } = 1;

    public Guid? CopiedFromId { get; set; }

    /// <summary>The starter template this journey came from, if any.</summary>
    public string? TemplateKey { get; set; }

    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class JourneyTriggers
{
    public const string Tag = "tag";
    public const string LeadStatus = "lead-status";
    public const string TrialState = "trial-state";
    public static readonly string[] All = [Tag, LeadStatus, TrialState];
}

public static class JourneyStepKinds
{
    public const string Email = "email";
    public const string Sms = "sms";
    public const string Task = "task";
    public const string Wait = "wait";
    public const string WaitUntil = "wait-until";
    public const string Branch = "branch";
    public const string End = "end";
    public static readonly string[] All = [Email, Sms, Task, Wait, WaitUntil, Branch, End];
}

public static class JourneyConditions
{
    /// <summary>Clicked a link in an earlier email step (<see cref="JourneyStep.RefKey"/>).</summary>
    public const string Clicked = "clicked";

    /// <summary>Opened an earlier email step. Opens are a tracking pixel, so mail apps that preload images can over-count.</summary>
    public const string Opened = "opened";

    public const string LeadStatus = "lead-status";

    /// <summary>Onboarding progress from the Kavanii sync is at least this percent.</summary>
    public const string OnboardingAtLeast = "onboarding-at-least";

    /// <summary>Last active in Kavanii within this many days (from the sync).</summary>
    public const string ActiveWithinDays = "active-within-days";

    public const string HasTag = "has-tag";
    public static readonly string[] All = [Clicked, Opened, LeadStatus, OnboardingAtLeast, ActiveWithinDays, HasTag];
}

/// <summary>
/// One step. Steps point at each other by <see cref="Key"/>: <see cref="NextKey"/> for send, task and wait steps;
/// <see cref="YesKey"/> and <see cref="NoKey"/> for a branch (and for wait-until: condition met, timed out).
/// </summary>
public sealed class JourneyStep
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid JourneyId { get; set; }

    /// <summary>Short id unique in the journey ("welcome", "check-progress").</summary>
    public string Key { get; set; } = "";

    /// <summary>One of <see cref="JourneyStepKinds"/>.</summary>
    public string Kind { get; set; } = JourneyStepKinds.End;

    public string? Label { get; set; }
    public Guid? ContentDraftId { get; set; }

    /// <summary>Wait steps: hours to wait (days are stored as 24 hours each).</summary>
    public int WaitHours { get; set; }

    /// <summary>Wait-until: hours before it gives up and takes the "no" path.</summary>
    public int TimeoutHours { get; set; }

    /// <summary>One of <see cref="JourneyConditions"/> (branch and wait-until).</summary>
    public string? ConditionKind { get; set; }

    /// <summary>The status, tag, percent or days the condition tests.</summary>
    public string? ConditionValue { get; set; }

    /// <summary>For clicked and opened: the key of the email step.</summary>
    public string? RefKey { get; set; }

    /// <summary>Task steps: the task's title ("{practice}" is replaced).</summary>
    public string? TaskTitle { get; set; }

    public string? NextKey { get; set; }
    public string? YesKey { get; set; }
    public string? NoKey { get; set; }
}

/// <summary>One person in a journey. Nobody is enrolled in the same journey twice.</summary>
public sealed class JourneyEnrolment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid JourneyId { get; set; }
    public Guid SubscriberId { get; set; }

    /// <summary>The step they are on (a step key).</summary>
    public string CurrentKey { get; set; } = "";

    public DateTime StepEnteredUtc { get; set; }
    public DateTime NextRunUtc { get; set; }

    /// <summary>One of <see cref="EnrolmentStatuses"/> (active, completed, stopped).</summary>
    public string Status { get; set; } = EnrolmentStatuses.Active;

    public string? ExitReason { get; set; }

    /// <summary>Why the person is held on this step right now (emergency stop, SMS hours, content not approved).</summary>
    public string? Note { get; set; }

    /// <summary>How many steps have been logged so far (the order of this person's path).</summary>
    public int Logged { get; set; }

    public DateTime EnrolledUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>One step a person passed, with what happened. The path through the journey is these, in time order.</summary>
public sealed class JourneyEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EnrolmentId { get; set; }
    public Guid JourneyId { get; set; }
    public int Seq { get; set; }
    public string StepKey { get; set; } = "";
    public string Outcome { get; set; } = "";
    public DateTime AtUtc { get; set; }
}

public sealed class JourneyConfiguration : IEntityTypeConfiguration<Journey>
{
    public void Configure(EntityTypeBuilder<Journey> e)
    {
        e.ToTable("MarketingJourney");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(200).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.TriggerKind).HasMaxLength(20).IsRequired();
        e.Property(x => x.TriggerValue).HasMaxLength(60).IsRequired();
        e.Property(x => x.CampaignName).HasMaxLength(200);
        e.Property(x => x.StartKey).HasMaxLength(40).IsRequired();
        e.Property(x => x.TemplateKey).HasMaxLength(40);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.Status);
    }
}

public sealed class JourneyStepConfiguration : IEntityTypeConfiguration<JourneyStep>
{
    public void Configure(EntityTypeBuilder<JourneyStep> e)
    {
        e.ToTable("MarketingJourneyStep");
        e.HasKey(x => x.Id);
        e.Property(x => x.Key).HasMaxLength(40).IsRequired();
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.Label).HasMaxLength(200);
        e.Property(x => x.ConditionKind).HasMaxLength(30);
        e.Property(x => x.ConditionValue).HasMaxLength(60);
        e.Property(x => x.RefKey).HasMaxLength(40);
        e.Property(x => x.TaskTitle).HasMaxLength(300);
        e.Property(x => x.NextKey).HasMaxLength(40);
        e.Property(x => x.YesKey).HasMaxLength(40);
        e.Property(x => x.NoKey).HasMaxLength(40);
        e.HasIndex(x => new { x.JourneyId, x.Key }).IsUnique();
    }
}

public sealed class JourneyEnrolmentConfiguration : IEntityTypeConfiguration<JourneyEnrolment>
{
    public void Configure(EntityTypeBuilder<JourneyEnrolment> e)
    {
        e.ToTable("MarketingJourneyEnrolment");
        e.HasKey(x => x.Id);
        e.Property(x => x.CurrentKey).HasMaxLength(40).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.ExitReason).HasMaxLength(200);
        e.Property(x => x.Note).HasMaxLength(300);
        e.HasIndex(x => new { x.JourneyId, x.SubscriberId }).IsUnique();
        e.HasIndex(x => new { x.Status, x.NextRunUtc });
    }
}

public sealed class JourneyEventConfiguration : IEntityTypeConfiguration<JourneyEvent>
{
    public void Configure(EntityTypeBuilder<JourneyEvent> e)
    {
        e.ToTable("MarketingJourneyEvent");
        e.HasKey(x => x.Id);
        e.Property(x => x.StepKey).HasMaxLength(40).IsRequired();
        e.Property(x => x.Outcome).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.EnrolmentId, x.Seq });
        e.HasIndex(x => new { x.JourneyId, x.StepKey });
    }
}
