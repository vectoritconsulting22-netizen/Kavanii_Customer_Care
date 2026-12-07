using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Pricing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Phase 2 money operations: requests and second approval (D16), the Stripe mirror, unpaid invoices, exports.</summary>
public sealed class MoneyOperationsTests
{
    private static string NewId(string prefix) => $"{prefix}_{Guid.NewGuid():N}";

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<BillingAccount> Customer(BackOfficeFactory factory, Action<BillingAccount>? change = null) =>
        await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.StripeCustomerId = NewId("cus");
            a.StripeSubscriptionId = NewId("sub");
            a.TrialEndsUtc = null;
            a.BillingEmail = "accounts@practice.test";
            change?.Invoke(a);
        });

    /// <summary>A paid Stripe invoice in the mirror (amounts include GST).</summary>
    private static Task<BillingInvoice> PaidInvoice(BackOfficeFactory factory, BillingAccount account, long total,
        string kind = InvoiceKinds.Credits, DateTime? date = null) =>
        AddInvoice(factory, account, i =>
        {
            i.Status = "paid";
            i.Kind = kind;
            i.TotalIncGstCents = total;
            i.GstCents = (long)Math.Round(total / 11m);
            i.AmountExGstCents = total - i.GstCents;
            i.AmountPaidCents = total;
            i.AmountRemainingCents = 0;
            i.PaidUtc = date ?? DateTime.UtcNow.AddDays(-2);
            i.ChargeId = NewId("ch");
            i.PaymentIntentId = NewId("pi");
            if (date is { } d) i.InvoiceDate = d;
        });

    private static Task<BillingInvoice> OpenInvoice(BackOfficeFactory factory, BillingAccount account, long total, int daysOverdue) =>
        AddInvoice(factory, account, i =>
        {
            i.Status = "open";
            i.TotalIncGstCents = total;
            i.GstCents = (long)Math.Round(total / 11m);
            i.AmountExGstCents = total - i.GstCents;
            i.AmountRemainingCents = total;
            i.InvoiceDate = DateTime.UtcNow.Date.AddDays(-daysOverdue - 14);
            i.DueDate = DateTime.UtcNow.Date.AddDays(-daysOverdue);
            i.HostedUrl = "https://invoice.stripe.test/" + i.StripeInvoiceId;
        });

    private static async Task<BillingInvoice> AddInvoice(BackOfficeFactory factory, BillingAccount account, Action<BillingInvoice> change)
    {
        var now = DateTime.UtcNow;
        var invoice = new BillingInvoice
        {
            AccountId = account.Id,
            StripeInvoiceId = NewId("in"),
            Number = "KAV-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            InvoiceDate = now.AddDays(-3),
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        change(invoice);
        await factory.WithDb(async db =>
        {
            db.BillingInvoices.Add(invoice);
            return await db.SaveChangesAsync();
        });
        return invoice;
    }

    private static Task<HttpResponseMessage> Ask(HttpClient client, BillingAccount account, object body) =>
        client.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/money-requests", body);

    private static Task<HttpResponseMessage> PostWebhook(BackOfficeFactory factory, StripeWebhookEvent e)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/stripe")
        {
            Content = new StringContent(FakeStripeGateway.EventBody(e), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Stripe-Signature", "t=1,v1=fake");
        return factory.Client(withHeader: false).SendAsync(request);
    }

    private static BackOfficeFactory WithKavanii(StubKavanii kavanii)
    {
        var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        return factory;
    }

    // ---------- Requests and approval ----------

    [Fact]
    public async Task Refund_at_or_under_the_limit_goes_ahead_with_a_kbo_key_and_is_audited()
    {
        using var factory = new BackOfficeFactory();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var account = await Customer(factory);
        var invoice = await PaidInvoice(factory, account, 11000);

        var response = await Ask(billing, account, new { kind = "refund", invoiceId = invoice.StripeInvoiceId, amountCents = 5000, reason = "Charged twice" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Json(response);
        Assert.False(body.GetProperty("pending").GetBoolean());
        Assert.Equal("done", body.GetProperty("request").GetProperty("status").GetString());

        var refund = Assert.Single(factory.Stripe.RefundRequests);
        Assert.Equal(5000, refund.AmountCents);
        Assert.Equal(invoice.PaymentIntentId, refund.PaymentIntentId ?? invoice.PaymentIntentId);
        Assert.All(factory.Stripe.IdempotencyKeys, k => Assert.StartsWith("kbo-", k));
        var id = body.GetProperty("request").GetProperty("id").GetInt64();
        Assert.Contains($"kbo-money-{id}-refund", factory.Stripe.IdempotencyKeys);

        // The refund is in the mirror at once, so the refundable amount drops.
        Assert.Equal(5000, await factory.WithDb(db => db.BillingRefunds.Where(r => r.AccountId == account.Id).SumAsync(r => r.AmountCents)));
        var actions = await factory.WithDb(db => db.AuditEvents.Where(e => e.Target!.Contains(account.PracticeName)).Select(e => e.Action).ToListAsync());
        Assert.Contains(MoneyAuditActions.Request, actions);
        Assert.Contains(MoneyAuditActions.Execute, actions);

        // More than is left is refused.
        var tooMuch = await Ask(billing, account, new { kind = "refund", invoiceId = invoice.StripeInvoiceId, amountCents = 6001, reason = "Again" });
        Assert.Equal(HttpStatusCode.BadRequest, tooMuch.StatusCode);
        Assert.Contains("$60.00", (await Json(tooMuch)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Over_the_limit_waits_and_nobody_approves_their_own_not_even_a_platform_owner()
    {
        using var factory = new BackOfficeFactory();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var account = await Customer(factory);
        var invoice = await PaidInvoice(factory, account, 55000);

        var response = await Ask(owner, account, new { kind = "refund", invoiceId = invoice.StripeInvoiceId, amountCents = 30000, reason = "Closed the practice" });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await Json(response);
        Assert.True(body.GetProperty("pending").GetBoolean());
        Assert.Contains("second person", body.GetProperty("message").GetString());
        var id = body.GetProperty("request").GetProperty("id").GetInt64();
        Assert.Empty(factory.Stripe.RefundRequests);

        // Self-approval is refused even with admin.self-approve.
        var self = await owner.PostAsync($"/api/billing/money-requests/{id}/approve", null);
        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        Assert.Empty(factory.Stripe.RefundRequests);

        // While it waits its amount is held: only $250 more can be asked for.
        var held = await Ask(admin, account, new { kind = "refund", invoiceId = invoice.StripeInvoiceId, amountCents = 25001, reason = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, held.StatusCode);

        var list = await Json(await admin.GetAsync("/api/billing/money-requests?status=pending_approval"));
        var item = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetInt64() == id);
        Assert.True(item.GetProperty("canApprove").GetBoolean());

        var approved = await admin.PostAsync($"/api/billing/money-requests/{id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal("done", (await Json(approved)).GetProperty("request").GetProperty("status").GetString());
        Assert.Equal(30000, Assert.Single(factory.Stripe.RefundRequests).AmountCents);

        // Approving twice does nothing more.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/billing/money-requests/{id}/approve", null)).StatusCode);
        Assert.Single(factory.Stripe.RefundRequests);
        var saved = await factory.WithDb(db => db.MoneyRequests.SingleAsync(r => r.Id == id));
        Assert.True(saved.NeedsApproval);
        Assert.NotEqual(saved.RequestedById, saved.DecidedById);
    }

    [Fact]
    public async Task Billing_team_can_ask_but_not_approve_and_approvers_reject_with_a_reason()
    {
        using var factory = new BackOfficeFactory();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var support = await factory.SignedInClient(StaffRole.Support);
        var account = await Customer(factory);

        var response = await Ask(billing, account, new { kind = "one_off_charge", amountCents = 50000, description = "Data migration", chargeNow = true, reason = "Agreed on the call" });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await Json(response)).GetProperty("request").GetProperty("id").GetInt64();

        Assert.Equal(HttpStatusCode.Forbidden, (await billing.PostAsJsonAsync($"/api/billing/money-requests/{id}/approve", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Ask(support, account, new { kind = "one_off_charge", amountCents = 100, description = "x", reason = "x" })).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/billing/money-requests/{id}/reject", new { reason = "" })).StatusCode);
        var rejected = await admin.PostAsJsonAsync($"/api/billing/money-requests/{id}/reject", new { reason = "Not agreed in writing" });
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        var request = (await Json(rejected)).GetProperty("request");
        Assert.Equal("rejected", request.GetProperty("status").GetString());
        Assert.Equal("Not agreed in writing", request.GetProperty("rejectReason").GetString());
        Assert.Empty(factory.Stripe.OneOffCharges);
    }

    [Fact]
    public async Task The_person_who_asked_can_cancel_while_it_waits()
    {
        using var factory = new BackOfficeFactory();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var other = await factory.SignedInClient(StaffRole.Billing);
        var account = await Customer(factory);
        var invoice = await PaidInvoice(factory, account, 40000);
        var id = (await Json(await Ask(billing, account, new { kind = "credit_note", invoiceId = invoice.StripeInvoiceId, amountCents = 25000, mode = "credit", reason = "Goodwill" })))
            .GetProperty("request").GetProperty("id").GetInt64();

        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync($"/api/billing/money-requests/{id}/cancel", null)).StatusCode);
        var cancelled = await billing.PostAsync($"/api/billing/money-requests/{id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal("cancelled", (await Json(cancelled)).GetProperty("request").GetProperty("status").GetString());
        Assert.Empty(factory.Stripe.CreditNoteRequests);
    }

    [Fact]
    public async Task A_failed_request_is_recorded_and_a_retry_uses_the_same_keys()
    {
        using var factory = new BackOfficeFactory();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var account = await Customer(factory);
        var invoice = await OpenInvoice(factory, account, 11000, 0);

        factory.Stripe.FailNext.Enqueue("network went away");
        var first = await Ask(billing, account, new { kind = "credit_note", invoiceId = invoice.StripeInvoiceId, amountCents = 1100, reason = "Price error" });
        Assert.Equal(HttpStatusCode.BadGateway, first.StatusCode);
        var request = (await Json(first)).GetProperty("request");
        Assert.Equal("failed", request.GetProperty("status").GetString());
        Assert.True(request.GetProperty("canRetry").GetBoolean());
        var id = request.GetProperty("id").GetInt64();

        var retry = await billing.PostAsync($"/api/billing/money-requests/{id}/retry", null);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal("done", (await Json(retry)).GetProperty("request").GetProperty("status").GetString());
        var note = Assert.Single(factory.Stripe.CreditNoteRequests);
        Assert.Equal("reduce", note.Mode);
        Assert.Equal(2, factory.Stripe.IdempotencyKeys.Count(k => k == $"kbo-money-{id}-credit-note"));
        Assert.Equal(2, (await factory.WithDb(db => db.MoneyRequests.SingleAsync(r => r.Id == id))).Attempts);
    }

    [Fact]
    public async Task Zoho_invoices_are_refused_and_bad_input_is_checked()
    {
        using var factory = new BackOfficeFactory();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var account = await Customer(factory);

        var zoho = await Ask(billing, account, new { kind = "refund", invoiceId = "zoho-12", amountCents = 100, reason = "x" });
        Assert.Equal(HttpStatusCode.Conflict, zoho.StatusCode);
        Assert.Contains("Zoho", (await Json(zoho)).GetProperty("title").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(billing, account, new { kind = "refund", invoiceId = "in_x", amountCents = 100, reason = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(billing, account, new { kind = "gift", reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Ask(billing, account, new { kind = "refund", invoiceId = "in_missing", amountCents = 100, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(billing, account, new { kind = "one_off_charge", amountCents = 0, description = "x", reason = "x" })).StatusCode);

        // Another practice's invoice can't be used.
        var other = await Customer(factory);
        var theirs = await PaidInvoice(factory, other, 1000);
        Assert.Equal(HttpStatusCode.NotFound, (await Ask(billing, account, new { kind = "refund", invoiceId = theirs.StripeInvoiceId, amountCents = 100, reason = "x" })).StatusCode);
    }

    [Fact]
    public async Task One_off_charge_bills_the_card_and_lands_in_the_history()
    {
        using var factory = new BackOfficeFactory();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var account = await Customer(factory);

        var response = await Ask(billing, account, new { kind = "one_off_charge", amountCents = 10000, description = "Extra training", chargeNow = true, reason = "Booked" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var charge = Assert.Single(factory.Stripe.OneOffCharges);
        Assert.Equal(10000, charge.AmountExGstCents);
        Assert.Equal(account.StripeCustomerId, charge.CustomerId);

        var money = await Json(await billing.GetAsync($"/api/billing/accounts/{account.Id}/money"));
        var invoice = money.GetProperty("invoices").EnumerateArray().Single();
        Assert.Equal("one-off", invoice.GetProperty("kind").GetString());
        Assert.Equal("paid", invoice.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Discounts_over_the_limit_wait_for_approval()
    {
        using var factory = new BackOfficeFactory();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var account = await Customer(factory);

        // 50% of $85 a month for 12 months is $561 inc GST, over the $200 limit.
        var response = await owner.PostAsJsonAsync($"/api/pricing/accounts/{account.Id}/discount", new { percentOff = 50, months = 12, reason = "Hardship" });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await Json(response);
        Assert.True(body.GetProperty("pending").GetBoolean());
        Assert.Empty(factory.Stripe.Coupons);

        var id = body.GetProperty("requestId").GetInt64();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/billing/money-requests/{id}/approve", null)).StatusCode);
        Assert.Single(factory.Stripe.Coupons);
        Assert.Single(factory.Stripe.AppliedCoupons);
        Assert.Equal(1, await factory.WithDb(db => db.Set<CustomerDiscount>().CountAsync(d => d.BillingAccountId == account.Id)));
    }

    [Fact]
    public async Task Credit_adjustments_go_to_kavanii_with_a_reference_and_both_people()
    {
        var kavanii = new StubKavanii();
        using var factory = WithKavanii(kavanii);
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var account = await Customer(factory);

        // 100 AI credits at 2c is $2: straight away, no approver sent.
        var small = await Ask(billing, account, new { kind = "credit_adjustment", creditType = "ai", credits = 100, reason = "Outage" });
        Assert.Equal(HttpStatusCode.OK, small.StatusCode);
        var id = (await Json(small)).GetProperty("request").GetProperty("id").GetInt64();
        var (path, body) = Assert.Single(kavanii.Adjusts);
        Assert.Equal($"/service/v1/practices/{account.PracticeId}/credits/adjust", path);
        Assert.Equal($"bo-adj-{id}", body.GetProperty("reference").GetString());
        Assert.Equal(100, body.GetProperty("credits").GetInt64());
        Assert.Equal("ai", body.GetProperty("creditType").GetString());
        Assert.True(!body.TryGetProperty("approvedBy", out var approvedBy) || approvedBy.ValueKind == JsonValueKind.Null);

        // 2,000 SMS credits at 19c is $380: needs approval, then both people go to Kavanii.
        var big = await Ask(billing, account, new { kind = "credit_adjustment", creditType = "sms", credits = 2000, reason = "Bulk gift" });
        Assert.Equal(HttpStatusCode.Accepted, big.StatusCode);
        var bigId = (await Json(big)).GetProperty("request").GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/billing/money-requests/{bigId}/approve", null)).StatusCode);
        var second = kavanii.Adjusts.Last().Body;
        Assert.NotEqual(second.GetProperty("requestedBy").GetString(), second.GetProperty("approvedBy").GetString());

        // Taking away more than they have fails with their balance, and is recorded.
        kavanii.CreditBalances[(account.PracticeId, "ai")] = 50;
        var take = await Ask(billing, account, new { kind = "credit_adjustment", creditType = "ai", credits = -80, reason = "Wrong gift" });
        Assert.Equal(HttpStatusCode.BadGateway, take.StatusCode);
        var failed = (await Json(take)).GetProperty("request");
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        Assert.Contains("50", failed.GetProperty("outcome").GetString());
    }

    // ---------- Webhooks and the mirror ----------

    [Fact]
    public async Task Invoice_refund_and_dispute_events_fill_the_mirror_in_order()
    {
        using var factory = new BackOfficeFactory();
        var account = await Customer(factory);
        var invoiceId = NewId("in");
        var charge = NewId("ch");
        var now = DateTime.UtcNow;
        StripeInvoiceInfo Info(string status, long paid) => new(invoiceId, "KAV-0001", now.AddDays(-1), 22000, status, null, null,
            account.StripeCustomerId!, 20000, 2000, paid, 22000 - paid, now.AddDays(13), paid > 0 ? now : null, 1, null,
            paid > 0 ? charge : null, null, null, "credits", "manual", "SMS credits");

        Assert.Equal(HttpStatusCode.OK, (await PostWebhook(factory, new StripeWebhookEvent(NewId("evt"), "invoice.paid",
            account.StripeCustomerId, null, null, null, Created: now, Invoice: Info("paid", 22000)))).StatusCode);
        // An older event arriving late doesn't undo it.
        Assert.Equal(HttpStatusCode.OK, (await PostWebhook(factory, new StripeWebhookEvent(NewId("evt"), "invoice.finalized",
            account.StripeCustomerId, null, null, null, Created: now.AddMinutes(-5), Invoice: Info("open", 0)))).StatusCode);
        var row = await factory.WithDb(db => db.BillingInvoices.SingleAsync(i => i.StripeInvoiceId == invoiceId));
        Assert.Equal("paid", row.Status);
        Assert.Equal(22000, row.AmountPaidCents);

        var refund = new StripeRefundInfo(NewId("re"), charge, null, 5000, "succeeded", "requested_by_customer", now);
        Assert.Equal(HttpStatusCode.OK, (await PostWebhook(factory, new StripeWebhookEvent(NewId("evt"), "charge.refunded",
            account.StripeCustomerId, null, null, null, Created: now.AddMinutes(1),
            Charge: new StripeChargeInfo(charge, account.StripeCustomerId, null, invoiceId, 22000, 5000, [refund])))).StatusCode);
        var refunds = await factory.WithDb(db => db.BillingRefunds.Where(r => r.AccountId == account.Id).ToListAsync());
        Assert.Equal(5000, Assert.Single(refunds).AmountCents);

        var dispute = new StripeDisputeInfo(NewId("dp"), charge, null, 17000, "fraudulent", "needs_response", now.AddDays(7), now);
        Assert.Equal(HttpStatusCode.OK, (await PostWebhook(factory, new StripeWebhookEvent(NewId("evt"), "charge.dispute.created",
            account.StripeCustomerId, null, null, null, Created: now.AddMinutes(2), Dispute: dispute))).StatusCode);

        var staff = await factory.SignedInClient(StaffRole.Billing);
        var disputes = await Json(await staff.GetAsync("/api/billing/disputes?status=open"));
        var item = disputes.GetProperty("items").EnumerateArray().Single(d => d.GetProperty("accountId").GetGuid() == account.Id);
        Assert.StartsWith("https://dashboard.stripe.com/disputes/", item.GetProperty("stripeUrl").GetString());
        var money = await Json(await staff.GetAsync($"/api/billing/accounts/{account.Id}/money"));
        Assert.Equal(1, money.GetProperty("openDisputes").GetInt32());
        var inv = money.GetProperty("invoices").EnumerateArray().Single(i => i.GetProperty("id").GetString() == invoiceId);
        Assert.True(inv.GetProperty("disputed").GetBoolean());
        Assert.Equal(17000, inv.GetProperty("refundable").GetInt64());

        // Closed as won.
        Assert.Equal(HttpStatusCode.OK, (await PostWebhook(factory, new StripeWebhookEvent(NewId("evt"), "charge.dispute.closed",
            account.StripeCustomerId, null, null, null, Created: now.AddMinutes(3), Dispute: dispute with { Status = "won" }))).StatusCode);
        var closed = await factory.WithDb(db => db.BillingDisputes.SingleAsync(d => d.StripeDisputeId == dispute.Id));
        Assert.Equal("won", closed.Status);
        Assert.NotNull(closed.ClosedUtc);
    }

    [Fact]
    public async Task The_webhook_handles_the_new_money_events()
    {
        foreach (var type in new[] { "invoice.finalized", "invoice.paid", "invoice.payment_failed", "invoice.voided",
                     "invoice.marked_uncollectible", "charge.refunded", "credit_note.created", "charge.dispute.created",
                     "charge.dispute.updated", "charge.dispute.closed" })
            Assert.Contains(type, BillingService.HandledEvents);
    }

    [Fact]
    public async Task Refresh_from_stripe_reads_the_invoices_and_is_audited()
    {
        using var factory = new BackOfficeFactory();
        var staff = await factory.SignedInClient(StaffRole.Billing);
        var account = await Customer(factory);
        var id = NewId("in");
        factory.Stripe.Invoices.Enqueue(new StripeInvoiceInfo(id, "KAV-9", DateTime.UtcNow, 9350, "paid", null, null, account.StripeCustomerId!,
            8500, 850, 9350, 0, null, DateTime.UtcNow, 1, null, NewId("ch"), null, account.StripeSubscriptionId));

        var response = await staff.PostAsync($"/api/billing/accounts/{account.Id}/refresh-invoices", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = await factory.WithDb(db => db.BillingInvoices.SingleAsync(i => i.StripeInvoiceId == id));
        Assert.Equal(InvoiceKinds.Subscription, row.Kind);
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == MoneyAuditActions.Refresh)));
    }

    // ---------- Unpaid invoices and reminders ----------

    [Fact]
    public async Task Outstanding_groups_by_age_and_the_csv_is_audited()
    {
        using var factory = new BackOfficeFactory();
        var staff = await factory.SignedInClient(StaffRole.Billing);
        var account = await Customer(factory);
        await OpenInvoice(factory, account, 1000, 0);
        await OpenInvoice(factory, account, 2000, 10);
        await OpenInvoice(factory, account, 3000, 45);
        await OpenInvoice(factory, account, 4000, 120);

        var data = await Json(await staff.GetAsync("/api/billing/outstanding"));
        var cents = data.GetProperty("bucketCents");
        Assert.Equal(1000, cents.GetProperty("current").GetInt64());
        Assert.Equal(2000, cents.GetProperty("1-30").GetInt64());
        Assert.Equal(3000, cents.GetProperty("31-60").GetInt64());
        Assert.Equal(4000, cents.GetProperty("90+").GetInt64());
        Assert.Equal(10000, data.GetProperty("totalCents").GetInt64());

        var filtered = await Json(await staff.GetAsync("/api/billing/outstanding?bucket=90%2B"));
        Assert.Single(filtered.GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.GetAsync("/api/billing/outstanding?bucket=old")).StatusCode);

        var csv = await staff.GetAsync("/api/billing/outstanding.csv");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        var text = await csv.Content.ReadAsStringAsync();
        Assert.Contains("Still owed", text);
        Assert.Contains("40.00", text);
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == MoneyAuditActions.Export)));

        // Support can't see it.
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/billing/outstanding")).StatusCode);
    }

    [Fact]
    public async Task Daily_reminders_send_each_step_once_and_skip_disputed_and_paid()
    {
        using var factory = new BackOfficeFactory();
        var account = await Customer(factory);
        var overdue = await OpenInvoice(factory, account, 5000, 8);
        var notYet = await OpenInvoice(factory, account, 5000, 0);
        var disputed = await OpenInvoice(factory, account, 5000, 3);
        var paidSince = await OpenInvoice(factory, account, 5000, 2);
        await factory.WithDb(async db =>
        {
            db.BillingDisputes.Add(new BillingDispute
            {
                StripeDisputeId = NewId("dp"), AccountId = account.Id, BillingInvoiceId = disputed.Id, AmountCents = 5000,
                Reason = "fraudulent", Status = "needs_response", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });
        // Stripe now says this one is paid.
        factory.Stripe.InvoicesById[paidSince.StripeInvoiceId] = new StripeInvoiceInfo(paidSince.StripeInvoiceId, paidSince.Number,
            paidSince.InvoiceDate, 5000, "paid", null, null, account.StripeCustomerId!, 4545, 455, 5000, 0, paidSince.DueDate,
            DateTime.UtcNow, 1, null, NewId("ch"));

        async Task<ReminderRunResult> Run()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<BillingReminderService>().RunAsync(CancellationToken.None);
        }

        var before = factory.Emails.Sent.Count(e => e.To == "accounts@practice.test");
        var first = await Run();
        Assert.Equal(1, first.Sent);
        Assert.Equal(2, first.Skipped);
        var second = await Run();
        Assert.Equal(0, second.Sent);
        Assert.Equal(before + 1, factory.Emails.Sent.Count(e => e.To == "accounts@practice.test"));

        var reminder = await factory.WithDb(db => db.BillingReminders.SingleAsync(r => r.AccountId == account.Id));
        Assert.Equal(overdue.Id, reminder.BillingInvoiceId);
        Assert.Equal(7, reminder.Step);
        Assert.Equal(BillingReminderService.DedupeKey(overdue.Id, 7), reminder.DedupeKey);
        Assert.NotNull(await factory.WithDb(db => db.BillingInvoices.Where(i => i.Id == notYet.Id).Select(i => (DateTime?)i.CreatedUtc).SingleAsync()));
        Assert.Equal("paid", (await factory.WithDb(db => db.BillingInvoices.SingleAsync(i => i.Id == paidSince.Id))).Status);
    }

    [Fact]
    public async Task Manual_reminder_and_new_card_request_are_emailed_recorded_and_audited()
    {
        using var factory = new BackOfficeFactory();
        factory.Settings["Stripe:PortalLoginUrl"] = "https://billing.stripe.test/p/login/kavanii";
        var staff = await factory.SignedInClient(StaffRole.Billing);
        var account = await Customer(factory);
        var invoice = await OpenInvoice(factory, account, 9350, 1);

        var remind = await staff.PostAsync($"/api/billing/outstanding/{invoice.Id}/remind", null);
        Assert.Equal(HttpStatusCode.OK, remind.StatusCode);
        var card = await staff.PostAsync($"/api/billing/accounts/{account.Id}/ask-new-card", null);
        Assert.Equal(HttpStatusCode.OK, card.StatusCode);
        var mails = factory.Emails.Sent.Where(e => e.To == "accounts@practice.test").ToList();
        Assert.Contains(mails, m => m.Text.Contains("https://billing.stripe.test/p/login/kavanii"));
        Assert.Equal(2, await factory.WithDb(db => db.BillingReminders.CountAsync(r => r.AccountId == account.Id && r.Outcome == "sent")));
        var actions = await factory.WithDb(db => db.AuditEvents.Select(e => e.Action).ToListAsync());
        Assert.Contains(MoneyAuditActions.Reminder, actions);
        Assert.Contains(MoneyAuditActions.NewCard, actions);

        // A paid invoice gets no reminder.
        var paid = await PaidInvoice(factory, account, 1000);
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PostAsync($"/api/billing/outstanding/{paid.Id}/remind", null)).StatusCode);
    }

    // ---------- Export ----------

    [Fact]
    public async Task Exports_need_permission_protect_against_formulas_and_follow_xero_columns()
    {
        using var factory = new BackOfficeFactory();
        var staff = await factory.SignedInClient(StaffRole.Billing);
        var account = await Customer(factory, a => a.PracticeName = "=HYPERLINK(\"http://evil\")");
        var day = DateTime.UtcNow.Date.AddDays(-1);
        var invoice = await PaidInvoice(factory, account, 11000, date: day);
        var range = $"from={day:yyyy-MM-dd}&to={DateTime.UtcNow:yyyy-MM-dd}";

        var xero = await staff.GetAsync($"/api/billing/export/xero.csv?{range}");
        Assert.Equal(HttpStatusCode.OK, xero.StatusCode);
        var lines = (await xero.Content.ReadAsStringAsync()).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("ContactName,EmailAddress,InvoiceNumber,InvoiceDate,DueDate,Description,Quantity,UnitAmount,AccountCode,TaxType,Currency", lines[0]);
        var line = lines.Single(l => l.Contains(invoice.Number!));
        Assert.StartsWith("\"'=HYPERLINK", line);
        Assert.Contains(",100.00,200,GST on Income,AUD", line);

        foreach (var kind in AccountingExport.Kinds)
            Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync($"/api/billing/export/{kind}.csv?{range}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await staff.GetAsync($"/api/billing/export/secrets.csv?{range}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.GetAsync("/api/billing/export/invoices.csv")).StatusCode);
        Assert.True(await factory.WithDb(db => db.AuditEvents.CountAsync(e => e.Action == MoneyAuditActions.Export)) >= 7);

        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync($"/api/billing/export/invoices.csv?{range}")).StatusCode);
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+61", "'+61")]
    [InlineData("-2", "'-2")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("Plain", "Plain")]
    public void Csv_cells_are_safe(string value, string expected) => Assert.Equal(expected, AccountingExport.Cell(value));

    // ---------- Settings, permissions and roles ----------

    [Fact]
    public async Task Money_settings_are_checked_and_saved_by_people_who_set_prices()
    {
        using var factory = new BackOfficeFactory();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var billing = await factory.SignedInClient(StaffRole.Billing);

        var defaults = await Json(await billing.GetAsync("/api/billing/money-settings"));
        Assert.Equal(20000, defaults.GetProperty("approvalThresholdCents").GetInt64());
        Assert.Equal(2, defaults.GetProperty("aiCreditCents").GetInt32());
        Assert.Equal(19, defaults.GetProperty("smsCreditCents").GetInt32());
        Assert.Equal([1, 7, 14], defaults.GetProperty("reminderDays").EnumerateArray().Select(d => d.GetInt32()).ToArray());
        Assert.Equal("200", defaults.GetProperty("accountCodeSubscription").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, (await billing.PutAsJsonAsync("/api/billing/money-settings", new { approvalThresholdCents = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync("/api/billing/money-settings", new { approvalThresholdCents = -5 })).StatusCode);
        var saved = await owner.PutAsJsonAsync("/api/billing/money-settings", new { approvalThresholdCents = 50000, reminderDays = new[] { 14, 3 } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var back = await Json(await billing.GetAsync("/api/billing/money-settings"));
        Assert.Equal(50000, back.GetProperty("approvalThresholdCents").GetInt64());
        Assert.Equal([3, 14], back.GetProperty("reminderDays").EnumerateArray().Select(d => d.GetInt32()).ToArray());
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == MoneyAuditActions.Settings)));
    }

    [Fact]
    public void Finance_roles_hold_the_right_money_permissions()
    {
        var roles = StaffRoleDefinition.Seed.ToDictionary(r => r.Name, r => Perms.Decode(r.Permissions));
        var finance = roles["Finance admin"];
        Assert.Contains(Perms.MoneyEdit, finance);
        Assert.Contains(Perms.MoneyApprove, finance);
        Assert.Contains(Perms.ExportView, finance);
        var success = roles["Customer success"];
        Assert.DoesNotContain(Perms.MoneyEdit, success);
        Assert.DoesNotContain(Perms.MoneyApprove, success);
        var auditor = roles["Read-only auditor"];
        Assert.Contains(Perms.ExportView, auditor);
        Assert.Contains(Perms.OutstandingView, auditor);
        Assert.DoesNotContain(auditor, p => p.EndsWith(":edit"));
        foreach (var key in new[] { Perms.MoneyEdit, Perms.MoneyApprove, Perms.OutstandingView, Perms.OutstandingEdit, Perms.ExportView })
            Assert.Contains(key, Perms.All);
    }

    [Fact]
    public async Task A_read_only_auditor_can_look_and_export_but_not_change_money()
    {
        using var factory = new BackOfficeFactory();
        var auditorRole = StaffRoleDefinition.Seed.Single(r => r.Name == "Read-only auditor").Id;
        var auditor = await factory.SignedInClientAs(auditorRole);
        var account = await Customer(factory);
        var invoice = await OpenInvoice(factory, account, 1000, 3);

        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync("/api/billing/outstanding")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync("/api/billing/invoices")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync($"/api/billing/export/invoices.csv?from=2026-01-01&to=2026-12-31")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Ask(auditor, account, new { kind = "one_off_charge", amountCents = 100, description = "x", reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostAsync($"/api/billing/outstanding/{invoice.Id}/remind", null)).StatusCode);
    }

    [Fact]
    public async Task Invoices_list_joins_stripe_and_zoho_history()
    {
        using var factory = new BackOfficeFactory();
        var staff = await factory.SignedInClient(StaffRole.Billing);
        var account = await Customer(factory);
        await PaidInvoice(factory, account, 11000);
        await factory.WithDb(async db =>
        {
            db.ImportedInvoices.Add(new ImportedInvoice
            {
                AccountId = account.Id, Source = "zoho", Kind = ImportedDocumentKinds.Invoice, Number = "INV-000123",
                Date = DateTime.UtcNow.AddYears(-1), TotalIncGstCents = 9350, BalanceCents = 0, Status = "paid",
                ImportedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });

        var page = await Json(await staff.GetAsync($"/api/billing/invoices?accountId={account.Id}"));
        Assert.Equal(2, page.GetProperty("total").GetInt32());
        var sources = page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("source").GetString()).ToList();
        Assert.Contains("stripe", sources);
        Assert.Contains("zoho", sources);
        var stripeOnly = await Json(await staff.GetAsync($"/api/billing/invoices?accountId={account.Id}&source=stripe"));
        Assert.Equal(1, stripeOnly.GetProperty("total").GetInt32());
    }
}
