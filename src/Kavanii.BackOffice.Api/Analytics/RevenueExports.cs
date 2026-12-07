using System.Globalization;
using System.Net;
using System.Text;

namespace Kavanii.BackOffice.Api.Analytics;

/// <summary>Revenue analytics as CSV, Excel and a printable HTML report (print to PDF from the browser).</summary>
public static class RevenueExports
{
    private static readonly CultureInfo Au = CultureInfo.GetCultureInfo("en-AU");

    public static string Dollars(long cents) => (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    public static string Money(long? cents) =>
        cents is { } c ? (c < 0 ? "-" : "") + "$" + (Math.Abs(c) / 100m).ToString("#,##0.00", Au) : "Not enough data";

    public static string Pct(decimal? value) =>
        value is { } v ? v.ToString("0.0", CultureInfo.InvariantCulture) + "%" : "Not enough data";

    private static readonly string[] MonthHeader =
    [
        "Month", "Opening MRR ($)", "New ($)", "Expansion ($)", "Contraction ($)", "Churned ($)", "Reactivation ($)",
        "Closing MRR ($)", "Net change ($)", "Customers at start", "Customers at end", "New customers", "Churned customers",
        "Reactivated customers", "Refunds ($)", "Still running",
    ];

    private static object?[] MonthRow(MonthFigures m) =>
    [
        m.Month, m.OpeningMrrCents / 100m, m.NewMrrCents / 100m, m.ExpansionMrrCents / 100m, m.ContractionMrrCents / 100m,
        m.ChurnedMrrCents / 100m, m.ReactivationMrrCents / 100m, m.ClosingMrrCents / 100m, m.NetNewMrrCents / 100m,
        m.CustomersStart, m.CustomersEnd, m.NewCustomers, m.ChurnedCustomers, m.ReactivatedCustomers, m.RefundsCents / 100m,
        m.Provisional ? "yes" : "no",
    ];

    /// <summary>The headline numbers as label / value pairs, for this period and (when asked) the comparison.</summary>
    public static List<(string Label, string Value, string? Compare)> Headlines(RevenueSummaryDto s)
    {
        var p = s.Period;
        var c = s.Comparison;
        return
        [
            ("Period", $"{p.From} to {p.To}", c is null ? null : $"{c.From} to {c.To}"),
            ("MRR at the start", Money(p.OpeningMrrCents), c is null ? null : Money(c.OpeningMrrCents)),
            ("MRR at the end", Money(p.ClosingMrrCents), c is null ? null : Money(c.ClosingMrrCents)),
            ("ARR at the end", Money(p.ArrCents), c is null ? null : Money(c.ArrCents)),
            ("MRR growth", Pct(p.MrrGrowthPercent), c is null ? null : Pct(c.MrrGrowthPercent)),
            ("New MRR", Money(p.NewMrrCents), c is null ? null : Money(c.NewMrrCents)),
            ("Expansion MRR", Money(p.ExpansionMrrCents), c is null ? null : Money(c.ExpansionMrrCents)),
            ("Contraction MRR", Money(p.ContractionMrrCents), c is null ? null : Money(c.ContractionMrrCents)),
            ("Churned MRR", Money(p.ChurnedMrrCents), c is null ? null : Money(c.ChurnedMrrCents)),
            ("Reactivation MRR", Money(p.ReactivationMrrCents), c is null ? null : Money(c.ReactivationMrrCents)),
            ("Net new MRR", Money(p.NetNewMrrCents), c is null ? null : Money(c.NetNewMrrCents)),
            ("Net revenue retention (NRR)", Pct(p.NrrPercent), c is null ? null : Pct(c.NrrPercent)),
            ("Gross revenue retention (GRR)", Pct(p.GrrPercent), c is null ? null : Pct(c.GrrPercent)),
            ("ARPA", Money(p.ArpaCents), c is null ? null : Money(c.ArpaCents)),
            ("Customer churn (monthly)", Pct(p.CustomerChurnPercent), c is null ? null : Pct(c.CustomerChurnPercent)),
            ("Revenue churn (monthly)", Pct(p.RevenueChurnPercent), c is null ? null : Pct(c.RevenueChurnPercent)),
            ("Lifetime value (LTV)", Money(p.LtvCents), c is null ? null : Money(c.LtvCents)),
            ("Gross margin used", Pct(p.GrossMarginPercent), c is null ? null : Pct(c.GrossMarginPercent)),
            ("Paying customers at the start", p.CustomersStart.ToString(Au), c?.CustomersStart.ToString(Au)),
            ("Paying customers at the end", p.CustomersEnd.ToString(Au), c?.CustomersEnd.ToString(Au)),
            ("New customers", p.NewCustomers.ToString(Au), c?.NewCustomers.ToString(Au)),
            ("Churned customers", p.ChurnedCustomers.ToString(Au), c?.ChurnedCustomers.ToString(Au)),
            ("Refunds and credit notes", Money(p.RefundsCents), c is null ? null : Money(c.RefundsCents)),
        ];
    }

    public static string Csv(RevenueSummaryDto s)
    {
        var sb = new StringBuilder();
        void Line(IEnumerable<object?> cells) =>
            sb.Append(string.Join(',', cells.Select(Cell))).Append("\r\n");

        Line(["Kavanii revenue analytics", $"{s.From} to {s.To}", $"Made {s.GeneratedUtc:yyyy-MM-dd HH:mm} UTC", "Amounts ex GST"]);
        sb.Append("\r\n");
        Line(MonthHeader);
        foreach (var m in s.Months) Line(MonthRow(m));
        sb.Append("\r\n");
        Line(s.Comparison is null ? ["Measure", "This period"] : ["Measure", "This period", s.CompareLabel ?? "Comparison"]);
        foreach (var (label, value, compare) in Headlines(s))
            Line(compare is null ? [label, value] : [label, value, compare]);
        sb.Append("\r\n");
        Line(["Trial cohort", "Trials started", "Converted", "Still on trial", "Not converted", "Conversion %", "Of decided %", "Median days to convert"]);
        foreach (var c in s.Cohorts)
            Line([c.Month, c.Started, c.Converted, c.StillOnTrial, c.NotConverted, c.ConversionPercent, c.DecidedConversionPercent, c.MedianDaysToConvert]);
        sb.Append("\r\n");
        Line(["How each number is worked out"]);
        foreach (var m in s.Methods) Line([m.Name, m.Text]);
        foreach (var n in s.Notes) Line(["Note", n]);
        return sb.ToString();
    }

    public static byte[] Xlsx(RevenueSummaryDto s)
    {
        var months = new List<IReadOnlyList<object?>> { MonthHeader };
        months.AddRange(s.Months.Select(MonthRow));

        var summary = new List<IReadOnlyList<object?>>
        {
            s.Comparison is null ? ["Measure", "This period"] : ["Measure", "This period", s.CompareLabel ?? "Comparison"],
        };
        summary.AddRange(Headlines(s).Select(h => h.Compare is null
            ? (IReadOnlyList<object?>)[h.Label, h.Value]
            : [h.Label, h.Value, h.Compare]));

        var cohorts = new List<IReadOnlyList<object?>>
        {
            new object?[] { "Trial cohort", "Trials started", "Converted", "Still on trial", "Not converted", "Conversion %", "Of decided %", "Median days to convert" },
        };
        cohorts.AddRange(s.Cohorts.Select(c => (IReadOnlyList<object?>)
            [c.Month, c.Started, c.Converted, c.StillOnTrial, c.NotConverted, c.ConversionPercent, c.DecidedConversionPercent, c.MedianDaysToConvert]));

        var methods = new List<IReadOnlyList<object?>> { new object?[] { "Number", "How it's worked out" } };
        methods.AddRange(s.Methods.Select(m => (IReadOnlyList<object?>)[m.Name, m.Text]));
        methods.AddRange(s.Notes.Select(n => (IReadOnlyList<object?>)["Note", n]));

        return XlsxWriter.Write([
            new XlsxSheet("Months", months), new XlsxSheet("Summary", summary), new XlsxSheet("Trial cohorts", cohorts),
            new XlsxSheet("Methods", methods),
        ]);
    }

    /// <summary>A plain page made for printing (or saving as PDF from the browser's Print). No scripts.</summary>
    public static string Html(RevenueSummaryDto s)
    {
        static string E(string? v) => WebUtility.HtmlEncode(v ?? "");
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"en-AU\"><head><meta charset=\"utf-8\"><title>Revenue analytics ")
            .Append(E(s.From)).Append(" to ").Append(E(s.To)).Append("</title><style>")
            .Append("body{font-family:Arial,Helvetica,sans-serif;color:#1d2433;margin:24px;font-size:13px}")
            .Append("h1{font-size:20px;margin:0 0 4px}h2{font-size:15px;margin:24px 0 8px}")
            .Append("table{border-collapse:collapse;width:100%;margin-bottom:8px}th,td{border:1px solid #d5d9e2;padding:4px 6px;text-align:right}")
            .Append("th:first-child,td:first-child{text-align:left}th{background:#f1f3f7}.muted{color:#5b6478}")
            .Append("dl{display:grid;grid-template-columns:220px 1fr;gap:4px 12px}dt{font-weight:bold}")
            .Append("@media print{.noprint{display:none}body{margin:0}}</style></head><body>");
        sb.Append("<h1>Kavanii revenue analytics</h1><p class=\"muted\">")
            .Append(E($"{s.From} to {s.To}. Amounts are before GST. Made {s.GeneratedUtc:d MMM yyyy HH:mm} UTC."))
            .Append("</p><p class=\"noprint muted\">To save as PDF, use your browser's Print and choose \"Save as PDF\".</p>");

        sb.Append("<h2>Summary</h2><table><thead><tr><th>Measure</th><th>This period</th>");
        if (s.Comparison is not null) sb.Append("<th>").Append(E(s.CompareLabel)).Append("</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var (label, value, compare) in Headlines(s))
        {
            sb.Append("<tr><td>").Append(E(label)).Append("</td><td>").Append(E(value)).Append("</td>");
            if (s.Comparison is not null) sb.Append("<td>").Append(E(compare)).Append("</td>");
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table>");

        sb.Append("<h2>Month by month</h2><table><thead><tr>");
        foreach (var h in new[] { "Month", "Opening", "New", "Expansion", "Contraction", "Churned", "Reactivation", "Closing", "Customers", "Refunds" })
            sb.Append("<th>").Append(E(h)).Append("</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var m in s.Months)
            sb.Append("<tr><td>").Append(E(m.Name + (m.Provisional ? " (so far)" : ""))).Append("</td>")
                .Append(Td(m.OpeningMrrCents)).Append(Td(m.NewMrrCents)).Append(Td(m.ExpansionMrrCents))
                .Append(Td(-m.ContractionMrrCents)).Append(Td(-m.ChurnedMrrCents)).Append(Td(m.ReactivationMrrCents))
                .Append(Td(m.ClosingMrrCents)).Append("<td>").Append(m.CustomersEnd).Append("</td>")
                .Append(Td(m.RefundsCents)).Append("</tr>");
        sb.Append("</tbody></table>");

        sb.Append("<h2>Trial conversion by start month</h2><table><thead><tr><th>Started in</th><th>Trials</th><th>Converted</th>" +
                  "<th>Still on trial</th><th>Conversion</th><th>Of decided</th></tr></thead><tbody>");
        foreach (var c in s.Cohorts)
            sb.Append("<tr><td>").Append(E(c.Name)).Append("</td><td>").Append(c.Started).Append("</td><td>")
                .Append(c.Converted).Append("</td><td>").Append(c.StillOnTrial).Append("</td><td>")
                .Append(E(Pct(c.ConversionPercent))).Append("</td><td>").Append(E(Pct(c.DecidedConversionPercent)))
                .Append("</td></tr>");
        if (s.Cohorts.Count == 0) sb.Append("<tr><td colspan=\"6\">No trials started in this period.</td></tr>");
        sb.Append("</tbody></table>");

        sb.Append("<h2>How each number is worked out</h2><dl>");
        foreach (var m in s.Methods) sb.Append("<dt>").Append(E(m.Name)).Append("</dt><dd>").Append(E(m.Text)).Append("</dd>");
        sb.Append("</dl>");
        if (s.Notes.Count > 0)
        {
            sb.Append("<h2>Notes</h2><ul>");
            foreach (var n in s.Notes) sb.Append("<li>").Append(E(n)).Append("</li>");
            sb.Append("</ul>");
        }
        return sb.Append("</body></html>").ToString();

        static string Td(long cents) => "<td>" + WebUtility.HtmlEncode(Money(cents)) + "</td>";
    }

    /// <summary>A CSV cell: quoted when needed, and text that a spreadsheet would run as a formula is made plain text.</summary>
    internal static string Cell(object? value)
    {
        switch (value)
        {
            case null: return "";
            case int or long or double or float: return Convert.ToString(value, CultureInfo.InvariantCulture)!;
            case decimal d: return d.ToString(CultureInfo.InvariantCulture);
        }
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r') text = "'" + text;
        return text.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }
}
