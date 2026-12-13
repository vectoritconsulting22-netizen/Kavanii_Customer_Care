using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>Tables for the support desk and live chat (migration SupportDesk).</summary>
public static class SupportModel
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SupportTicket>(e =>
        {
            e.ToTable("SupportTicket");
            e.HasKey(x => x.Id);
            e.Ignore(x => x.NumberText);
            e.HasIndex(x => x.Number).IsUnique();
            e.Property(x => x.Subject).HasMaxLength(300).IsRequired();
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            e.Property(x => x.Source).HasMaxLength(20).IsRequired();
            e.Property(x => x.PracticeName).HasMaxLength(300);
            e.Property(x => x.RequesterName).HasMaxLength(200);
            e.Property(x => x.RequesterEmail).HasMaxLength(256);
            e.Property(x => x.Category).HasMaxLength(40);
            e.Property(x => x.Impact).HasMaxLength(20);
            e.Property(x => x.ExternalRef).HasMaxLength(100);
            e.HasIndex(x => x.ExternalRef).IsUnique();
            e.Property(x => x.IdempotencyKey).HasMaxLength(100);
            e.HasIndex(x => new { x.PracticeId, x.IdempotencyKey }).IsUnique();
            e.Property(x => x.Route).HasMaxLength(200);
            e.Property(x => x.Module).HasMaxLength(60);
            e.Property(x => x.AppVersion).HasMaxLength(40);
            e.Property(x => x.Browser).HasMaxLength(300);
            e.HasIndex(x => new { x.PracticeId, x.KavaniiUserId });
            e.HasIndex(x => new { x.Status, x.UpdatedUtc });
            e.HasIndex(x => new { x.Source, x.Status, x.UpdatedUtc });
            e.HasIndex(x => x.AssigneeId);
            e.HasIndex(x => x.RequesterEmail);
            e.Property(x => x.Priority).HasMaxLength(10).IsRequired().HasDefaultValue(TicketPriorities.None);
            e.Property(x => x.Classification).HasMaxLength(20);
            e.Property(x => x.Tags).HasMaxLength(500);
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.ProductName).HasMaxLength(100);
            e.Property(x => x.CcEmails).HasMaxLength(1000);
            e.Property(x => x.ResolutionBy).HasMaxLength(200);
            e.HasIndex(x => x.Priority);
            // Service desk (phase 2).
            e.Property(x => x.Reference).HasMaxLength(40);
            e.HasIndex(x => x.Reference).IsUnique();
            e.Property(x => x.Severity).HasMaxLength(2).IsRequired().HasDefaultValue(TicketSeverities.S3);
            e.Property(x => x.DeskCategory).HasMaxLength(40);
            e.Property(x => x.Environment).HasMaxLength(20).IsRequired().HasDefaultValue(TicketEnvironments.Production);
            e.Property(x => x.AssignedTeam).HasMaxLength(60);
            e.Property(x => x.CsatComment).HasMaxLength(1000);
            e.HasIndex(x => x.SlaResponseDueUtc);
            e.HasIndex(x => x.SlaResolveDueUtc);
            e.HasIndex(x => x.DuplicateOfId);
            e.Property(x => x.PrioritySource).HasMaxLength(10);
            e.Property(x => x.PriorityReasons).HasMaxLength(1000);
            e.HasIndex(x => x.PriorityCheckNeeded);
            e.Property(x => x.AutoReview).HasMaxLength(20);
            e.HasIndex(x => x.AutoReview);
        });

        modelBuilder.Entity<SupportTimeEntry>(e =>
        {
            e.ToTable("SupportTimeEntry");
            e.HasKey(x => x.Id);
            e.Property(x => x.StaffName).HasMaxLength(200).IsRequired();
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => x.TicketId);
            e.HasOne<SupportTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SupportMacro>(e =>
        {
            e.ToTable("SupportMacro");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Text).IsRequired();
            e.Property(x => x.SetStatus).HasMaxLength(30);
        });

        modelBuilder.Entity<SupportMessage>(e =>
        {
            e.ToTable("SupportMessage");
            e.HasKey(x => x.Id);
            e.Property(x => x.Visibility).HasMaxLength(10).IsRequired();
            e.Property(x => x.From).HasMaxLength(10).IsRequired();
            e.Property(x => x.AuthorName).HasMaxLength(200).IsRequired();
            e.Property(x => x.Text).IsRequired();
            e.Property(x => x.Channel).HasMaxLength(20).IsRequired();
            e.Property(x => x.EmailMessageId).HasMaxLength(300);
            e.HasIndex(x => x.EmailMessageId);
            e.Property(x => x.FromEmail).HasMaxLength(256);
            e.Property(x => x.IdempotencyKey).HasMaxLength(100);
            e.HasIndex(x => new { x.TicketId, x.IdempotencyKey }).IsUnique();
            e.HasIndex(x => new { x.TicketId, x.Id });
            e.HasOne<SupportTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SupportAttachment>(e =>
        {
            e.ToTable("SupportAttachment");
            e.HasKey(x => x.Id);
            e.Property(x => x.FileName).HasMaxLength(200).IsRequired();
            e.Property(x => x.ContentType).HasMaxLength(50).IsRequired();
            e.Property(x => x.Content).IsRequired();
            e.HasIndex(x => x.MessageId);
            e.HasIndex(x => x.TicketId);
            e.HasOne<SupportMessage>().WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SupportChat>(e =>
        {
            e.ToTable("SupportChat");
            e.HasKey(x => x.Id);
            e.Property(x => x.State).HasMaxLength(10).IsRequired();
            e.Property(x => x.AgentName).HasMaxLength(200);
            e.Property(x => x.EndedBy).HasMaxLength(10);
            e.HasIndex(x => x.TicketId).IsUnique();
            e.HasIndex(x => new { x.State, x.StartedUtc });
            e.HasIndex(x => new { x.PracticeId, x.KavaniiUserId });
            e.HasOne<SupportTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SupportAgentPresence>(e =>
        {
            e.ToTable("SupportAgentPresence");
            e.HasKey(x => x.StaffUserId);
            e.Property(x => x.Status).HasMaxLength(10).IsRequired();
        });

        modelBuilder.Entity<SupportOutbox>(e =>
        {
            e.ToTable("SupportOutbox");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
            e.HasIndex(x => x.EventId).IsUnique();
            e.Property(x => x.PayloadJson).IsRequired();
            e.Property(x => x.LastError).HasMaxLength(500);
            e.HasIndex(x => new { x.SentUtc, x.GaveUpUtc, x.NextAttemptUtc });
            e.HasIndex(x => x.TicketId);
        });
    }
}
