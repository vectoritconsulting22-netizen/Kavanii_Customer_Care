using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Kavanii.BackOffice.Api.Data;

public sealed class BackOfficeDbContext(DbContextOptions<BackOfficeDbContext> options) : DbContext(options), IDataProtectionKeyContext
{
    /// <summary>Data Protection keys, used when DataProtection:Store is "Database" (hosts with no lasting disk, such as Vercel).</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<StaffUser> StaffUsers => Set<StaffUser>();

    public DbSet<StaffRoleDefinition> StaffRoles => Set<StaffRoleDefinition>();

    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    public DbSet<Plan> Plans => Set<Plan>();

    public DbSet<BillingAccount> BillingAccounts => Set<BillingAccount>();

    public DbSet<StripeEvent> StripeEvents => Set<StripeEvent>();

    public DbSet<KavaniiOutbox> KavaniiOutbox => Set<KavaniiOutbox>();
    public DbSet<ImportedInvoice> ImportedInvoices => Set<ImportedInvoice>();
    public DbSet<ImportedPayment> ImportedPayments => Set<ImportedPayment>();

    public DbSet<BillingSetting> BillingSettings => Set<BillingSetting>();

    public DbSet<SubscriptionChange> SubscriptionChanges => Set<SubscriptionChange>();

    public DbSet<StripeMismatch> StripeMismatches => Set<StripeMismatch>();

    public DbSet<TrialCreditGrant> TrialCreditGrants => Set<TrialCreditGrant>();

    // Money operations (Phase 2): Stripe mirror, money requests and reminders. Configured in Billing/MoneyEntities.cs.
    public DbSet<BillingInvoice> BillingInvoices => Set<BillingInvoice>();

    public DbSet<BillingRefund> BillingRefunds => Set<BillingRefund>();

    public DbSet<BillingCreditNote> BillingCreditNotes => Set<BillingCreditNote>();

    public DbSet<BillingDispute> BillingDisputes => Set<BillingDispute>();

    public DbSet<MoneyRequest> MoneyRequests => Set<MoneyRequest>();

    public DbSet<BillingReminder> BillingReminders => Set<BillingReminder>();

    // Usage and credits (Phase 5). Configured in Billing/UsageEntities.cs.
    public DbSet<PracticeUsageDay> PracticeUsageDays => Set<PracticeUsageDay>();

    public DbSet<UnitCost> UnitCosts => Set<UnitCost>();

    public DbSet<CreditNotice> CreditNotices => Set<CreditNotice>();

    /// <summary>
    /// Who is changing billing accounts in this unit of work, for the subscription history. Set by the webhook, the jobs
    /// and staff actions; anything else is recorded as "system".
    /// </summary>
    public SubscriptionChangeActor ChangeActor { get; set; } = SubscriptionChangeActor.System;

    public DbSet<SupportTicket> SupportTickets => Set<SupportTicket>();

    public DbSet<SupportMessage> SupportMessages => Set<SupportMessage>();

    public DbSet<SupportAttachment> SupportAttachments => Set<SupportAttachment>();

    public DbSet<SupportChat> SupportChats => Set<SupportChat>();

    public DbSet<SupportAgentPresence> SupportAgentPresence => Set<SupportAgentPresence>();

    public DbSet<SupportOutbox> SupportOutbox => Set<SupportOutbox>();

    public DbSet<SupportTimeEntry> SupportTimeEntries => Set<SupportTimeEntry>();

    public DbSet<SupportMacro> SupportMacros => Set<SupportMacro>();

    public DbSet<SupportTicketRead> SupportTicketReads => Set<SupportTicketRead>();

    public DbSet<SupportAgentSettings> SupportAgentSettings => Set<SupportAgentSettings>();

    public DbSet<SupportTicketEvent> SupportTicketEvents => Set<SupportTicketEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        SupportModel.Configure(modelBuilder);

        // Modules (Customers, Trials, Pricing, Dashboard, ...) configure their own tables with IEntityTypeConfiguration
        // classes in their folders; they're picked up here.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(BackOfficeDbContext).Assembly);

        modelBuilder.Entity<StaffUser>(e =>
        {
            e.ToTable("StaffUser");
            e.HasKey(x => x.Id);
            e.Property(x => x.Email).HasMaxLength(256).IsRequired();
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(512).IsRequired();
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20).IsRequired();
            e.Property(x => x.MfaSecret).HasMaxLength(1024);
            e.Property(x => x.SecurityStamp).HasMaxLength(64).IsRequired();
            e.Property(x => x.Access).HasMaxLength(200).IsRequired();
            e.Property(x => x.Permissions).HasMaxLength(4000).IsRequired();
            e.HasOne<StaffRoleDefinition>().WithMany().HasForeignKey(x => x.RoleDefinitionId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StaffRoleDefinition>(e =>
        {
            e.ToTable("StaffRoleDefinition");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(StaffRoleDefinition.NameMax).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Description).HasMaxLength(StaffRoleDefinition.DescriptionMax).IsRequired();
            e.Property(x => x.Access).HasMaxLength(200).IsRequired();
            e.Property(x => x.Permissions).HasMaxLength(4000).IsRequired();
            e.HasData(StaffRoleDefinition.Seed);
        });

        modelBuilder.Entity<AuditEvent>(e =>
        {
            e.ToTable("AuditEvent");
            e.HasKey(x => x.Id);
            e.Property(x => x.ActorType).HasMaxLength(16).IsRequired();
            e.Property(x => x.ActorId).HasMaxLength(128);
            e.Property(x => x.ActorName).HasMaxLength(200);
            e.Property(x => x.Action).HasMaxLength(64).IsRequired();
            e.Property(x => x.Target).HasMaxLength(512);
            e.Property(x => x.Detail).HasMaxLength(1000);
            e.Property(x => x.Ip).HasMaxLength(64);
            e.Property(x => x.Status).HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.OccurredUtc);
            e.HasIndex(x => new { x.ActorType, x.OccurredUtc });
            e.Property(x => x.PrevHash).HasMaxLength(64);
            e.Property(x => x.Hash).HasMaxLength(64);
            // One row per chain place, so two servers can't fork the chain.
            e.HasIndex(x => x.ChainIndex).IsUnique();
            // Finds the rows still to seal without reading the whole log.
            e.HasIndex(x => x.Id).HasFilter("\"ChainIndex\" IS NULL").HasDatabaseName("IX_AuditEvent_Unsealed");
        });

        modelBuilder.Entity<Plan>(e =>
        {
            e.ToTable("Plan");
            e.HasKey(x => x.Code);
            e.Property(x => x.Code).HasMaxLength(20);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.StripeProductId).HasMaxLength(100);
            e.Property(x => x.StripeMonthlyPriceId).HasMaxLength(100);
            e.Property(x => x.StripeAnnualPriceId).HasMaxLength(100);
            e.Property(x => x.PricingModel).HasMaxLength(30).IsRequired().HasDefaultValue(Pricing.PricingModels.PerPractitioner);
            e.Property(x => x.UnitLabel).HasMaxLength(30).IsRequired().HasDefaultValue("practitioner");
            e.HasData(Plan.Seed);
        });

        modelBuilder.Entity<BillingAccount>(e =>
        {
            e.ToTable("BillingAccount");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.PracticeId).IsUnique();
            // A practice deleted in Kavanii disappears from every list, count and job. Only the sync looks past this.
            e.HasQueryFilter(x => x.RemovedFromKavaniiUtc == null);
            e.Property(x => x.PracticeName).HasMaxLength(300).IsRequired();
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            e.Property(x => x.PlanCode).HasMaxLength(20);
            e.Property(x => x.InterestedPlanCode).HasMaxLength(20);
            e.Property(x => x.OnboardingSteps).HasMaxLength(200);
            e.Property(x => x.Interval).HasMaxLength(10).IsRequired();
            e.Property(x => x.StripeCustomerId).HasMaxLength(100);
            e.HasIndex(x => x.StripeCustomerId);
            e.Property(x => x.StripeSubscriptionId).HasMaxLength(100);
            e.HasIndex(x => x.StripeSubscriptionId);
            e.Property(x => x.StripePriceId).HasMaxLength(100);
            e.Property(x => x.PaymentMethodType).HasMaxLength(30);
            e.Property(x => x.PaymentMethodLabel).HasMaxLength(100);
            e.Property(x => x.ScheduledPlanCode).HasMaxLength(20);
            e.Property(x => x.ScheduledInterval).HasMaxLength(10);
            e.Property(x => x.StripeScheduleId).HasMaxLength(100);
            e.Property(x => x.LegacyCouponId).HasMaxLength(100);
            e.Property(x => x.LegacyPercentOff).HasPrecision(5, 2);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.OrgNumber).IsUnique();
            e.Property(x => x.Specialty).HasMaxLength(60);
            e.HasIndex(x => x.AccountManagerId);
            e.HasIndex(x => x.SalesRepId);
            e.Property(x => x.ZohoSubscriptionId).HasMaxLength(100);
            e.HasIndex(x => x.ZohoSubscriptionId);
            e.Property(x => x.ZohoCustomerId).HasMaxLength(100);
            e.HasIndex(x => x.ZohoCustomerId);
            e.Property(x => x.Abn).HasMaxLength(11);
            e.Property(x => x.BillingAddress).HasMaxLength(500);
            e.Property(x => x.BillingEmail).HasMaxLength(254);
            e.Property(x => x.PracticeAbn).HasMaxLength(11);
            e.Property(x => x.PracticeAddress).HasMaxLength(500);
            e.Property(x => x.PracticeEmail).HasMaxLength(254);
        });

        modelBuilder.Entity<ImportedInvoice>(e =>
        {
            e.ToTable("ImportedInvoice");
            e.HasKey(x => x.Id);
            e.Property(x => x.Source).HasMaxLength(20).IsRequired();
            e.Property(x => x.Number).HasMaxLength(60).IsRequired();
            e.Property(x => x.Status).HasMaxLength(20).IsRequired();
            e.Property(x => x.Kind).HasMaxLength(20).IsRequired().HasDefaultValue(ImportedDocumentKinds.Invoice);
            e.HasIndex(x => new { x.AccountId, x.Source, x.Kind, x.Number }).IsUnique();
            e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ImportedPayment>(e =>
        {
            e.ToTable("ImportedPayment");
            e.HasKey(x => x.Id);
            e.Property(x => x.Source).HasMaxLength(20).IsRequired();
            e.Property(x => x.Number).HasMaxLength(60).IsRequired();
            e.Property(x => x.Mode).HasMaxLength(60);
            e.Property(x => x.InvoiceNumbers).HasMaxLength(500);
            e.HasIndex(x => new { x.AccountId, x.Source, x.Number }).IsUnique();
            e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StripeEvent>(e =>
        {
            e.ToTable("StripeEvent");
            e.HasKey(x => x.Id);
            e.Property(x => x.EventId).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.EventId).IsUnique();
            e.Property(x => x.Type).HasMaxLength(100).IsRequired();
            e.Property(x => x.Outcome).HasMaxLength(500);
            e.HasIndex(x => x.ReceivedUtc);
        });

        modelBuilder.Entity<KavaniiOutbox>(e =>
        {
            e.ToTable("KavaniiOutbox");
            e.HasKey(x => x.Id);
            e.Property(x => x.PayloadJson).HasMaxLength(4000).IsRequired();
            e.Property(x => x.LastError).HasMaxLength(500);
            e.HasIndex(x => new { x.SentUtc, x.NextAttemptUtc });
            e.HasIndex(x => x.PracticeId);
        });

        modelBuilder.Entity<SubscriptionChange>(e =>
        {
            e.ToTable("SubscriptionChange");
            e.HasKey(x => x.Id);
            e.Property(x => x.Field).HasMaxLength(20).IsRequired();
            e.Property(x => x.OldValue).HasMaxLength(60);
            e.Property(x => x.NewValue).HasMaxLength(60);
            e.Property(x => x.ChangedBy).HasMaxLength(64).IsRequired();
            e.Property(x => x.ChangedByName).HasMaxLength(200);
            e.Property(x => x.Reason).HasMaxLength(500);
            e.HasIndex(x => new { x.AccountId, x.ChangedUtc });
            e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StripeMismatch>(e =>
        {
            e.ToTable("StripeMismatch");
            e.HasKey(x => x.Id);
            e.Property(x => x.Field).HasMaxLength(20).IsRequired();
            e.Property(x => x.BackOfficeValue).HasMaxLength(100);
            e.Property(x => x.StripeValue).HasMaxLength(100);
            e.Property(x => x.ResolvedBy).HasMaxLength(200);
            e.Property(x => x.ResolutionNote).HasMaxLength(500);
            e.HasIndex(x => new { x.AccountId, x.Field, x.ResolvedUtc });
            e.HasIndex(x => x.ResolvedUtc);
            e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TrialCreditGrant>(e =>
        {
            e.ToTable("TrialCreditGrant");
            e.HasKey(x => x.Id);
            e.Property(x => x.Reason).HasMaxLength(500).IsRequired();
            e.Property(x => x.Reference).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.Reference).IsUnique();
            e.Property(x => x.Outcome).HasMaxLength(20).IsRequired();
            e.Property(x => x.Error).HasMaxLength(500);
            e.Property(x => x.StaffId).HasMaxLength(64);
            e.Property(x => x.StaffName).HasMaxLength(200);
            e.HasIndex(x => new { x.AccountId, x.CreatedUtc });
            e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PracticeUsageDay>(e =>
        {
            e.ToTable("PracticeUsageDay");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.PracticeId, x.Date }).IsUnique();
            e.HasIndex(x => x.Date);
            e.Property(x => x.PhoneMinutes).HasPrecision(12, 2);
            e.Property(x => x.VideoMinutes).HasPrecision(12, 2);
        });

        modelBuilder.Entity<UnitCost>(e =>
        {
            e.ToTable("UnitCost");
            e.HasKey(x => x.Id);
            e.Property(x => x.Key).HasMaxLength(40).IsRequired();
            e.Property(x => x.Value).HasPrecision(14, 6);
            e.Property(x => x.Note).HasMaxLength(300);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
            e.HasIndex(x => new { x.Key, x.EffectiveFrom }).IsUnique();
        });

        modelBuilder.Entity<CreditNotice>(e =>
        {
            e.ToTable("CreditNotice");
            e.HasKey(x => x.Id);
            e.Property(x => x.CreditType).HasMaxLength(10).IsRequired();
            e.Property(x => x.CycleReference).HasMaxLength(40).IsRequired();
            e.Property(x => x.NoticeId).HasMaxLength(80).IsRequired();
            e.Property(x => x.Status).HasMaxLength(20).IsRequired();
            e.Property(x => x.DeliverySummary).HasMaxLength(300);
            e.Property(x => x.LastError).HasMaxLength(500);
            e.HasIndex(x => new { x.PracticeId, x.CreditType, x.CycleReference, x.Threshold }).IsUnique();
            e.HasIndex(x => x.Status);
        });

        modelBuilder.Entity<BillingSetting>(e =>
        {
            e.ToTable("BillingSetting");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Value).HasMaxLength(500);
        });

        // SQLite has no date type and hands DateTime back as "Unspecified". Mark them UTC so JSON carries the "Z".
        if (Database.IsSqlite())
        {
            var utc = new ValueConverter<DateTime, DateTime>(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
            var utcNullable = new ValueConverter<DateTime?, DateTime?>(
                v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
            foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(t => t.GetProperties()))
            {
                if (property.ClrType == typeof(DateTime)) property.SetValueConverter(utc);
                else if (property.ClrType == typeof(DateTime?)) property.SetValueConverter(utcNullable);
            }
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        SyncStaffAccess();
        StampFirstPaid();
        RecordSubscriptionChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        SyncStaffAccess();
        StampFirstPaid();
        RecordSubscriptionChanges();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>Records when a trial first becomes a paying customer (the growth target counts new customers by month).</summary>
    private void StampFirstPaid()
    {
        foreach (var entry in ChangeTracker.Entries<BillingAccount>())
        {
            if (entry.State != EntityState.Modified || entry.Entity.FirstPaidUtc is not null) continue;
            var status = entry.Property(x => x.Status);
            if (status.IsModified && BillingStatuses.IsTrial(status.OriginalValue) &&
                BillingStatuses.IsPaying(entry.Entity.Status))
                entry.Entity.FirstPaidUtc = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Writes a <see cref="SubscriptionChange"/> for every account whose status or plan changes (or that is created), and
    /// stamps <see cref="BillingAccount.StatusChangedUtc"/> when the caller didn't. Covers every path: Stripe, jobs, staff,
    /// imports.
    /// </summary>
    private void RecordSubscriptionChanges()
    {
        foreach (var entry in ChangeTracker.Entries<BillingAccount>().ToList())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            var a = entry.Entity;
            var added = entry.State == EntityState.Added;
            var status = entry.Property(x => x.Status);
            var plan = entry.Property(x => x.PlanCode);
            var statusChanged = added || (status.IsModified && status.OriginalValue != a.Status);
            var planChanged = !added && plan.IsModified && plan.OriginalValue != a.PlanCode;
            var scheduled = entry.Property(x => x.ScheduledPlanCode);
            var scheduledAt = entry.Property(x => x.ScheduledChangeUtc);
            var scheduleChanged = !added && ((scheduled.IsModified && scheduled.OriginalValue != a.ScheduledPlanCode)
                                             || (scheduledAt.IsModified && scheduledAt.OriginalValue != a.ScheduledChangeUtc));
            if (scheduleChanged)
            {
                static string? Encode(string? code, string? interval, DateTime? at) =>
                    code is null ? null : $"{code}|{interval}|{at?.ToUniversalTime():yyyy-MM-ddTHH:mm:ssZ}";
                SubscriptionChanges.Add(new SubscriptionChange
                {
                    AccountId = a.Id, Field = SubscriptionChangeFields.Scheduled,
                    OldValue = Cut(Encode(scheduled.OriginalValue, entry.Property(x => x.ScheduledInterval).OriginalValue, scheduledAt.OriginalValue), 60),
                    NewValue = Cut(Encode(a.ScheduledPlanCode, a.ScheduledInterval, a.ScheduledChangeUtc), 60),
                    ChangedBy = Cut(ChangeActor.By, 64)!, ChangedByName = Cut(ChangeActor.Name, 200),
                    Reason = Cut(ChangeActor.Reason, 500), ChangedUtc = DateTime.UtcNow,
                });
            }
            if (!statusChanged && !planChanged) continue;

            var changedAt = entry.Property(x => x.StatusChangedUtc);
            if (statusChanged && (added ? a.StatusChangedUtc is null : !changedAt.IsModified || a.StatusChangedUtc is null))
                a.StatusChangedUtc = added ? (a.CreatedUtc == default ? DateTime.UtcNow : a.CreatedUtc) : DateTime.UtcNow;
            var when = statusChanged && a.StatusChangedUtc is { } at ? at : DateTime.UtcNow;
            var actor = ChangeActor;
            var reason = Cut(a.ChangeReason ?? actor.Reason ?? (added ? "Account created." : null), 500);

            if (statusChanged)
                SubscriptionChanges.Add(new SubscriptionChange
                {
                    AccountId = a.Id, Field = SubscriptionChangeFields.Status,
                    OldValue = added ? null : Cut(status.OriginalValue, 60), NewValue = Cut(a.Status, 60),
                    ChangedBy = Cut(actor.By, 64)!, ChangedByName = Cut(actor.Name, 200), Reason = reason, ChangedUtc = when,
                });
            if (planChanged)
                SubscriptionChanges.Add(new SubscriptionChange
                {
                    AccountId = a.Id, Field = SubscriptionChangeFields.Plan,
                    OldValue = Cut(plan.OriginalValue, 60), NewValue = Cut(a.PlanCode, 60),
                    ChangedBy = Cut(actor.By, 64)!, ChangedByName = Cut(actor.Name, 200), Reason = reason, ChangedUtc = when,
                });
            a.ChangeReason = null;
        }
    }

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];

    /// <summary>
    /// Keeps a staff member's role link, permissions, responsibilities and main role in step. Giving someone a role
    /// (<see cref="StaffUser.RoleDefinitionId"/>) copies its permissions; setting only <see cref="StaffUser.Role"/> (older
    /// paths, the command line and tests) gives them that built-in role.
    /// </summary>
    private void SyncStaffAccess()
    {
        foreach (var entry in ChangeTracker.Entries<StaffUser>().ToList())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            var user = entry.Entity;
            var added = entry.State == EntityState.Added;
            var roleLinkChanged = added || entry.Property(x => x.RoleDefinitionId).IsModified;
            var legacyRoleChange = !added && entry.Property(x => x.Role).IsModified && !entry.Property(x => x.RoleDefinitionId).IsModified;

            if ((added && user.RoleDefinitionId is null) || legacyRoleChange)
            {
                user.RoleDefinitionId = StaffRoleDefinition.BuiltInId(user.Role);
                roleLinkChanged = true;
            }

            if (roleLinkChanged || user.Permissions.Length == 0)
            {
                var role = user.RoleDefinitionId is { } id ? Set<StaffRoleDefinition>().Find(id) : null;
                user.Permissions = role?.Permissions ?? Perms.Encode(Perms.Defaults(user.Role));
                user.Access = role?.Access ?? StaffAccess.Encode([user.Role]);
            }

            var held = StaffAccess.Decode(user.Access);
            if (held.Length > 0) user.Role = StaffAccess.Primary(held);
        }
    }
}
