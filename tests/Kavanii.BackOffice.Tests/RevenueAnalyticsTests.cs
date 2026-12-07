using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Analytics;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Phase 6 revenue maths with no database: movements, history, retention rates, LTV and trial cohorts.</summary>
public sealed class RevenueMathTests
{
    private static readonly DateTime Jan = new(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(0, 0, false, MrrMovements.None)]
    [InlineData(0, 8500, false, MrrMovements.New)]
    [InlineData(0, 8500, true, MrrMovements.Reactivation)]
    [InlineData(8500, 0, false, MrrMovements.Churned)]
    [InlineData(8500, 13000, false, MrrMovements.Expansion)]
    [InlineData(13000, 8500, false, MrrMovements.Contraction)]
    [InlineData(8500, 8500, true, MrrMovements.None)]
    public void Each_change_in_MRR_is_one_movement(long previous, long current, bool paidBefore, string expected) =>
        Assert.Equal(expected, RevenueMath.Classify(previous, current, paidBefore));

    [Fact]
    public void History_gives_the_status_and_plan_at_any_time()
    {
        var a = new BillingAccount { Status = BillingStatuses.Cancelled, PlanCode = "KAV105", CreatedUtc = Jan };
        var changes = new List<SubscriptionChange>
        {
            new() { Field = SubscriptionChangeFields.Status, OldValue = null, NewValue = BillingStatuses.Active, ChangedUtc = Jan },
            new() { Field = SubscriptionChangeFields.Plan, OldValue = "KAV102", NewValue = "KAV105", ChangedUtc = Jan.AddMonths(2) },
            new() { Field = SubscriptionChangeFields.Status, OldValue = BillingStatuses.Active, NewValue = BillingStatuses.Cancelled, ChangedUtc = Jan.AddMonths(4) },
        };

        Assert.Equal((null, null), RevenueMath.StateAt(a, changes, Jan.AddDays(-1)));
        Assert.Equal((BillingStatuses.Active, "KAV102"), RevenueMath.StateAt(a, changes, Jan.AddMonths(1)));
        Assert.Equal((BillingStatuses.Active, "KAV105"), RevenueMath.StateAt(a, changes, Jan.AddMonths(3)));
        Assert.Equal((BillingStatuses.Cancelled, "KAV105"), RevenueMath.StateAt(a, changes, Jan.AddMonths(5)));
    }

    [Fact]
    public void Before_history_was_kept_the_account_dates_are_used()
    {
        // Paying now, first paid in March, created in January, no history: a trial before March, paying after.
        var a = new BillingAccount
        {
            Status = BillingStatuses.Active, PlanCode = "KAV102", CreatedUtc = Jan, FirstPaidUtc = Jan.AddMonths(2),
        };
        Assert.Equal(BillingStatuses.Trial, RevenueMath.StateAt(a, [], Jan.AddMonths(1)).Status);
        Assert.Equal(BillingStatuses.Active, RevenueMath.StateAt(a, [], Jan.AddMonths(3)).Status);

        // Cancelled in June: still paying in May.
        var gone = new BillingAccount
        {
            Status = BillingStatuses.Cancelled, PlanCode = "KAV102", CreatedUtc = Jan, CancelledUtc = Jan.AddMonths(5),
        };
        Assert.Equal(BillingStatuses.Active, RevenueMath.StateAt(gone, [], Jan.AddMonths(4)).Status);
        Assert.Equal(BillingStatuses.Cancelled, RevenueMath.StateAt(gone, [], Jan.AddMonths(6)).Status);
    }

    [Fact]
    public void Yearly_plans_count_a_twelfth_and_only_paying_statuses_count()
    {
        var plans = Plan.Seed.ToDictionary(p => p.Code);
        var monthly = new BillingAccount { Interval = BillingIntervals.Month };
        var yearly = new BillingAccount { Interval = BillingIntervals.Year };
        Assert.Equal(8500, RevenueMath.MrrAt(monthly, BillingStatuses.Active, "KAV102", plans, Jan));
        Assert.Equal(7083, RevenueMath.MrrAt(yearly, BillingStatuses.Active, "KAV102", plans, Jan)); // 85,000 / 12
        Assert.Equal(0, RevenueMath.MrrAt(monthly, BillingStatuses.Trial, "KAV102", plans, Jan));
        Assert.Equal(0, RevenueMath.MrrAt(monthly, BillingStatuses.Cancelled, "KAV102", plans, Jan));
        Assert.Equal(0, RevenueMath.MrrAt(monthly, BillingStatuses.Active, "NOPE", plans, Jan));
    }

    private static MrrSnapshot Row(Guid id, long previous, long current, string movement) => new()
    {
        AccountId = id, PreviousMrrCents = previous, MrrCents = current, Movement = movement,
        MovementCents = movement == MrrMovements.None ? 0 : current - previous,
    };

    private static MonthFigures Figures(MrrMonth t, string label) => new(label, label, t.OpeningMrrCents, t.NewMrrCents,
        t.ExpansionMrrCents, t.ContractionMrrCents, t.ChurnedMrrCents, t.ReactivationMrrCents, t.ClosingMrrCents,
        t.ClosingMrrCents - t.OpeningMrrCents, t.CustomersStart, t.CustomersEnd, t.NewCustomers, t.ChurnedCustomers,
        t.ReactivatedCustomers, 0, false);

    [Fact]
    public void Totals_add_up_each_movement_as_a_positive_amount()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), d = Guid.NewGuid(), e = Guid.NewGuid();
        var t = RevenueMath.Totals(new DateTime(2026, 3, 1), [
            Row(a, 0, 8500, MrrMovements.New),
            Row(b, 8500, 13000, MrrMovements.Expansion),
            Row(c, 13000, 8500, MrrMovements.Contraction),
            Row(d, 4000, 0, MrrMovements.Churned),
            Row(e, 0, 4000, MrrMovements.Reactivation),
        ]);
        Assert.Equal(25500, t.OpeningMrrCents);
        Assert.Equal(34000, t.ClosingMrrCents);
        Assert.Equal(8500, t.NewMrrCents);
        Assert.Equal(4500, t.ExpansionMrrCents);
        Assert.Equal(4500, t.ContractionMrrCents);
        Assert.Equal(4000, t.ChurnedMrrCents);
        Assert.Equal(4000, t.ReactivationMrrCents);
        Assert.Equal(3, t.CustomersStart);
        Assert.Equal(4, t.CustomersEnd);
        Assert.Equal(1, t.NewCustomers);
        Assert.Equal(1, t.ChurnedCustomers);
        Assert.Equal(1, t.ReactivatedCustomers);
        // Opening + movements = closing.
        Assert.Equal(t.ClosingMrrCents, t.OpeningMrrCents + t.NewMrrCents + t.ExpansionMrrCents + t.ReactivationMrrCents -
                                        t.ContractionMrrCents - t.ChurnedMrrCents);
    }

    [Fact]
    public void NRR_and_GRR_follow_only_the_customers_paying_at_the_start()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), late = Guid.NewGuid();
        // Month 1: a, b, c pay 10,000 each. Month 2: a grows to 15,000, c leaves, a new customer joins at 50,000.
        var m1Rows = new[] { Row(a, 10000, 10000, MrrMovements.None), Row(b, 10000, 10000, MrrMovements.None), Row(c, 10000, 10000, MrrMovements.None) };
        var m2Rows = new[]
        {
            Row(a, 10000, 15000, MrrMovements.Expansion), Row(b, 10000, 10000, MrrMovements.None),
            Row(c, 10000, 0, MrrMovements.Churned), Row(late, 0, 50000, MrrMovements.New),
        };
        var months = new[]
        {
            Figures(RevenueMath.Totals(new DateTime(2026, 1, 1), m1Rows), "2026-01"),
            Figures(RevenueMath.Totals(new DateTime(2026, 2, 1), m2Rows), "2026-02"),
        };

        var p = RevenueMath.Period(months, m1Rows, m2Rows, 80m);

        Assert.Equal(83.3m, p.NrrPercent);   // (15,000 + 10,000 + 0) / 30,000; the new customer doesn't count
        Assert.Equal(66.7m, p.GrrPercent);   // (10,000 + 10,000 + 0) / 30,000; growth is capped at the start amount
        Assert.Equal(16.7m, p.CustomerChurnPercent); // 1 lost over 3 + 3 customer-months
        Assert.Equal(16.7m, p.RevenueChurnPercent);  // 10,000 lost over 30,000 + 30,000
        Assert.Equal(25000, p.ArpaCents);    // 75,000 / 3
        Assert.Equal(120000, p.LtvCents);    // 25,000 x 80% / (1/6)
        Assert.Equal(75000 * 12, p.ArrCents);
        Assert.Equal(150m, p.MrrGrowthPercent);
        Assert.Equal(45000, p.NetNewMrrCents);
    }

    [Fact]
    public void Rates_are_empty_rather_than_made_up_when_there_is_nothing_to_divide_by()
    {
        var p = RevenueMath.Period([], [], [], 80m);
        Assert.Null(p.NrrPercent);
        Assert.Null(p.LtvCents);

        var id = Guid.NewGuid();
        var rows = new[] { Row(id, 0, 8500, MrrMovements.New) };
        var only = RevenueMath.Period([Figures(RevenueMath.Totals(new DateTime(2026, 1, 1), rows), "2026-01")], rows, rows, 80m);
        Assert.Null(only.NrrPercent);         // nobody was paying at the start
        Assert.Null(only.CustomerChurnPercent);
        Assert.Null(only.LtvCents);           // no churn yet, so no lifetime to work out
        Assert.Equal(8500, only.ArpaCents);
    }

    [Fact]
    public void Trial_cohorts_count_conversions_by_the_month_the_trial_started()
    {
        var jan = new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var feb = new DateTime(2026, 2, 10, 0, 0, 0, DateTimeKind.Utc);
        (BillingAccount, IReadOnlyList<SubscriptionChange>) Trial(DateTime started, string status, DateTime? paid = null) =>
            (new BillingAccount { TrialStartedUtc = started, CreatedUtc = started, Status = status, FirstPaidUtc = paid }, []);

        var cohorts = RevenueMath.Cohorts([
            Trial(jan, BillingStatuses.Active, jan.AddDays(10)),
            Trial(jan, BillingStatuses.Cancelled, jan.AddDays(20)),
            Trial(jan, BillingStatuses.TrialExpired),
            Trial(feb, BillingStatuses.Trial),
            (new BillingAccount { CreatedUtc = jan, Status = BillingStatuses.Active }, []), // never trialled
        ], new DateTime(2026, 1, 1), new DateTime(2026, 2, 1));

        Assert.Equal(2, cohorts.Count);
        var j = cohorts[0];
        Assert.Equal("2026-01", j.Month);
        Assert.Equal(3, j.Started);
        Assert.Equal(2, j.Converted); // the one who later cancelled still converted
        Assert.Equal(1, j.NotConverted);
        Assert.Equal(66.7m, j.ConversionPercent);
        Assert.Equal(15, j.MedianDaysToConvert);
        Assert.Equal(1, cohorts[1].StillOnTrial);
        Assert.Null(cohorts[1].DecidedConversionPercent);
    }

    [Fact]
    public void Months_are_Sydney_months()
    {
        // 1 Feb 2026 at 9am in Sydney is still 31 Jan in UTC.
        var utc = new DateTime(2026, 1, 31, 22, 0, 0, DateTimeKind.Utc);
        Assert.Equal("2026-02", RevenueMonths.Label(RevenueMonths.Of(utc)));
        Assert.True(RevenueMonths.TryParse("2026-07", out var m));
        Assert.Equal(new DateTime(2026, 7, 1), m);
        Assert.False(RevenueMonths.TryParse("July", out _));
        Assert.Equal(12, RevenueMonths.Count(new DateTime(2026, 1, 1), new DateTime(2026, 12, 1)));
    }

    [Fact]
    public void Csv_cells_can_not_start_a_formula()
    {
        Assert.Equal("'=HYPERLINK(1)", RevenueExports.Cell("=HYPERLINK(1)"));
        Assert.Equal("'@SUM(A1)", RevenueExports.Cell("@SUM(A1)"));
        Assert.Equal("\"a, b\"", RevenueExports.Cell("a, b"));
        Assert.Equal("-12.5", RevenueExports.Cell(-12.5m)); // numbers stay numbers
    }

    [Fact]
    public void The_spreadsheet_is_a_real_xlsx_file()
    {
        var bytes = XlsxWriter.Write([
            new XlsxSheet("Months", [new object?[] { "Month", "MRR" }, new object?[] { "2026-01", 85.5m }]),
            new XlsxSheet("Notes & <more>", [new object?[] { "a < b & c" }]),
        ]);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var names = zip.Entries.Select(e => e.FullName).ToHashSet();
        Assert.Contains("[Content_Types].xml", names);
        Assert.Contains("xl/workbook.xml", names);
        Assert.Contains("xl/worksheets/sheet1.xml", names);
        Assert.Contains("xl/worksheets/sheet2.xml", names);
        using var sheet = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var xml = sheet.ReadToEnd();
        Assert.Contains("<v>85.5</v>", xml);
        Assert.Contains("2026-01", xml);
        using var wb = new StreamReader(zip.GetEntry("xl/workbook.xml")!.Open());
        Assert.Contains("Notes &amp; &lt;more&gt;", wb.ReadToEnd());
        // Every part is well-formed XML.
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".xml") || e.FullName.EndsWith(".rels")))
        {
            using var s = entry.Open();
            System.Xml.Linq.XDocument.Load(s);
        }
        Assert.Equal("A", XlsxWriter.Column(0));
        Assert.Equal("Z", XlsxWriter.Column(25));
        Assert.Equal("AA", XlsxWriter.Column(26));
    }
}

/// <summary>Phase 6 revenue analytics through the API: backfill from history, the summary, drill-down, exports, access.</summary>
public sealed class RevenueAnalyticsApiTests
{
    private static DateTime Month(int back) => RevenueMonths.Of(DateTime.UtcNow).AddMonths(-back);

    private static DateTime Mid(int back) => RevenueMonths.StartUtc(Month(back)).AddDays(10);

    /// <summary>
    /// Three customers who started paying four months ago: A stays on KAV102, B moves up to KAV105 two months ago, and C
    /// (KAV105) cancels last month. Their history is written directly, as the change log would have recorded it.
    /// </summary>
    private static async Task<(BillingAccount A, BillingAccount B, BillingAccount C)> SeedHistory(BackOfficeFactory f)
    {
        async Task<BillingAccount> Paying(string plan, string status, params SubscriptionChange[] later)
        {
            var account = await f.SeedAccount(a =>
            {
                a.Status = status;
                a.PlanCode = plan;
                a.TrialEndsUtc = null;
                a.CreatedUtc = Mid(4);
                a.FirstPaidUtc = Mid(4);
            });
            await f.WithDb(async db =>
            {
                await db.SubscriptionChanges.Where(c => c.AccountId == account.Id).ExecuteDeleteAsync();
                db.SubscriptionChanges.Add(new SubscriptionChange
                {
                    AccountId = account.Id, Field = SubscriptionChangeFields.Status, NewValue = BillingStatuses.Active,
                    ChangedUtc = Mid(4),
                });
                foreach (var c in later) { c.AccountId = account.Id; db.SubscriptionChanges.Add(c); }
                return await db.SaveChangesAsync();
            });
            return account;
        }

        var a = await Paying("KAV102", BillingStatuses.Active);
        var b = await Paying("KAV105", BillingStatuses.Active, new SubscriptionChange
        {
            Field = SubscriptionChangeFields.Plan, OldValue = "KAV102", NewValue = "KAV105", ChangedUtc = Mid(2),
        });
        var c = await Paying("KAV105", BillingStatuses.Cancelled, new SubscriptionChange
        {
            Field = SubscriptionChangeFields.Status, OldValue = BillingStatuses.Active, NewValue = BillingStatuses.Cancelled,
            ChangedUtc = Mid(1),
        });
        return (a, b, c);
    }

    [Fact]
    public async Task The_first_look_backfills_every_month_from_history()
    {
        using var f = new BackOfficeFactory();
        var (_, b, c) = await SeedHistory(f);
        var client = await f.SignedInClient(StaffRole.Billing);

        var from = RevenueMonths.Label(Month(4));
        var response = await client.GetAsync($"/api/revenue/summary?from={from}&compare=none");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var s = await response.Content.ReadFromJsonAsync<JsonElement>();
        var months = s.GetProperty("months").EnumerateArray().ToList();
        Assert.Equal(5, months.Count);
        Assert.Equal(30000, months[0].GetProperty("newMrrCents").GetInt64());     // 85 + 85 + 130
        Assert.Equal(3, months[0].GetProperty("newCustomers").GetInt32());
        Assert.Equal(30000, months[1].GetProperty("closingMrrCents").GetInt64());
        Assert.Equal(4500, months[2].GetProperty("expansionMrrCents").GetInt64()); // B: 85 to 130
        Assert.Equal(13000, months[3].GetProperty("churnedMrrCents").GetInt64());  // C leaves
        Assert.Equal(21500, months[4].GetProperty("closingMrrCents").GetInt64());
        Assert.True(months[4].GetProperty("provisional").GetBoolean());
        Assert.Equal(JsonValueKind.Null, s.GetProperty("comparison").ValueKind);

        var stored = await f.WithDb(db => db.Set<MrrMonth>().AsNoTracking().ToListAsync());
        Assert.All(stored, m => Assert.Equal("backfill", m.Source));
        var rows = await f.WithDb(db => db.Set<MrrSnapshot>().AsNoTracking().Where(r => r.AccountId == b.Id)
            .OrderBy(r => r.Month).ToListAsync());
        Assert.Equal(["new", "none", "expansion", "none", "none"], rows.Select(r => r.Movement));

        // The three months after the first: NRR and GRR follow A, B and C.
        var later = await (await client.GetAsync($"/api/revenue/summary?from={RevenueMonths.Label(Month(3))}&compare=previous"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var p = later.GetProperty("period");
        Assert.Equal(71.7m, p.GetProperty("nrrPercent").GetDecimal()); // (85 + 130 + 0) / 300
        Assert.Equal(56.7m, p.GetProperty("grrPercent").GetDecimal()); // (85 + 85 + 0) / 300
        Assert.Equal(10750, p.GetProperty("arpaCents").GetInt64());
        Assert.Equal(9.1m, p.GetProperty("customerChurnPercent").GetDecimal()); // 1 of 3 + 3 + 3 + 2
        Assert.Equal(94600, p.GetProperty("ltvCents").GetInt64());               // 107.50 x 80% x 11
        Assert.Equal(80m, p.GetProperty("grossMarginPercent").GetDecimal());
        Assert.Equal(JsonValueKind.Object, later.GetProperty("comparison").ValueKind);
        Assert.NotEmpty(later.GetProperty("methods").EnumerateArray());

        // Drill-down: who churned.
        var drill = await client.GetFromJsonAsync<JsonElement>(
            $"/api/revenue/accounts?from={RevenueMonths.Label(Month(3))}&movement=churned");
        var churned = Assert.Single(drill.GetProperty("rows").EnumerateArray());
        Assert.Equal(c.Id, churned.GetProperty("accountId").GetGuid());
        Assert.Equal(-13000, churned.GetProperty("changeCents").GetInt64());
        var paying = await client.GetFromJsonAsync<JsonElement>($"/api/revenue/accounts?movement=paying");
        Assert.Equal(2, paying.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task A_rebuild_rewrites_every_month_and_a_normal_run_only_recent_ones()
    {
        using var f = new BackOfficeFactory();
        await SeedHistory(f);
        var client = await f.SignedInClient(StaffRole.Billing);

        var first = await (await client.PostAsJsonAsync("/api/revenue/snapshots/run", new { rebuild = false }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(first.GetProperty("backfilled").GetBoolean());
        Assert.Equal(5, first.GetProperty("monthsWritten").GetInt32());

        var again = await (await client.PostAsJsonAsync("/api/revenue/snapshots/run", new { rebuild = false }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(again.GetProperty("backfilled").GetBoolean());
        Assert.Equal(2, again.GetProperty("monthsWritten").GetInt32()); // last month and this month

        var rebuilt = await (await client.PostAsJsonAsync("/api/revenue/snapshots/run", new { rebuild = true }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5, rebuilt.GetProperty("monthsWritten").GetInt32());

        var audit = await f.WithDb(db => db.AuditEvents.AsNoTracking().Where(e => e.Action == RevenueAuditActions.Snapshots).CountAsync());
        Assert.Equal(3, audit);
    }

    [Fact]
    public async Task Exports_come_as_csv_excel_and_a_printable_page_and_are_audited()
    {
        using var f = new BackOfficeFactory();
        await SeedHistory(f);
        var client = await f.SignedInClient(StaffRole.Sales);
        var range = $"from={RevenueMonths.Label(Month(4))}&compare=previous";

        var csv = await client.GetAsync($"/api/revenue/export.csv?{range}");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        var csvBytes = await csv.Content.ReadAsByteArrayAsync();
        Assert.Equal(Encoding.UTF8.GetPreamble(), csvBytes[..3]); // Excel reads the $ and accents properly
        var text = Encoding.UTF8.GetString(csvBytes[3..]);
        Assert.Contains("Month,Opening MRR ($)", text);
        Assert.Contains("Net revenue retention (NRR)", text);
        Assert.Contains("How each number is worked out", text);

        var xlsx = await client.GetAsync($"/api/revenue/export.xlsx?{range}");
        Assert.Equal(XlsxWriter.ContentType, xlsx.Content.Headers.ContentType!.MediaType);
        using (var zip = new ZipArchive(new MemoryStream(await xlsx.Content.ReadAsByteArrayAsync())))
        {
            using var wb = new StreamReader(zip.GetEntry("xl/workbook.xml")!.Open());
            var workbook = wb.ReadToEnd();
            Assert.Contains("Months", workbook);
            Assert.Contains("Trial cohorts", workbook);
            Assert.Contains("Methods", workbook);
        }

        var html = await client.GetAsync($"/api/revenue/report?{range}");
        Assert.Equal("text/html", html.Content.Headers.ContentType!.MediaType);
        var page = await html.Content.ReadAsStringAsync();
        Assert.Contains("<!DOCTYPE html>", page);
        Assert.DoesNotContain("<script", page, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Net revenue retention", page);

        var exports = await f.WithDb(db => db.AuditEvents.AsNoTracking().Where(e => e.Action == RevenueAuditActions.Export).CountAsync());
        Assert.Equal(3, exports);
    }

    [Fact]
    public async Task Only_people_who_can_see_revenue_get_in_and_only_forecast_owners_change_settings()
    {
        using var f = new BackOfficeFactory();
        var support = await f.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/revenue/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/revenue/export.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Client().GetAsync("/api/revenue/summary")).StatusCode);

        // Sales can look but not change the margin or run the snapshots.
        var sales = await f.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/revenue/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await sales.PutAsJsonAsync("/api/revenue/settings", new { grossMarginPercent = 70 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await sales.PostAsJsonAsync("/api/revenue/snapshots/run", new { rebuild = true })).StatusCode);

        var billing = await f.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await billing.PutAsJsonAsync("/api/revenue/settings", new { grossMarginPercent = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await billing.PutAsJsonAsync("/api/revenue/settings", new { grossMarginPercent = 70.25 })).StatusCode);
        var saved = await billing.PutAsJsonAsync("/api/revenue/settings", new { grossMarginPercent = 72.5 });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var summary = await billing.GetFromJsonAsync<JsonElement>("/api/revenue/summary");
        Assert.Equal(72.5m, summary.GetProperty("settings").GetProperty("grossMarginPercent").GetDecimal());
        Assert.False(summary.GetProperty("settings").GetProperty("default").GetBoolean());
    }

    [Fact]
    public async Task Bad_ranges_are_explained()
    {
        using var f = new BackOfficeFactory();
        var client = await f.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/revenue/summary?from=last-year")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/revenue/summary?from=2020-01&to=2025-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/revenue/accounts?movement=sideways")).StatusCode);
        var future = RevenueMonths.Label(Month(-6));
        var capped = await client.GetFromJsonAsync<JsonElement>($"/api/revenue/summary?to={future}");
        Assert.Equal(RevenueMonths.Label(Month(0)), capped.GetProperty("to").GetString());
    }

    [Fact]
    public async Task Imported_credit_notes_show_as_refunds_ex_GST()
    {
        using var f = new BackOfficeFactory();
        var account = await f.SeedAccount(a => { a.Status = BillingStatuses.Active; a.TrialEndsUtc = null; });
        await f.WithDb(async db =>
        {
            db.ImportedInvoices.Add(new ImportedInvoice
            {
                AccountId = account.Id, Kind = ImportedDocumentKinds.CreditNote, Number = "CN-1",
                TotalIncGstCents = -11000, Date = RevenueMonths.StartUtc(Month(0)).AddHours(1), ImportedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });
        var client = await f.SignedInClient(StaffRole.Billing);
        var s = await client.GetFromJsonAsync<JsonElement>("/api/revenue/summary?compare=none");
        Assert.Equal(10000, s.GetProperty("period").GetProperty("refundsCents").GetInt64());
        Assert.Contains(s.GetProperty("refundSources").EnumerateArray(), x => x.GetString()!.Length > 0);
    }
}
