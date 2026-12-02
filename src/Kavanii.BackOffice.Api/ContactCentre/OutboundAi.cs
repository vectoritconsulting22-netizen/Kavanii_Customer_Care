using System.Globalization;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.ContactCentre;

/// <summary>What is recorded about calling this person.</summary>
public sealed record ConsentFacts(bool Consent, DateTime? ConsentUtc, string? Source, bool DoNotCall);

/// <summary>
/// Where consent and the Do Not Call flag come from. The default reads <see cref="CallConsent"/> by phone number; the
/// Marketing module may register one that reads its leads' CallConsent and DoNotCall instead.
/// </summary>
public interface IOutboundConsentSource
{
    Task<ConsentFacts?> GetAsync(string? relatedType, string? relatedId, string phoneDigits, CancellationToken ct);
}

public sealed class CallConsentSource(BackOfficeDbContext db) : IOutboundConsentSource
{
    public async Task<ConsentFacts?> GetAsync(string? relatedType, string? relatedId, string phoneDigits, CancellationToken ct)
    {
        var row = await db.Set<CallConsent>().AsNoTracking().FirstOrDefaultAsync(c => c.PhoneDigits == phoneDigits, ct);
        return row is null ? null : new ConsentFacts(row.Consent, row.ConsentUtc, row.ConsentSource, row.DoNotCall);
    }
}

public sealed record GateResult(bool Allowed, IReadOnlyList<string> Reasons, IReadOnlyList<string> TimeZones);

/// <summary>
/// The compliance gate for outbound AI sales calls. It refuses unless every check passes:
///
/// - The switch <c>ContactCentre:AiOutboundEnabled</c> is on (default off).
/// - Consent to be called is recorded (when and how), and the number isn't flagged Do Not Call. Under the Do Not Call
///   Register Act 2006, telemarketing calls to a registered number need the person's consent; this gate goes further and
///   requires recorded consent for every AI call.
/// - The time where the person is: the Telecommunications (Telemarketing and Research Calls) Industry Standard 2017
///   allows telemarketing calls only 9am to 8pm Monday to Friday and 9am to 5pm Saturday, never on Sunday or a national
///   public holiday (listed in <c>ContactCentre:PublicHolidays</c>). The callee's time zone comes from the request, else
///   from the area code (02 NSW/ACT, 03 VIC/TAS, 07 QLD, 08 SA/NT/WA). For a mobile or unknown number the time must be
///   allowed in every mainland and Tasmanian time zone.
///
/// The Standard also requires the caller to identify the business and the call's purpose at the start, and the AI must say
/// it's an AI (see <see cref="OpeningLine"/>), and to give a way to opt out (press 2 records Do Not Call).
/// </summary>
public static class OutboundAiGate
{
    public static readonly string[] AllZones =
    [
        "Australia/Sydney", "Australia/Melbourne", "Australia/Hobart", "Australia/Brisbane", "Australia/Adelaide",
        "Australia/Darwin", "Australia/Perth",
    ];

    public const string OpeningLine =
        "Hello, this is Kavanii's AI assistant, an automated caller, calling on behalf of Kavanii practice management " +
        "software about the enquiry you made with us.";

    public static IReadOnlyList<string> ZonesFor(string? e164, string? timeZone)
    {
        if (!string.IsNullOrWhiteSpace(timeZone)) return [timeZone.Trim()];
        var national = PhoneNumbers.Normalise(e164) ?? "";
        return national.Length == 10 ? national[..2] switch
        {
            "02" => ["Australia/Sydney"],
            "03" => ["Australia/Melbourne", "Australia/Hobart"],
            "07" => ["Australia/Brisbane"],
            "08" => ["Australia/Adelaide", "Australia/Darwin", "Australia/Perth"],
            _ => AllZones,
        } : AllZones;
    }

    /// <summary>Weekdays 9am to 8pm, Saturday 9am to 5pm, local time; never Sunday or a listed public holiday.</summary>
    public static bool PermittedAt(DateTime localTime, IReadOnlySet<DateOnly> holidays)
    {
        if (holidays.Contains(DateOnly.FromDateTime(localTime))) return false;
        var t = TimeOnly.FromDateTime(localTime);
        return localTime.DayOfWeek switch
        {
            DayOfWeek.Sunday => false,
            DayOfWeek.Saturday => t >= new TimeOnly(9, 0) && t < new TimeOnly(17, 0),
            _ => t >= new TimeOnly(9, 0) && t < new TimeOnly(20, 0),
        };
    }

    public static IReadOnlySet<DateOnly> Holidays(string? list) =>
        (list ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(d => DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var x) ? (DateOnly?)x : null)
            .Where(d => d is not null).Select(d => d!.Value).ToHashSet();

    public static GateResult Check(bool enabled, ConsentFacts? consent, string? e164, string? timeZone, DateTime nowUtc,
        IReadOnlySet<DateOnly> holidays)
    {
        var reasons = new List<string>();
        if (!enabled) reasons.Add("Outbound AI calling is switched off (ContactCentre:AiOutboundEnabled).");
        if (e164 is null) reasons.Add("That phone number doesn't look right.");
        if (consent is null || !consent.Consent || consent.ConsentUtc is null)
            reasons.Add("No recorded consent to be called.");
        if (consent?.DoNotCall == true) reasons.Add("This number is flagged Do Not Call.");

        var zones = ZonesFor(e164, timeZone);
        foreach (var zone in zones)
        {
            var found = Support.SupportHours.FindZone(zone);
            if (found is null)
            {
                reasons.Add($"Unknown time zone {zone}.");
                continue;
            }
            var tz = found;
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), tz);
            if (!PermittedAt(local, holidays))
            {
                reasons.Add("Outside permitted calling hours where the person is (9am to 8pm weekdays, 9am to 5pm " +
                            "Saturday, not Sunday or public holidays).");
                break;
            }
        }
        return new GateResult(reasons.Count == 0, reasons, zones);
    }
}
