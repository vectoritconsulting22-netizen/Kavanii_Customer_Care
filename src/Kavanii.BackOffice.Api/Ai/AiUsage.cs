using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Ai;

/// <summary>
/// One call to an AI provider: which feature, where it went, the tokens and whether it worked. Never the prompt or the
/// answer.
/// </summary>
public sealed class AiUsage
{
    public long Id { get; set; }

    public string Purpose { get; set; } = "";

    /// <summary><c>anthropic</c>, <c>bedrock</c>, or <c>none</c> when nothing was sent (switched off, over budget, not connected).</summary>
    public string Provider { get; set; } = "";

    public string? Model { get; set; }

    public int InputTokens { get; set; }

    public int OutputTokens { get; set; }

    public bool Ok { get; set; }

    /// <summary>A short reason (our own words, never the model's text).</summary>
    public string? Error { get; set; }

    public Guid? StaffId { get; set; }

    public DateTime Utc { get; set; }
}

public sealed class AiUsageConfiguration : IEntityTypeConfiguration<AiUsage>
{
    public void Configure(EntityTypeBuilder<AiUsage> e)
    {
        e.ToTable("AiUsage");
        e.HasKey(x => x.Id);
        e.Property(x => x.Purpose).HasMaxLength(60).IsRequired();
        e.Property(x => x.Provider).HasMaxLength(20).IsRequired();
        e.Property(x => x.Model).HasMaxLength(100);
        e.Property(x => x.Error).HasMaxLength(300);
        e.HasIndex(x => new { x.Purpose, x.Utc });
        e.HasIndex(x => x.Utc);
    }
}

/// <summary>Writes usage rows and answers "how much has this feature used this month".</summary>
public sealed class AiUsageLog(IServiceScopeFactory scopes, TimeProvider clock, ILogger<AiUsageLog> logger)
{
    public const string NoProvider = "none";

    private static readonly Lazy<TimeZoneInfo> Sydney = new(() =>
        Support.SupportHours.FindZone("Australia/Sydney") ?? TimeZoneInfo.Utc);

    public DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>The start of the calendar month in Sydney, as UTC.</summary>
    public static DateTime MonthStartUtc(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Sydney.Value);
        var start = new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(start, Sydney.Value);
    }

    public async Task<long> UsedThisMonthAsync(string purpose, CancellationToken ct)
    {
        var from = MonthStartUtc(Now);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        return await db.Set<AiUsage>().AsNoTracking()
            .Where(u => u.Purpose == purpose && u.Utc >= from)
            .SumAsync(u => (long)u.InputTokens + u.OutputTokens, ct);
    }

    public async Task WriteAsync(string purpose, string provider, string? model, int input, int output, bool ok,
        string? error, Guid? staffId, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            db.Set<AiUsage>().Add(new AiUsage
            {
                Purpose = Cut(purpose, 60)!, Provider = provider, Model = Cut(model, 100), InputTokens = input,
                OutputTokens = output, Ok = ok, Error = Cut(error, 300), StaffId = staffId, Utc = Now,
            });
            await db.SaveChangesAsync(CancellationToken.None); // a cancelled request still used the tokens
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Couldn't record AI usage for {Purpose}", purpose);
        }
    }

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
