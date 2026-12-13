namespace Kavanii.BackOffice.Api.Billing;

/// <summary>
/// Trial end dates (defect 84). The Back Office keeps a trial's end as the exact moment (UTC). Kavanii and Zoho kept a trial's
/// last day as a bare date that means "to the end of that day": read as UTC midnight it ended trials at 11 am in Sydney on
/// their last day. A bare date is turned into the end of that day in Sydney instead.
/// </summary>
public static class TrialDates
{
    public static readonly TimeZoneInfo Zone = Support.SupportHours.FindZone("Australia/Sydney") ?? TimeZoneInfo.Utc;

    /// <summary>Midnight at the end of <paramref name="day"/> in Sydney, as UTC.</summary>
    public static DateTime EndOfDay(DateTime day) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(day.Date.AddDays(1), DateTimeKind.Unspecified), Zone);

    /// <summary>
    /// A trial end read from Kavanii (or Zoho) as the exact UTC moment. A value marked UTC is already exact (Kavanii sends
    /// one since defect 84). An unmarked midnight is a last-day date from an older Kavanii or Zoho: the end of that day.
    /// Any other unmarked time is taken as UTC.
    /// </summary>
    public static DateTime FromKavanii(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ when value.TimeOfDay == TimeSpan.Zero => EndOfDay(value),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    /// <summary>
    /// The trial end staff chose. A date picked on the page arrives as midnight: the practice keeps access to the end of that
    /// day in Sydney. A time other than midnight is kept as it is.
    /// </summary>
    public static DateTime FromStaffChoice(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return utc.TimeOfDay == TimeSpan.Zero ? EndOfDay(utc) : utc;
    }
}
