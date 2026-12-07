using System.Globalization;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

public sealed record ReminderRunResult(int Checked, int Sent, int Failed, int Skipped);

public sealed record ReminderSendResult(bool Ok, string Message, BillingReminder? Reminder);

/// <summary>
/// Payment reminders and "new card details" requests for unpaid invoices (decision D17: the Back Office owns these notices).
/// Since Phase 4 they go through the notice rules and templates (<see cref="Notices.NoticeService"/>): Kavanii delivers
/// them to the practice owners by bell and email, and they are emailed directly only when the practice has no Kavanii
/// owner to reach. There is one sender, so nothing goes twice. The daily run sends the latest reminder step an invoice has
/// reached, once per invoice and step; never for a disputed, void or paid invoice, and it checks with Stripe first so a
/// just-paid invoice gets nothing. Every reminder is recorded here and in the notice log.
/// </summary>
public sealed class BillingReminderService(
    BackOfficeDbContext db,
    IStripeGateway stripe,
    Notices.NoticeService notices,
    TimeProvider clock,
    ILogger<BillingReminderService> logger)
{
    public const string JobName = "Daily reminders";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Whole days past the day the invoice was due (0 when not yet overdue).</summary>
    public static int DaysOverdue(DateTime dueOn, DateTime now) => Math.Max(0, (now.Date - dueOn.Date).Days);

    /// <summary>current, 1-30, 31-60, 61-90 or 90+.</summary>
    public static string Bucket(int daysOverdue) => daysOverdue switch
    {
        <= 0 => "current",
        <= 30 => "1-30",
        <= 60 => "31-60",
        <= 90 => "61-90",
        _ => "90+",
    };

    public static readonly string[] Buckets = ["current", "1-30", "31-60", "61-90", "90+"];

    /// <summary>The latest reminder step an invoice this overdue has reached, or null for none yet.</summary>
    public static int? StepFor(int daysOverdue, IReadOnlyList<int> steps) =>
        steps.Where(d => d <= daysOverdue).Select(d => (int?)d).Max();

    public static string DedupeKey(long invoiceRowId, int step) => $"inv:{invoiceRowId}:day:{step}";

    /// <summary>The notice period for a reminder step (the notice id is bo-payment_overdue-&lt;account&gt;-inv&lt;row&gt;-d&lt;step&gt;).</summary>
    public static string NoticePeriod(long invoiceRowId, int step) => $"inv{invoiceRowId}-d{step}";

    /// <summary>Invoice rows with an open dispute on their payment.</summary>
    public async Task<HashSet<long>> DisputedInvoiceIdsAsync(CancellationToken ct)
    {
        var open = await db.BillingDisputes.AsNoTracking().Where(d => DisputeStatuses.Open.Contains(d.Status))
            .Select(d => new { d.BillingInvoiceId, d.ChargeId, d.PaymentIntentId }).ToListAsync(ct);
        var ids = open.Where(d => d.BillingInvoiceId is not null).Select(d => d.BillingInvoiceId!.Value).ToHashSet();
        var charges = open.Where(d => d.ChargeId is not null).Select(d => d.ChargeId!).ToList();
        var intents = open.Where(d => d.PaymentIntentId is not null).Select(d => d.PaymentIntentId!).ToList();
        if (charges.Count + intents.Count > 0)
            ids.UnionWith(await db.BillingInvoices.AsNoTracking()
                .Where(i => (i.ChargeId != null && charges.Contains(i.ChargeId)) || (i.PaymentIntentId != null && intents.Contains(i.PaymentIntentId)))
                .Select(i => i.Id).ToListAsync(ct));
        return ids;
    }

    /// <summary>The daily run. One at a time. Nothing is sent while the "Invoice overdue" notice is switched off.</summary>
    public async Task<ReminderRunResult> RunAsync(CancellationToken ct)
    {
        var settings = await MoneySettings.ReadAsync(db, ct);
        if (settings.ReminderDays.Count == 0) return new ReminderRunResult(0, 0, 0, 0);
        await Notices.NoticeService.EnsureRulesAsync(db, Now, ct);
        var rule = await db.Set<Notices.NoticeRule>().AsNoTracking()
            .FirstOrDefaultAsync(r => r.Trigger == Notices.NoticeTriggers.PaymentOverdue, ct);
        if (rule is not { Enabled: true }) return new ReminderRunResult(0, 0, 0, 0);
        var now = Now;
        var disputed = await DisputedInvoiceIdsAsync(ct);
        var open = await db.BillingInvoices.Where(i => i.Status == "open" && i.AmountRemainingCents > 0).ToListAsync(ct);
        int sent = 0, failed = 0, skipped = 0;

        foreach (var invoice in open)
        {
            if (disputed.Contains(invoice.Id)) { skipped++; continue; }
            var step = StepFor(DaysOverdue(invoice.DueOn, now), settings.ReminderDays);
            if (step is null) continue;
            var key = DedupeKey(invoice.Id, step.Value);
            if (await db.BillingReminders.AnyAsync(r => r.DedupeKey == key, ct)) continue;

            if (!await StillOwedAsync(invoice, ct)) { skipped++; continue; }
            var account = await db.BillingAccounts.FirstAsync(a => a.Id == invoice.AccountId, ct);
            if (account.NoticesHeld) { skipped++; continue; }
            var result = await SendReminderAsync(invoice, account, ReminderKinds.Overdue, step, key, null, JobName, ct);
            if (result.Ok) sent++;
            else failed++;
        }
        return new ReminderRunResult(open.Count, sent, failed, skipped);
    }

    /// <summary>Asks Stripe for the invoice as it is now (when connected). False when it's no longer owed.</summary>
    public async Task<bool> StillOwedAsync(BillingInvoice invoice, CancellationToken ct)
    {
        if (stripe.IsConfigured)
        {
            try
            {
                var fresh = await stripe.GetInvoiceAsync(invoice.StripeInvoiceId, ct);
                if (fresh is not null)
                {
                    await new MoneyMirror(db, clock).UpsertInvoiceAsync(invoice.AccountId, fresh, null, ct);
                    await db.SaveChangesAsync(ct);
                }
            }
            catch (StripeGatewayException e)
            {
                logger.LogWarning("Couldn't check invoice {Invoice} with Stripe before a reminder: {Error}", invoice.StripeInvoiceId, e.Message);
            }
        }
        return invoice.Status == "open" && invoice.AmountRemainingCents > 0;
    }

    public const string NoRecipient = "There's no one to send it to. Add a billing email in Billing details.";

    /// <summary>
    /// Sends a payment reminder for the invoice through the notice rules ("Invoice overdue"). The daily run passes the step
    /// and its dedupe key; a reminder by hand gets its own notice each time. Recorded as a reminder row.
    /// </summary>
    public async Task<ReminderSendResult> SendReminderAsync(BillingInvoice invoice, BillingAccount account, string kind,
        int? step, string? dedupeKey, string? staffId, string staffName, CancellationToken ct)
    {
        var now = Now;
        var plan = account.PlanCode is null ? null : await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == account.PlanCode, ct);
        var values = new Notices.NoticeValues(account.PracticeName, plan?.Name, MoneyMirror.Money(invoice.AmountRemainingCents),
            Date: Day(invoice.DueOn), Link: Notices.NoticeTriggers.DefaultLink);
        var period = step is { } s ? NoticePeriod(invoice.Id, s) : $"inv{invoice.Id}-m{now:yyyyMMddHHmmss}";
        var queued = await notices.QueueAsync(account, Notices.NoticeTriggers.PaymentOverdue, period, values, staffName,
            invoice.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), invoice.HostedUrl is null ? null : "See and pay the invoice here:\n" + invoice.HostedUrl,
            manual: step is null, ct);
        return await FinishAsync(account, invoice, kind, step, dedupeKey, queued, staffId, staffName, ct);
    }

    /// <summary>Asks the practice to update their card or bank account ("New card details asked for").</summary>
    public async Task<ReminderSendResult> SendNewCardAsync(BillingAccount account, string? staffId, string staffName,
        CancellationToken ct)
    {
        if (account.StripeCustomerId is null)
            return new ReminderSendResult(false, "This practice isn't set up in Stripe yet, so there are no card details to update.", null);
        var now = Now;
        var values = new Notices.NoticeValues(account.PracticeName, Link: Notices.NoticeTriggers.DefaultLink);
        var queued = await notices.QueueAsync(account, Notices.NoticeTriggers.CardUpdateRequest, $"m{now:yyyyMMddHHmmssfff}", values,
            staffName, emailLink: "portal", manual: true, ct: ct);
        return await FinishAsync(account, null, ReminderKinds.NewCard, null, null, queued, staffId, staffName, ct);
    }

    private async Task<ReminderSendResult> FinishAsync(BillingAccount account, BillingInvoice? invoice, string kind, int? step,
        string? dedupeKey, Notices.NoticeQueueResult queued, string? staffId, string staffName, CancellationToken ct)
    {
        var send = queued.Send;
        if (send is null) return new ReminderSendResult(false, queued.Skipped ?? "The notice couldn't be made.", null);
        if (Notices.NoticeSendStatuses.Due.Contains(send.Status)) await notices.DeliverAsync(send, ct);

        var now = Now;
        var to = send.Route == Notices.NoticeRoutes.Email
            ? send.Deliveries.FirstOrDefault(d => d.Address != null)?.Address
            : send.Route == Notices.NoticeRoutes.Kavanii ? "Kavanii (practice owners)" : null;
        var outcome = send.Status switch
        {
            Notices.NoticeSendStatuses.Sent => "sent",
            Notices.NoticeSendStatuses.Retrying or Notices.NoticeSendStatuses.Pending => "queued",
            Notices.NoticeSendStatuses.Held => "held",
            _ => "failed",
        };
        var row = new BillingReminder
        {
            AccountId = account.Id,
            BillingInvoiceId = invoice?.Id,
            Kind = kind,
            Step = step,
            SentTo = to is null ? null : Cut(to, 254),
            SentById = Cut(staffId, 64),
            SentByName = Cut(staffName, 200),
            SentUtc = now,
            Outcome = outcome,
            Error = outcome is "sent" ? null : Cut(send.LastError, 500),
            // A sent or still-trying notice holds its step (the notice engine does the retries), so it's never made twice.
            DedupeKey = outcome is "sent" or "queued" ? dedupeKey : null,
        };
        if (outcome is "sent" && invoice is not null) invoice.LastReminderUtc = now;
        db.BillingReminders.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.Entry(row).State = EntityState.Detached;
            return new ReminderSendResult(true, "That reminder was already sent.", null);
        }

        var message = outcome switch
        {
            "sent" when kind == ReminderKinds.NewCard => $"Asked for new card details: {Where(send, to)}.",
            "sent" => $"Reminder sent: {Where(send, to)}.",
            "queued" => "Kavanii couldn't take it just now. It will be tried again on its own.",
            "held" => send.LastError ?? "Held back: notices are switched off for this practice.",
            _ => send.LastError ?? NoRecipient,
        };
        return new ReminderSendResult(outcome is "sent" or "queued", message, row);
    }

    private static string Where(Notices.NoticeSend send, string? to) =>
        send.Route == Notices.NoticeRoutes.Email ? $"by email to {to}" : "through Kavanii to the practice owners";

    private static string Day(DateTime value) => value.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("en-AU"));

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
