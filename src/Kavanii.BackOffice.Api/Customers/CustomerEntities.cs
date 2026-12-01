using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Customers;

/// <summary>
/// A business contact at a customer organisation (owner, practice manager, billing contact). Never a patient: the Back
/// Office holds no patient data. Archived instead of deleted.
/// </summary>
public sealed class CustomerContact
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The <see cref="Billing.BillingAccount"/> (customer organisation) it belongs to.</summary>
    public Guid AccountId { get; set; }

    public string Name { get; set; } = "";

    /// <summary>Lower case. Null when not known.</summary>
    public string? Email { get; set; }

    /// <summary>As staff typed it.</summary>
    public string? Phone { get; set; }

    /// <summary>Digits only, Australian numbers in national form (+61 412 345 678 is 0412345678), for lookup.</summary>
    public string? PhoneDigits { get; set; }

    /// <summary>One of <see cref="ContactRoles"/>.</summary>
    public string Role { get; set; } = ContactRoles.Other;

    /// <summary>At most one active primary contact per account (a unique filtered index backs this up).</summary>
    public bool IsPrimary { get; set; }

    public string? Notes { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public bool IsArchived { get; set; }
}

/// <summary>A staff note on a customer. Notes are added, never edited or deleted.</summary>
public sealed class CustomerNote
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid AccountId { get; set; }

    public Guid StaffId { get; set; }

    public string StaffName { get; set; } = "";

    public string Text { get; set; } = "";

    public DateTime CreatedUtc { get; set; }
}

public static class ContactRoles
{
    public const string Owner = "owner";
    public const string PracticeManager = "practice-manager";
    public const string Billing = "billing";
    public const string Other = "other";

    public static readonly string[] All = [Owner, PracticeManager, Billing, Other];

    public static bool IsValid(string? value) => value is Owner or PracticeManager or Billing or Other;

    public static string Label(string role) => role switch
    {
        Owner => "Owner",
        PracticeManager => "Practice manager",
        Billing => "Billing contact",
        _ => "Other",
    };
}

/// <summary>Phone numbers for lookup: digits only, with Australian +61 numbers turned into the 0 national form.</summary>
public static class PhoneNumbers
{
    /// <summary>"+61 412 345 678", "0061412345678" and "0412 345 678" all give "0412345678". Null when there are no digits.</summary>
    public static string? Normalise(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return null;
        var digits = new string(phone.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length == 0) return null;
        if (digits.StartsWith("0061")) digits = digits[2..];
        // 61 + 9 national digits (mobiles 4xx xxx xxx, landlines 2/3/7/8 x xxxx xxxx): national form with a leading 0.
        if (digits.Length == 11 && digits.StartsWith("61")) digits = "0" + digits[2..];
        // "+61 (0)4..." typed with the trunk zero.
        else if (digits.Length == 12 && digits.StartsWith("610")) digits = digits[2..];
        return digits;
    }
}

public sealed class CustomerContactConfiguration : IEntityTypeConfiguration<CustomerContact>
{
    public void Configure(EntityTypeBuilder<CustomerContact> e)
    {
        e.ToTable("CustomerContact");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(200).IsRequired();
        e.Property(x => x.Email).HasMaxLength(254);
        e.Property(x => x.Phone).HasMaxLength(40);
        e.Property(x => x.PhoneDigits).HasMaxLength(20);
        e.Property(x => x.Role).HasMaxLength(32).IsRequired();
        e.Property(x => x.Notes).HasMaxLength(1000);
        e.HasIndex(x => x.AccountId);
        e.HasIndex(x => x.PhoneDigits);
        e.HasIndex(x => x.Email);
        // One primary per account. TRUE works in both PostgreSQL and SQLite (3.23+).
        e.HasIndex(x => x.AccountId, "IX_CustomerContact_OnePrimary").IsUnique().HasFilter("\"IsPrimary\" = TRUE");
    }
}

public sealed class CustomerNoteConfiguration : IEntityTypeConfiguration<CustomerNote>
{
    public void Configure(EntityTypeBuilder<CustomerNote> e)
    {
        e.ToTable("CustomerNote");
        e.HasKey(x => x.Id);
        e.Property(x => x.StaffName).HasMaxLength(200).IsRequired();
        e.Property(x => x.Text).HasMaxLength(CustomerEndpoints.MaxNote).IsRequired();
        e.HasIndex(x => new { x.AccountId, x.CreatedUtc });
    }
}
