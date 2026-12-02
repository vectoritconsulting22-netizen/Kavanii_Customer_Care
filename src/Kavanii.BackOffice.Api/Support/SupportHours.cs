using System.Globalization;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Support;

public sealed record SupportHoursDto(string TimeZone, string Days, string Opens, string Closes, string Text);

/// <summary>
/// Support hours from <c>Support:Hours</c>, written like "Mon-Fri 08:00-18:00 Australia/Sydney" (the default). Days are a
/// range or a list ("Mon-Fri", "Mon,Wed,Fri"); the time zone is an IANA name.
/// </summary>
public sealed partial class SupportHours
{
    public const string ConfigKey = "Support:Hours";
    public const string Default = "Mon-Fri 08:00-18:00 Australia/Sydney";

    private static readonly string[] DayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
    private static readonly string[] LongDayNames =
        ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    public required HashSet<DayOfWeek> Days { get; init; }
    public required TimeOnly Opens { get; init; }
    public required TimeOnly Closes { get; init; }
    public required string TimeZoneId { get; init; }
    public required TimeZoneInfo Zone { get; init; }
    public required string DaysText { get; init; }

    public static SupportHours From(IConfiguration configuration) =>
        TryParse(configuration[ConfigKey], out var hours) ? hours! : Parse(Default);

    public static SupportHours Parse(string text) =>
        TryParse(text, out var hours) ? hours! : throw new FormatException("Support hours aren't in the form \"Mon-Fri 08:00-18:00 Australia/Sydney\".");

    public static bool TryParse(string? text, out SupportHours? hours)
    {
        hours = null;
        var m = Shape().Match((text ?? "").Trim());
        if (!m.Success) return false;

        var days = new HashSet<DayOfWeek>();
        foreach (var part in m.Groups["days"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var range = part.Split('-', StringSplitOptions.TrimEntries);
            var start = DayIndex(range[0]);
            var end = range.Length > 1 ? DayIndex(range[1]) : start;
            if (start < 0 || end < 0) return false;
            for (var d = start; ; d = (d + 1) % 7)
            {
                days.Add((DayOfWeek)d);
                if (d == end) break;
            }
        }

        // "24:00" closes at the end of the day.
        var closesText = m.Groups["closes"].Value;
        var closes = TimeOnly.MaxValue;
        if (!TimeOnly.TryParseExact(m.Groups["opens"].Value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var opens) ||
            (closesText != "24:00" &&
             !TimeOnly.TryParseExact(closesText, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out closes)) ||
            closes <= opens)
            return false;

        var zoneId = m.Groups["zone"].Value;
        var zone = FindZone(zoneId);
        if (zone is null) return false;

        hours = new SupportHours
        {
            Days = days, Opens = opens, Closes = closes, TimeZoneId = zoneId, Zone = zone,
            DaysText = m.Groups["days"].Value,
        };
        return true;
    }

    /// <summary>
    /// IANA name first; Windows without ICU (invariant globalisation) needs the Windows name. Use this everywhere a
    /// time zone is looked up by name.
    /// </summary>
    internal static TimeZoneInfo? FindZone(string id)
    {
        foreach (var candidate in new[] { id, WindowsName(id) })
        {
            if (candidate is null) continue;
            try { return TimeZoneInfo.FindSystemTimeZoneById(candidate); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return null;
    }

    private static string? WindowsName(string iana) => iana switch
    {
        "Australia/Sydney" or "Australia/Melbourne" or "Australia/Canberra" => "AUS Eastern Standard Time",
        "Australia/Brisbane" => "E. Australia Standard Time",
        "Australia/Adelaide" => "Cen. Australia Standard Time",
        "Australia/Darwin" => "AUS Central Standard Time",
        "Australia/Perth" => "W. Australia Standard Time",
        "Australia/Hobart" => "Tasmania Standard Time",
        "UTC" or "Etc/UTC" => "UTC",
        _ => TimeZoneInfo.TryConvertIanaIdToWindowsId(iana, out var w) ? w : null,
    };

    private static int DayIndex(string name) =>
        Array.FindIndex(DayNames, d => name.StartsWith(d, StringComparison.OrdinalIgnoreCase));

    public bool IsOpen(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);
        var time = TimeOnly.FromDateTime(local);
        return Days.Contains(local.DayOfWeek) && time >= Opens && time < Closes;
    }

    /// <summary>The next opening time after <paramref name="utc"/>, or null when open now.</summary>
    public DateTime? NextOpenUtc(DateTime utc)
    {
        if (IsOpen(utc) || Days.Count == 0) return null;
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);
        for (var i = 0; i <= 7; i++)
        {
            var day = local.Date.AddDays(i);
            if (!Days.Contains(day.DayOfWeek)) continue;
            var opening = day + Opens.ToTimeSpan();
            if (opening <= local) continue;
            return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(opening, DateTimeKind.Unspecified), Zone);
        }
        return null;
    }

    public SupportHoursDto ToDto() => new(TimeZoneId, DaysText, Opens.ToString("HH:mm"), ClosesText, Describe());

    private string ClosesText => Closes == TimeOnly.MaxValue ? "24:00" : Closes.ToString("HH:mm");

    /// <summary>"Monday to Friday, 8 am to 6 pm (Sydney time)".</summary>
    public string Describe()
    {
        var ordered = Enumerable.Range(1, 7).Select(i => (DayOfWeek)(i % 7)).Where(Days.Contains).ToList();
        string days;
        var contiguous = ordered.Count > 2 &&
                         ordered.Zip(ordered.Skip(1)).All(p => ((int)p.First + 1) % 7 == (int)p.Second);
        if (ordered.Count == 7) days = "Every day";
        else if (contiguous) days = $"{LongDayNames[(int)ordered[0]]} to {LongDayNames[(int)ordered[^1]]}";
        else days = string.Join(", ", ordered.Select(d => LongDayNames[(int)d]));
        var place = TimeZoneId.Contains('/') ? TimeZoneId[(TimeZoneId.LastIndexOf('/') + 1)..].Replace('_', ' ') : TimeZoneId;
        return Opens == TimeOnly.MinValue && Closes == TimeOnly.MaxValue
            ? $"{days}, all day ({place} time)"
            : $"{days}, {Clock(Opens)} to {Clock(Closes)} ({place} time)";
    }

    private static string Clock(TimeOnly t)
    {
        if (t == TimeOnly.MaxValue) return "midnight";
        var hour = t.Hour % 12 == 0 ? 12 : t.Hour % 12;
        var suffix = t.Hour < 12 ? "am" : "pm";
        return t.Minute == 0 ? $"{hour} {suffix}" : $"{hour}:{t.Minute:00} {suffix}";
    }

    [GeneratedRegex(@"^(?<days>[A-Za-z,\- ]+?)\s+(?<opens>\d{2}:\d{2})\s*-\s*(?<closes>\d{2}:\d{2})\s+(?<zone>[A-Za-z_/+\-0-9]+)$")]
    private static partial Regex Shape();
}
