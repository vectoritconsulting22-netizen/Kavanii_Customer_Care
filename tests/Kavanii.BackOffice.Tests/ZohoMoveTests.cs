using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// Moving practices off Zoho Billing: refresh from Kavanii, then the Zoho subscriptions and invoices CSV exports. Admin only,
/// preview first, accounts on Stripe never touched, and what the owner then sees through the service API.
/// </summary>
public sealed class ZohoMoveTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static BackOfficeFactory Factory(StubKavanii kavanii)
    {
        var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        return factory;
    }

    [Fact]
    public async Task Only_admins_can_move_and_a_preview_changes_nothing()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.Forbidden, (await billing.PostAsJsonAsync("/api/billing/zoho-move/refresh-from-kavanii", new { preview = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await billing.PostAsJsonAsync("/api/billing/zoho-move/subscriptions", new { csv = "a", preview = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.Client().PostAsJsonAsync("/api/billing/zoho-move/invoices", new { csv = "a" })).StatusCode);

        var practice = Guid.NewGuid();
        kavanii.Practices.Add(new StubKavanii.Practice(practice, "Bayside Physio", "past_due", null, "KAV102", 4, "2000123"));
        await factory.SeedAccount(a => { a.PracticeId = practice; a.Status = BillingStatuses.Trial; a.PlanCode = null; });
        var admin = await factory.SignedInClient(StaffRole.Admin);

        var preview = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/refresh-from-kavanii", new { preview = true }));
        Assert.True(preview.GetProperty("preview").GetBoolean());
        Assert.Equal(1, preview.GetProperty("updated").GetInt32());
        var untouched = await factory.Account(practice);
        Assert.Equal(BillingStatuses.Trial, untouched.Status);
        Assert.Null(untouched.ZohoSubscriptionId);
        Assert.False(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == BillingAuditActions.ZohoMove)));
    }

    [Fact]
    public async Task The_full_move_refreshes_imports_subscriptions_and_invoices_and_leaves_stripe_accounts_alone()
    {
        var kavanii = new StubKavanii();
        var bayside = Guid.NewGuid();
        var harbour = Guid.NewGuid();
        var onStripe = Guid.NewGuid();
        kavanii.Practices.Add(new StubKavanii.Practice(bayside, "Bayside Physio", "active", null, "KAV102", 5, "2000123"));
        kavanii.Practices.Add(new StubKavanii.Practice(harbour, "Harbour Chiro", "past_due", null, "KAV105", 8, "2000456"));
        kavanii.Practices.Add(new StubKavanii.Practice(onStripe, "Already Paying", "active", null, "KAV101", 1, "2000789"));
        using var factory = Factory(kavanii);
        await factory.SeedAccount(a => { a.PracticeId = bayside; a.PracticeName = "Bayside Physio"; a.Status = BillingStatuses.Trial; });
        await factory.SeedAccount(a => { a.PracticeId = harbour; a.PracticeName = "Harbour Chiro"; a.Status = BillingStatuses.Trial; });
        await factory.SeedAccount(a =>
        {
            a.PracticeId = onStripe; a.PracticeName = "Already Paying"; a.Status = BillingStatuses.Active;
            a.StripeSubscriptionId = "sub_live"; a.StripeCustomerId = "cus_live"; a.ZohoSubscriptionId = "2000789";
        });
        factory.Stripe.CustomersByEmail["owner@bayside.example.test"] = "cus_bayside";
        var admin = await factory.SignedInClient(StaffRole.Admin);

        // 1. Refresh from Kavanii.
        var refreshed = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/refresh-from-kavanii", new { preview = false }));
        Assert.Equal(2, refreshed.GetProperty("rows").GetInt32()); // the Stripe account isn't even read
        var b = await factory.Account(bayside);
        Assert.Equal(BillingStatuses.Active, b.Status);
        Assert.Equal("KAV102", b.PlanCode);
        Assert.Equal(5, b.Places);
        Assert.Equal("2000123", b.ZohoSubscriptionId);
        Assert.NotNull(b.MovedFromZohoUtc);
        Assert.Equal(BillingStatuses.PastDue, (await factory.Account(harbour)).Status);

        // 2. Zoho subscriptions export (quoted fields, a day-first date, an unknown id, the Stripe practice).
        var subscriptions = "﻿Subscription ID,Customer Name,Email,Plan Code,Status,Next Billing Date,Interval Unit,Amount\r\n" +
                            "2000123,\"Bayside Physio, Pty Ltd\",owner@bayside.example.test,KAV102,live,2027-01-15,years,\"1,034.00\"\r\n" +
                            "2000456,Harbour Chiro,owner@harbour.example.test,KAV105,non_renewing,20/12/2026,months,143.00\r\n" +
                            "2000789,Already Paying,a@example.test,KAV101,live,2027-02-01,months,44.00\r\n" +
                            "9999999,Nobody,n@example.test,KAV101,live,2027-02-01,months,44.00\r\n";
        var previewImport = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/subscriptions", new { csv = subscriptions, preview = true }));
        Assert.Equal(4, previewImport.GetProperty("rows").GetInt32());
        Assert.Null((await factory.Account(bayside)).CurrentPeriodEndUtc);

        var imported = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/subscriptions", new { csv = subscriptions, preview = false }));
        Assert.Equal(3, imported.GetProperty("matched").GetInt32());
        Assert.Equal(2, imported.GetProperty("updated").GetInt32());
        var problems = imported.GetProperty("problems").EnumerateArray().Select(p => p.GetString()).ToList();
        Assert.Contains(problems, p => p!.Contains("9999999"));
        Assert.Contains(problems, p => p!.Contains("Already Paying already pays through Stripe"));

        b = await factory.Account(bayside);
        Assert.Equal(new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc), b.CurrentPeriodEndUtc);
        Assert.Equal(BillingIntervals.Year, b.Interval);
        Assert.Equal(103400, b.ZohoAmountCents);
        Assert.Equal("cus_bayside", b.StripeCustomerId); // saved cards are reused
        var h = await factory.Account(harbour);
        Assert.Equal(BillingStatuses.CancellationScheduled, h.Status);
        Assert.True(h.CancelAtPeriodEnd);
        Assert.Equal(new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc), h.CurrentPeriodEndUtc);
        Assert.Null(h.StripeCustomerId);
        var paying = await factory.Account(onStripe);
        Assert.Null(paying.CurrentPeriodEndUtc);
        Assert.Equal("cus_live", paying.StripeCustomerId);
        // Harbour's status changed, so Kavanii is told.
        Assert.True(await factory.WithDb(db => db.KavaniiOutbox.AnyAsync(o => o.PracticeId == harbour && o.PayloadJson.Contains("\"cancelAtPeriodEnd\":true"))));

        // Running it again changes nothing more.
        var again = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/subscriptions", new { csv = subscriptions, preview = false }));
        Assert.Equal(0, again.GetProperty("updated").GetInt32());

        // 3. Zoho invoices export, imported once even when run twice.
        var invoices = "Invoice Date,Invoice Number,Subscription ID,Total,Invoice Status\n" +
                       "2026-11-15,INV-000101,2000123,1034.00,Paid\n" +
                       "2025-11-15,INV-000050,2000123,\"$940.00\",paid\n" +
                       "2026-11-20,INV-000102,2000456,143,Overdue\n" +
                       "2026-11-20,,2000456,143,Paid\n";
        var inv = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/invoices", new { csv = invoices, preview = false }));
        Assert.Equal(3, inv.GetProperty("updated").GetInt32());
        Assert.Equal(1, inv.GetProperty("skipped").GetInt32());
        var invAgain = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/invoices", new { csv = invoices, preview = false }));
        Assert.Equal(0, invAgain.GetProperty("updated").GetInt32());
        Assert.Equal(3, await factory.WithDb(db => db.ImportedInvoices.CountAsync()));
        Assert.Equal(5, await factory.WithDb(db => db.AuditEvents.CountAsync(e => e.Action == BillingAuditActions.ZohoMove))); // every saved run, no previews

        // What Kavanii shows the owner: moved from Zoho, and the old invoices marked as Zoho's.
        var service = await factory.BillingServiceClient();
        var sub = await Json(await service.GetAsync($"/api/v1/practices/{harbour}/subscription"));
        Assert.True(sub.GetProperty("movedFromZoho").GetBoolean());
        var list = await Json(await service.GetAsync($"/api/v1/practices/{harbour}/invoices"));
        var only = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal("zoho", only.GetProperty("source").GetString());
        Assert.Equal("overdue", only.GetProperty("status").GetString());
        Assert.Equal(14300, only.GetProperty("totalIncGst").GetInt64());
        var paidSub = await Json(await service.GetAsync($"/api/v1/practices/{onStripe}/subscription"));
        Assert.False(paidSub.GetProperty("movedFromZoho").GetBoolean());
    }

    [Fact]
    public async Task Customers_credit_notes_and_payments_come_in_and_the_reconciliation_shows_what_finance_must_check()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var bayside = Guid.NewGuid();
        var harbour = Guid.NewGuid();
        await factory.SeedAccount(a =>
        {
            a.PracticeId = bayside; a.PracticeName = "Bayside Physio"; a.Status = BillingStatuses.Active; a.ZohoSubscriptionId = "2000123";
            a.MovedFromZohoUtc = DateTime.UtcNow; a.StripeCustomerId = "cus_bayside";
        });
        await factory.SeedAccount(a =>
        {
            a.PracticeId = harbour; a.PracticeName = "Harbour Chiro"; a.Status = BillingStatuses.Active; a.ZohoSubscriptionId = "2000456";
            a.MovedFromZohoUtc = DateTime.UtcNow;
        });
        var admin = await factory.SignedInClient(StaffRole.Admin);

        // The subscriptions file links each practice to its Zoho customer (Harbour's row has no paid-to date).
        var subscriptions = "Subscription ID,Customer ID,Status,Next Billing Date,Amount\n" +
                            "2000123,cust-1,live,2027-01-15,110.00\n" +
                            "2000456,cust-2,live,,143.00\n";
        await admin.PostAsJsonAsync("/api/billing/zoho-move/subscriptions", new { csv = subscriptions, preview = false });
        Assert.Equal("cust-1", (await factory.Account(bayside)).ZohoCustomerId);

        // Customers: a valid ABN (the ATO's example), an address, a billing contact; an ABN that fails the check is reported.
        var customers = "Customer ID,Display Name,EmailID,Phone,Tax Registration Number,Billing Street,Billing City,Billing State,Billing Code,Billing Country\n" +
                        "cust-1,Bayside Accounts,accounts@bayside.example.test,03 9000 0000,51 824 753 556,1 Beach Rd,Brighton,VIC,3186,Australia\n" +
                        "cust-2,Harbour Chiro,owner@harbour.example.test,,12 345 678 901,,,,,\n";
        var cust = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/customers", new { csv = customers, preview = false }));
        Assert.Equal(2, cust.GetProperty("updated").GetInt32());
        Assert.Contains(cust.GetProperty("problems").EnumerateArray(), p => p.GetString()!.Contains("isn't a valid ABN"));
        var b = await factory.Account(bayside);
        Assert.Equal("51824753556", b.Abn);
        Assert.Equal("1 Beach Rd\nBrighton VIC 3186\nAustralia", b.BillingAddress);
        Assert.Equal("accounts@bayside.example.test", b.BillingEmail);
        Assert.True(await factory.WithDb(db => db.Set<Kavanii.BackOffice.Api.Customers.CustomerContact>()
            .AnyAsync(c => c.AccountId == b.Id && c.Role == "billing" && c.Email == "accounts@bayside.example.test")));
        var custAgain = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/customers", new { csv = customers, preview = false }));
        Assert.Equal(0, custAgain.GetProperty("updated").GetInt32()); // the contact isn't added twice

        // Invoices with what is still owed; credit notes matched by customer id; one payment split over two rows.
        var invoices = "Invoice Date,Invoice Number,Customer ID,Total,Balance,Invoice Status\n" +
                       "2026-10-15,INV-1,cust-1,1100.00,0,Paid\n" +
                       "2026-11-15,INV-2,cust-1,110.00,110.00,Sent\n" +
                       "2026-11-20,INV-3,cust-2,143.00,43.00,Overdue\n";
        await admin.PostAsJsonAsync("/api/billing/zoho-move/invoices", new { csv = invoices, preview = false });
        var credits = "Credit Note Date,Credit Note Number,Customer ID,Total,Balance,Status\n2026-11-21,CN-1,cust-2,50.00,0,Closed\n";
        var cn = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/credit-notes", new { csv = credits, preview = false }));
        Assert.Equal(1, cn.GetProperty("updated").GetInt32());
        var payments = "Date,Payment Number,Customer ID,Amount,Mode,Invoice Number\n" +
                       "2026-10-16,PAY-1,cust-1,1100.00,Credit Card,INV-1\n" +
                       "2026-11-22,PAY-2,cust-2,50.00,Bank Transfer,INV-3\n" +
                       "2026-11-22,PAY-2,cust-2,50.00,Bank Transfer,INV-0\n";
        var pay = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/payments", new { csv = payments, preview = false }));
        Assert.Equal(2, pay.GetProperty("updated").GetInt32());
        Assert.Equal("INV-3, INV-0", await factory.WithDb(db => db.ImportedPayments.Where(p => p.Number == "PAY-2").Select(p => p.InvoiceNumbers).SingleAsync()));
        var payAgain = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/payments", new { csv = payments, preview = false }));
        Assert.Equal(0, payAgain.GetProperty("updated").GetInt32());

        // The reconciliation: both practices balance; Harbour blocks the cut-over (no paid-to date).
        var report = await Json(await admin.GetAsync("/api/billing/zoho-move/reconciliation"));
        Assert.Equal(2, report.GetProperty("practices").GetInt32());
        Assert.Equal(0, report.GetProperty("mismatches").GetInt32());
        Assert.Equal(15300, report.GetProperty("owedCents").GetInt64());
        Assert.Equal(1, report.GetProperty("blocking").GetInt32());
        Assert.False(report.GetProperty("ready").GetBoolean());
        var rows = report.GetProperty("rows").EnumerateArray().ToList();
        var harbourRow = rows.Single(r => r.GetProperty("practiceName").GetString() == "Harbour Chiro");
        Assert.Equal(5000, harbourRow.GetProperty("creditedCents").GetInt64());
        var issues = harbourRow.GetProperty("issues").EnumerateArray().Select(i => i.GetString()).ToList();
        Assert.Contains("no paid-to date", issues);
        Assert.Contains("no Stripe customer", issues);
        Assert.Contains("owes money", issues);

        // A fresh invoices export after Harbour paid the rest: the balance is updated, not added again, and the amounts now
        // disagree until the matching payment is imported.
        var later = invoices.Replace("143.00,43.00,Overdue", "143.00,0,Paid");
        var update = await Json(await admin.PostAsJsonAsync("/api/billing/zoho-move/invoices", new { csv = later, preview = false }));
        Assert.Equal(1, update.GetProperty("updated").GetInt32());
        Assert.Equal(3, await factory.WithDb(db => db.ImportedInvoices.CountAsync(i => i.Kind == ImportedDocumentKinds.Invoice)));
        Assert.Equal(1, (await Json(await admin.GetAsync("/api/billing/zoho-move/reconciliation"))).GetProperty("mismatches").GetInt32());

        // Finance's download; Billing staff can't see it.
        var file = await admin.GetAsync("/api/billing/zoho-move/reconciliation.csv");
        Assert.Equal("text/csv", file.Content.Headers.ContentType!.MediaType);
        var text = await file.Content.ReadAsStringAsync();
        Assert.Contains("Practice,Status,Zoho subscription", text);
        Assert.Contains("Bayside Physio,active,2000123,cust-1,2027-01-15,yes,2,1210.00,1100.00,0.00,0.00,110.00,0.00,owes money", text);
        var billingStaff = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.Forbidden, (await billingStaff.GetAsync("/api/billing/zoho-move/reconciliation")).StatusCode);

        // The owner sees invoices only, never credit notes, in Kavanii.
        var service = await factory.BillingServiceClient();
        var list = await Json(await service.GetAsync($"/api/v1/practices/{harbour}/invoices"));
        Assert.Equal("INV-3", Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("number").GetString());

        // Staff see the balance owed, unused credit, ABN and address on the account.
        var detail = await Json(await admin.GetAsync($"/api/billing/accounts/{b.Id}"));
        Assert.Equal(11000, detail.GetProperty("zohoOwedCents").GetInt64());
        Assert.Equal("51824753556", detail.GetProperty("abn").GetString());
    }

    [Theory]
    [InlineData("51 824 753 556", "51824753556")]
    [InlineData("53004085616", "53004085616")]
    [InlineData("12 345 678 901", null)]
    [InlineData("5182475355", null)]
    public void An_abn_must_pass_the_ato_check(string value, string? expected) => Assert.Equal(expected, ZohoMove.Abn(value));

    [Fact]
    public async Task A_file_without_the_columns_it_needs_is_refused_plainly()
    {
        using var factory = Factory(new StubKavanii());
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var response = await admin.PostAsJsonAsync("/api/billing/zoho-move/subscriptions", new { csv = "Name,Email\nA,b@example.test\n", preview = true });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Subscription ID", await response.Content.ReadAsStringAsync());
        var empty = await admin.PostAsJsonAsync("/api/billing/zoho-move/invoices", new { csv = "", preview = true });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }

    [Fact]
    public void Zoho_statuses_dates_and_amounts_are_read_as_zoho_writes_them()
    {
        Assert.Equal((BillingStatuses.CancellationScheduled, true), ZohoMove.ZohoStatus("Non Renewing"));
        Assert.Equal((BillingStatuses.PastDue, false), ZohoMove.ZohoStatus("unpaid"));
        Assert.Equal((BillingStatuses.Cancelled, false), ZohoMove.ZohoStatus("expired"));
        Assert.Null(ZohoMove.ZohoStatus("creation_failed"));
        Assert.Equal(new DateTime(2026, 3, 4, 0, 0, 0, DateTimeKind.Utc), ZohoCsv.Date("04/03/2026"));
        Assert.Equal(new DateTime(2026, 3, 4, 0, 0, 0, DateTimeKind.Utc), ZohoCsv.Date("4 Mar 2026"));
        Assert.Null(ZohoCsv.Date("next Tuesday"));
        Assert.Equal(123456, ZohoCsv.Cents("AUD 1,234.56"));
        Assert.Null(ZohoCsv.Cents("-5"));
        Assert.Null(ZohoMove.ZohoId("string"));
    }
}
