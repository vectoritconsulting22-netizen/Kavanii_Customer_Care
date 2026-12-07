using System.Globalization;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>
/// Billing settings for money operations, kept in <see cref="BillingSetting"/>: the approval limit (decision D16), what a
/// credit is worth when weighing a credit adjustment against it, the reminder days and the accounting codes for the
/// export.
/// </summary>
public sealed record MoneySettings(
    long ApprovalThresholdCents,
    int AiCreditCents,
    int SmsCreditCents,
    IReadOnlyList<int> ReminderDays,
    string AccountCodeSubscription,
    string AccountCodeCredits,
    string AccountCodeOneOff)
{
    public const string ThresholdKey = "Money:ApprovalThresholdCents";
    public const string AiCreditKey = "Money:AiCreditCents";
    public const string SmsCreditKey = "Money:SmsCreditCents";
    public const string ReminderDaysKey = "Money:ReminderDays";
    public const string AccountCodeSubscriptionKey = "Money:AccountCode:Subscription";
    public const string AccountCodeCreditsKey = "Money:AccountCode:Credits";
    public const string AccountCodeOneOffKey = "Money:AccountCode:OneOff";

    /// <summary>AUD $200; 2 cents an AI credit, 19 cents an SMS credit; reminders 1, 7 and 14 days overdue; Xero code 200.</summary>
    public static readonly MoneySettings Defaults = new(20_000, 2, 19, [1, 7, 14], "200", "200", "200");

    public const long MaxThresholdCents = 10_000_000;
    public const int MaxCreditCents = 10_000;
    public const int MaxReminderSteps = 6;
    public const int MaxReminderDay = 365;

    public int CreditCents(string creditType) => creditType == "sms" ? SmsCreditCents : AiCreditCents;

    public string AccountCodeFor(string kind) => kind switch
    {
        InvoiceKinds.Credits => AccountCodeCredits,
        InvoiceKinds.OneOff => AccountCodeOneOff,
        _ => AccountCodeSubscription,
    };

    /// <summary>True when the amount is over the limit, so a second person must approve it.</summary>
    public bool NeedsApproval(long amountCents) => amountCents > ApprovalThresholdCents;

    public static async Task<MoneySettings> ReadAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var keys = new[] { ThresholdKey, AiCreditKey, SmsCreditKey, ReminderDaysKey, AccountCodeSubscriptionKey, AccountCodeCreditsKey, AccountCodeOneOffKey };
        var rows = await db.BillingSettings.AsNoTracking().Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        string? Get(string key) => rows.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
        long Long(string key, long fallback) => long.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        int Int(string key, int fallback) => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        var d = Defaults;
        return new MoneySettings(
            Long(ThresholdKey, d.ApprovalThresholdCents),
            Int(AiCreditKey, d.AiCreditCents),
            Int(SmsCreditKey, d.SmsCreditCents),
            ParseDays(Get(ReminderDaysKey)) ?? d.ReminderDays,
            Get(AccountCodeSubscriptionKey) ?? d.AccountCodeSubscription,
            Get(AccountCodeCreditsKey) ?? d.AccountCodeCredits,
            Get(AccountCodeOneOffKey) ?? d.AccountCodeOneOff);
    }

    /// <summary>"1, 7, 14" to [1, 7, 14] (sorted, no repeats); null when it isn't a valid list.</summary>
    public static IReadOnlyList<int>? ParseDays(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var days = new List<int>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var day)) return null;
            days.Add(day);
        }
        return days.Distinct().Order().ToList();
    }

    /// <summary>A plain message when something is out of range, otherwise null.</summary>
    public string? Check()
    {
        if (ApprovalThresholdCents is < 0 or > MaxThresholdCents)
            return "The approval limit must be between $0 and $100,000.";
        if (AiCreditCents is < 1 or > MaxCreditCents || SmsCreditCents is < 1 or > MaxCreditCents)
            return "A credit must be worth between 1 cent and $100.";
        if (ReminderDays.Count > MaxReminderSteps)
            return $"Use up to {MaxReminderSteps} reminder days.";
        if (ReminderDays.Any(d => d is < 1 or > MaxReminderDay))
            return "Reminder days must be between 1 and 365 days overdue.";
        foreach (var code in new[] { AccountCodeSubscription, AccountCodeCredits, AccountCodeOneOff })
            if (code.Length is 0 or > 10 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.'))
                return "Account codes are 1 to 10 letters or numbers, as in Xero's chart of accounts.";
        return null;
    }

    public async Task SaveAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var values = new Dictionary<string, string>
        {
            [ThresholdKey] = ApprovalThresholdCents.ToString(CultureInfo.InvariantCulture),
            [AiCreditKey] = AiCreditCents.ToString(CultureInfo.InvariantCulture),
            [SmsCreditKey] = SmsCreditCents.ToString(CultureInfo.InvariantCulture),
            [ReminderDaysKey] = string.Join(",", ReminderDays),
            [AccountCodeSubscriptionKey] = AccountCodeSubscription,
            [AccountCodeCreditsKey] = AccountCodeCredits,
            [AccountCodeOneOffKey] = AccountCodeOneOff,
        };
        var keys = values.Keys.ToArray();
        var rows = await db.BillingSettings.Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, ct);
        foreach (var (key, value) in values)
        {
            if (rows.TryGetValue(key, out var row))
            {
                if (row.Value == value) continue;
                row.Value = value;
                row.UpdatedUtc = now;
            }
            else db.BillingSettings.Add(new BillingSetting { Key = key, Value = value, UpdatedUtc = now });
        }
        await db.SaveChangesAsync(ct);
    }
}
