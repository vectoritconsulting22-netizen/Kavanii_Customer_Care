using System.Globalization;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Referrals;

/// <summary>
/// The program's settings, kept in <see cref="BillingSetting"/> under Referral:* keys. Only the Platform owner changes
/// them (prices and promotions permission). Amounts are before GST: a discount lowers the price before GST is added (D3).
/// </summary>
public sealed record ReferralSettings(bool Enabled, long ReferrerRewardCents, long ReferredRewardCents, int DaysToWait,
    int YearlyCap, string LinkBase)
{
    public const string EnabledKey = "Referral:Enabled";
    public const string ReferrerKey = "Referral:ReferrerRewardCents";
    public const string ReferredKey = "Referral:ReferredRewardCents";
    public const string DaysKey = "Referral:DaysToWait";
    public const string CapKey = "Referral:YearlyCap";
    public const string LinkBaseKey = "Referral:LinkBase";

    /// <summary>On; A$100 off each side; 30 days after the first paid invoice; 10 rewarded referrals a year (D1, D2, D5).</summary>
    public static readonly ReferralSettings Defaults = new(true, 10_000, 10_000, 30, 10, "https://kavanii.com.au/?ref=");

    public const long MaxRewardCents = 100_000;
    public const int MaxDays = 365;
    public const int MaxCap = 1000;

    public string LinkFor(string code) => LinkBase + Uri.EscapeDataString(code);

    public static async Task<ReferralSettings> ReadAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var keys = new[] { EnabledKey, ReferrerKey, ReferredKey, DaysKey, CapKey, LinkBaseKey };
        var rows = await db.BillingSettings.AsNoTracking().Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        string? Get(string key) => rows.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
        long Long(string key, long fallback) => long.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        int Int(string key, int fallback) => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        var d = Defaults;
        return new ReferralSettings(
            Get(EnabledKey) is { } on ? on == "true" : d.Enabled,
            Long(ReferrerKey, d.ReferrerRewardCents),
            Long(ReferredKey, d.ReferredRewardCents),
            Int(DaysKey, d.DaysToWait),
            Int(CapKey, d.YearlyCap),
            Get(LinkBaseKey) ?? d.LinkBase);
    }

    /// <summary>A plain message when something is out of range, otherwise null.</summary>
    public string? Check()
    {
        if (ReferrerRewardCents is < 0 or > MaxRewardCents || ReferredRewardCents is < 0 or > MaxRewardCents)
            return "Each reward must be between $0 and $1,000.";
        if (DaysToWait is < 0 or > MaxDays) return "The days to wait must be between 0 and 365.";
        if (YearlyCap is < 1 or > MaxCap) return "The yearly cap must be between 1 and 1,000 referrals.";
        if (!Uri.TryCreate(LinkBase, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || LinkBase.Length > 200)
            return "The link must start with https:// (for example https://kavanii.com.au/?ref=).";
        return null;
    }

    public async Task SaveAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var values = new Dictionary<string, string>
        {
            [EnabledKey] = Enabled ? "true" : "false",
            [ReferrerKey] = ReferrerRewardCents.ToString(CultureInfo.InvariantCulture),
            [ReferredKey] = ReferredRewardCents.ToString(CultureInfo.InvariantCulture),
            [DaysKey] = DaysToWait.ToString(CultureInfo.InvariantCulture),
            [CapKey] = YearlyCap.ToString(CultureInfo.InvariantCulture),
            [LinkBaseKey] = LinkBase,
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
