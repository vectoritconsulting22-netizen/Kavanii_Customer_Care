using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Support;

// Tables for the phase 2 service desk: categories, SLA targets, assignment rules, the team (skills, leave, limits),
// assignment decisions, related tickets and development work items. Picked up by ApplyConfigurationsFromAssembly.

/// <summary>A desk category (Messaging, Billing, ...). Admins keep the list; the triage reads its keywords.</summary>
public sealed class SupportCategory
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Lower case, never changes once made (tickets store it).</summary>
    public string Key { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>Words that suggest this category, comma separated, lower case (for the triage suggestion).</summary>
    public string? Keywords { get; set; }

    public int Order { get; set; }

    public bool IsActive { get; set; } = true;
}

/// <summary>Response and resolution targets for a severity, optionally for one plan.</summary>
public sealed class SlaPolicy
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Severity { get; set; } = TicketSeverities.S3;

    /// <summary>A plan code (KAV102) for a plan's own targets, or null for everyone.</summary>
    public string? PlanCode { get; set; }

    public int RespondMinutes { get; set; }

    public int ResolveMinutes { get; set; }

    /// <summary>True: the clock runs in business hours only (Support:BusinessHours). False: around the clock (24x7).</summary>
    public bool BusinessHoursOnly { get; set; } = true;

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>One assignment rule. Rules run top to bottom on new tickets; the first that finds someone wins.</summary>
public sealed class AssignmentRule
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public int Order { get; set; }

    public string Name { get; set; } = "";

    // Conditions: null matches anything.
    public string? Severity { get; set; }
    public string? Category { get; set; }
    public string? Module { get; set; }
    public string? PlanCode { get; set; }
    public string? Source { get; set; }

    /// <summary>team (a team and/or skill group), person, or previous-owner.</summary>
    public string Action { get; set; } = AssignmentActions.Team;

    public string? Team { get; set; }

    public string? Skill { get; set; }

    public Guid? StaffId { get; set; }

    /// <summary>round-robin, skill-workload, ownership or lead-on-duty.</summary>
    public string Method { get; set; } = AssignmentMethods.SkillWorkload;

    public bool IsActive { get; set; } = true;

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>A skill a staff member has (lower case, for example "messaging").</summary>
public sealed class StaffSkill
{
    public Guid StaffId { get; set; }

    public string Skill { get; set; } = "";
}

/// <summary>Leave, the most open tickets someone takes, their team and whether they lead it.</summary>
public sealed class StaffAvailability
{
    public Guid StaffId { get; set; }

    /// <summary>On leave until then (UTC). Null or past = working.</summary>
    public DateTime? OnLeaveUntilUtc { get; set; }

    /// <summary>The most active tickets they take from automatic assignment. Null = no limit.</summary>
    public int? MaxOpenTickets { get; set; }

    public string? Team { get; set; }

    public bool IsTeamLead { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>Why a ticket went to someone (or to nobody): automatic, leave, escalation or by hand.</summary>
public sealed class AssignmentDecision
{
    public long Id { get; set; }

    public Guid TicketId { get; set; }

    /// <summary>auto, leave, escalation or manual.</summary>
    public string Kind { get; set; } = AssignmentKinds.Auto;

    public Guid? RuleId { get; set; }

    public string? RuleName { get; set; }

    public Guid? ChosenStaffId { get; set; }

    public string? ChosenName { get; set; }

    public string? Team { get; set; }

    public string Reason { get; set; } = "";

    /// <summary>Who was looked at, with their workload or why they were skipped.</summary>
    public string? Candidates { get; set; }

    public DateTime CreatedUtc { get; set; }
}

/// <summary>Two tickets that belong together: related, or one a duplicate of the other.</summary>
public sealed class TicketLink
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TicketId { get; set; }

    public Guid RelatedTicketId { get; set; }

    /// <summary>related or duplicate (TicketId duplicates RelatedTicketId).</summary>
    public string Kind { get; set; } = TicketLinkKinds.Related;

    public string? CreatedBy { get; set; }

    public DateTime CreatedUtc { get; set; }
}

/// <summary>A development work item the ticket waits on (for example DEV-1182 in the next release).</summary>
public sealed class TicketWorkItem
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TicketId { get; set; }

    public string Ref { get; set; } = "";

    public string? Title { get; set; }

    public string? Url { get; set; }

    public string? Status { get; set; }

    public string? Release { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public static class AssignmentActions
{
    public const string Team = "team";
    public const string Person = "person";
    public const string PreviousOwner = "previous-owner";

    public static readonly string[] All = [Team, Person, PreviousOwner];
}

public static class AssignmentMethods
{
    public const string RoundRobin = "round-robin";
    public const string SkillWorkload = "skill-workload";
    public const string Ownership = "ownership";
    public const string LeadOnDuty = "lead-on-duty";

    public static readonly string[] All = [RoundRobin, SkillWorkload, Ownership, LeadOnDuty];
}

public static class AssignmentKinds
{
    public const string Auto = "auto";
    public const string Leave = "leave";
    public const string Escalation = "escalation";
    public const string Manual = "manual";
}

public static class TicketLinkKinds
{
    public const string Related = "related";
    public const string Duplicate = "duplicate";
}

internal sealed class SupportCategoryConfiguration : IEntityTypeConfiguration<SupportCategory>
{
    public void Configure(EntityTypeBuilder<SupportCategory> e)
    {
        e.ToTable("SupportCategory");
        e.HasKey(x => x.Id);
        e.Property(x => x.Key).HasMaxLength(40).IsRequired();
        e.HasIndex(x => x.Key).IsUnique();
        e.Property(x => x.Name).HasMaxLength(60).IsRequired();
        e.Property(x => x.Keywords).HasMaxLength(1000);
        e.HasData(
            Seed("6d1f0c4e-6c1a-4f43-9d1e-000000000001", "messaging", "Messaging", 1,
                "sms,text message,message,messages,reminder,reminders,email reminder,notification,notifications,bulk sms,inbox"),
            Seed("6d1f0c4e-6c1a-4f43-9d1e-000000000002", "billing", "Billing", 2,
                "invoice,invoices,payment,payments,charge,charged,refund,subscription,card,receipt,stripe,direct debit,plan"),
            Seed("6d1f0c4e-6c1a-4f43-9d1e-000000000003", "calendar", "Calendar", 3,
                "appointment,appointments,calendar,booking,bookings,diary,schedule,roster,reschedule,availability"),
            Seed("6d1f0c4e-6c1a-4f43-9d1e-000000000004", "integrations", "Integrations", 4,
                "integration,xero,myob,api,sync,hicaps,tyro,healthengine,google calendar,outlook,import,export,webhook"),
            Seed("6d1f0c4e-6c1a-4f43-9d1e-000000000005", "access", "Access", 5,
                "login,log in,sign in,password,locked,locked out,mfa,2fa,access,permission,permissions,account"),
            Seed("6d1f0c4e-6c1a-4f43-9d1e-000000000006", "other", "Other", 99, null));
    }

    private static SupportCategory Seed(string id, string key, string name, int order, string? keywords) =>
        new() { Id = Guid.Parse(id), Key = key, Name = name, Order = order, Keywords = keywords, IsActive = true };
}

internal sealed class SlaPolicyConfiguration : IEntityTypeConfiguration<SlaPolicy>
{
    public const int BusinessDay = 600; // Mon-Fri 08:00-18:00: one business day is 10 hours

    public void Configure(EntityTypeBuilder<SlaPolicy> e)
    {
        e.ToTable("SupportSlaPolicy");
        e.HasKey(x => x.Id);
        e.Property(x => x.Severity).HasMaxLength(2).IsRequired();
        e.Property(x => x.PlanCode).HasMaxLength(40);
        e.HasIndex(x => new { x.Severity, x.PlanCode }).IsUnique();
        var at = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        e.HasData(
            // S1: 15 minutes to respond, 4 hours to resolve, around the clock.
            new SlaPolicy { Id = Guid.Parse("8b0d6a52-0a4f-4a11-8d55-000000000001"), Severity = TicketSeverities.S1,
                RespondMinutes = 15, ResolveMinutes = 240, BusinessHoursOnly = false, UpdatedUtc = at },
            // S2: 1 hour, 1 business day.
            new SlaPolicy { Id = Guid.Parse("8b0d6a52-0a4f-4a11-8d55-000000000002"), Severity = TicketSeverities.S2,
                RespondMinutes = 60, ResolveMinutes = BusinessDay, BusinessHoursOnly = true, UpdatedUtc = at },
            // S3: 4 hours, 3 business days.
            new SlaPolicy { Id = Guid.Parse("8b0d6a52-0a4f-4a11-8d55-000000000003"), Severity = TicketSeverities.S3,
                RespondMinutes = 240, ResolveMinutes = 3 * BusinessDay, BusinessHoursOnly = true, UpdatedUtc = at },
            // S4: 1 business day, 5 business days.
            new SlaPolicy { Id = Guid.Parse("8b0d6a52-0a4f-4a11-8d55-000000000004"), Severity = TicketSeverities.S4,
                RespondMinutes = BusinessDay, ResolveMinutes = 5 * BusinessDay, BusinessHoursOnly = true, UpdatedUtc = at });
    }
}

internal sealed class AssignmentRuleConfiguration : IEntityTypeConfiguration<AssignmentRule>
{
    public void Configure(EntityTypeBuilder<AssignmentRule> e)
    {
        e.ToTable("SupportAssignmentRule");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(100).IsRequired();
        e.Property(x => x.Severity).HasMaxLength(2);
        e.Property(x => x.Category).HasMaxLength(40);
        e.Property(x => x.Module).HasMaxLength(60);
        e.Property(x => x.PlanCode).HasMaxLength(40);
        e.Property(x => x.Source).HasMaxLength(20);
        e.Property(x => x.Action).HasMaxLength(20).IsRequired();
        e.Property(x => x.Team).HasMaxLength(60);
        e.Property(x => x.Skill).HasMaxLength(40);
        e.Property(x => x.Method).HasMaxLength(20).IsRequired();
        e.HasIndex(x => x.Order);
    }
}

internal sealed class StaffSkillConfiguration : IEntityTypeConfiguration<StaffSkill>
{
    public void Configure(EntityTypeBuilder<StaffSkill> e)
    {
        e.ToTable("SupportStaffSkill");
        e.HasKey(x => new { x.StaffId, x.Skill });
        e.Property(x => x.Skill).HasMaxLength(40);
        e.HasIndex(x => x.Skill);
    }
}

internal sealed class StaffAvailabilityConfiguration : IEntityTypeConfiguration<StaffAvailability>
{
    public void Configure(EntityTypeBuilder<StaffAvailability> e)
    {
        e.ToTable("SupportStaffAvailability");
        e.HasKey(x => x.StaffId);
        e.Property(x => x.Team).HasMaxLength(60);
    }
}

internal sealed class AssignmentDecisionConfiguration : IEntityTypeConfiguration<AssignmentDecision>
{
    public void Configure(EntityTypeBuilder<AssignmentDecision> e)
    {
        e.ToTable("SupportAssignmentDecision");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.RuleName).HasMaxLength(100);
        e.Property(x => x.ChosenName).HasMaxLength(200);
        e.Property(x => x.Team).HasMaxLength(60);
        e.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        e.Property(x => x.Candidates).HasMaxLength(2000);
        e.HasIndex(x => x.TicketId);
        e.HasIndex(x => new { x.ChosenStaffId, x.CreatedUtc });
        e.HasOne<SupportTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TicketLinkConfiguration : IEntityTypeConfiguration<TicketLink>
{
    public void Configure(EntityTypeBuilder<TicketLink> e)
    {
        e.ToTable("SupportTicketLink");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200);
        e.HasIndex(x => new { x.TicketId, x.RelatedTicketId }).IsUnique();
        e.HasIndex(x => x.RelatedTicketId);
        e.HasOne<SupportTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<SupportTicket>().WithMany().HasForeignKey(x => x.RelatedTicketId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TicketWorkItemConfiguration : IEntityTypeConfiguration<TicketWorkItem>
{
    public void Configure(EntityTypeBuilder<TicketWorkItem> e)
    {
        e.ToTable("SupportTicketWorkItem");
        e.HasKey(x => x.Id);
        e.Property(x => x.Ref).HasMaxLength(40).IsRequired();
        e.Property(x => x.Title).HasMaxLength(200);
        e.Property(x => x.Url).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(40);
        e.Property(x => x.Release).HasMaxLength(40);
        e.HasIndex(x => x.TicketId);
        e.HasIndex(x => x.Ref);
        e.HasOne<SupportTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
    }
}
