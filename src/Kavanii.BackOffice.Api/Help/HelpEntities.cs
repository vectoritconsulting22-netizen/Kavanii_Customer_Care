using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Help;

/// <summary>
/// A question someone asked Back Office Help (D6): kept redacted for <see cref="HelpQuestions.KeepDays"/> days so admins
/// can see where the guide falls short.
/// </summary>
public sealed class HelpQuestion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid StaffId { get; set; }

    /// <summary>The address they were on, such as "billing/money".</summary>
    public string? Route { get; set; }

    /// <summary>The screen that address belongs to in the catalogue.</summary>
    public string? Screen { get; set; }

    /// <summary>The question, redacted.</summary>
    public string Question { get; set; } = "";

    public string? Answer { get; set; }

    /// <summary>One of <see cref="HelpOutcomes"/>.</summary>
    public string Outcome { get; set; } = HelpOutcomes.Answered;

    /// <summary>Guide keys the answer used, comma separated.</summary>
    public string? Sources { get; set; }

    /// <summary>1 helpful, -1 not helpful, null not rated.</summary>
    public int? Rating { get; set; }

    public string? FeedbackNote { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public static class HelpOutcomes
{
    /// <summary>The AI answered from the guide.</summary>
    public const string Answered = "answered";

    /// <summary>The guide doesn't cover it (AI said so, or no guide matched when AI was off).</summary>
    public const string NotCovered = "not-covered";

    /// <summary>Something the Back Office deliberately doesn't do; answered from the catalogue's fixed reply.</summary>
    public const string NotAvailable = "not-available";

    /// <summary>AI off or failed: the search results were shown instead.</summary>
    public const string SearchOnly = "search-only";
}

public static class HelpQuestions
{
    public const int KeepDays = 90;
    public const int MaxQuestion = 500;

    /// <summary>Questions one person may ask in an hour.</summary>
    public const int PerHour = 40;
}

public sealed class HelpQuestionConfiguration : IEntityTypeConfiguration<HelpQuestion>
{
    public void Configure(EntityTypeBuilder<HelpQuestion> e)
    {
        e.ToTable("HelpQuestions");
        e.HasKey(x => x.Id);
        e.Property(x => x.Route).HasMaxLength(200);
        e.Property(x => x.Screen).HasMaxLength(100);
        e.Property(x => x.Question).HasMaxLength(600);
        e.Property(x => x.Answer).HasMaxLength(4000);
        e.Property(x => x.Outcome).HasMaxLength(20);
        e.Property(x => x.Sources).HasMaxLength(500);
        e.Property(x => x.FeedbackNote).HasMaxLength(500);
        e.HasIndex(x => x.CreatedUtc);
        e.HasIndex(x => new { x.StaffId, x.CreatedUtc });
    }
}
