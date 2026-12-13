using System.Globalization;

namespace Kavanii.BackOffice.Api.Infrastructure;

/// <summary>
/// Australian formatting that works without ICU. The API runs with InvariantGlobalization, so
/// CultureInfo.GetCultureInfo("en-AU") throws there; this builds the same formats from the invariant
/// culture instead: "13 December 2026", "13/12/2026", "2:30 pm", "$1,234.50", "-$5.00".
/// </summary>
public static class AuCulture
{
    public static readonly CultureInfo Culture = Build();

    /// <summary>"13 December 2026".</summary>
    public static string Day(DateTime value) => value.ToString("d MMMM yyyy", Culture);

    /// <summary>"December 2026".</summary>
    public static string Month(DateTime value) => value.ToString("MMMM yyyy", Culture);

    private static CultureInfo Build()
    {
        var c = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        var n = c.NumberFormat;
        n.CurrencySymbol = "$";
        n.CurrencyPositivePattern = 0; // $n
        n.CurrencyNegativePattern = 1; // -$n
        var d = c.DateTimeFormat;
        d.ShortDatePattern = "d/MM/yyyy";
        d.LongDatePattern = "dddd, d MMMM yyyy";
        d.ShortTimePattern = "h:mm tt";
        d.LongTimePattern = "h:mm:ss tt";
        d.AMDesignator = "am";
        d.PMDesignator = "pm";
        d.FirstDayOfWeek = DayOfWeek.Monday;
        return CultureInfo.ReadOnly(c);
    }
}
