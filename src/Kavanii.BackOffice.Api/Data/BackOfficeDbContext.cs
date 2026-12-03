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

    public DbSet<BillingSetting> BillingSettings => Set<BillingSetting>();

    public DbSet<SupportTicket> SupportTickets => Set<SupportTicket>();

    public DbSet<SupportMessage> SupportMessages => Set<SupportMessage>();

    public DbSet<SupportAttachment> SupportAttachments => Set<SupportAttachment>();

    public DbSet<SupportChat> SupportChats => Set<SupportChat>();

    public DbSet<SupportAgentPresence> SupportAgentPresence => Set<SupportAgentPresence>();

    public DbSet<SupportOutbox> SupportOutbox => Set<SupportOutbox>();

    public DbSet<SupportTimeEntry> SupportTimeEntries => Set<SupportTimeEntry>();

    public DbSet<SupportMacro> SupportMacros => Set<SupportMacro>();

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
            e.HasData(Plan.Seed);
        });

        modelBuilder.Entity<BillingAccount>(e =>
        {
            e.ToTable("BillingAccount");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.PracticeId).IsUnique();
            e.Property(x => x.PracticeName).HasMaxLength(300).IsRequired();
            e.Property(x => x.Status).HasMaxLength(20).IsRequired();
            e.Property(x => x.PlanCode).HasMaxLength(20);
            e.Property(x => x.OnboardingSteps).HasMaxLength(200);
            e.Property(x => x.Interval).HasMaxLength(10).IsRequired();
            e.Property(x => x.StripeCustomerId).HasMaxLength(100);
            e.HasIndex(x => x.StripeCustomerId);
            e.Property(x => x.StripeSubscriptionId).HasMaxLength(100);
            e.HasIndex(x => x.StripeSubscriptionId);
            e.Property(x => x.PaymentMethodType).HasMaxLength(30);
            e.Property(x => x.PaymentMethodLabel).HasMaxLength(100);
            e.Property(x => x.LegacyCouponId).HasMaxLength(100);
            e.Property(x => x.LegacyPercentOff).HasPrecision(5, 2);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.OrgNumber).IsUnique();
            e.Property(x => x.Specialty).HasMaxLength(60);
            e.HasIndex(x => x.AccountManagerId);
            e.HasIndex(x => x.SalesRepId);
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
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        SyncStaffAccess();
        StampFirstPaid();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>Records when a trial first becomes a paying customer (the growth target counts new customers by month).</summary>
    private void StampFirstPaid()
    {
        foreach (var entry in ChangeTracker.Entries<BillingAccount>())
        {
            if (entry.State != EntityState.Modified || entry.Entity.FirstPaidUtc is not null) continue;
            var status = entry.Property(x => x.Status);
            if (status.IsModified && status.OriginalValue == BillingStatuses.Trial &&
                entry.Entity.Status is BillingStatuses.Active or BillingStatuses.PastDue)
                entry.Entity.FirstPaidUtc = DateTime.UtcNow;
        }
    }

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
