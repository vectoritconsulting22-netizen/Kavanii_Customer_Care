using System.Net;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Notices;

public sealed record NoticeQueueResult(NoticeSend? Send, bool Created, string? Skipped);

public sealed record NoticeDeliverResult(int Sent, int Retrying, int Failed, int Held);

/// <summary>
/// The one sender of billing notices. A notice is made once (its id is deterministic), filled in from the trigger's
/// current template version, then posted to Kavanii's notices endpoint, which delivers it by bell, email and (critical
/// only) SMS to the practice's owners. Only when the practice has no Kavanii owner to reach (or Kavanii isn't connected)
/// is it emailed directly to the billing email instead. Failures are tried again with a growing wait for up to two days.
/// Practices held back (test and QA practices) never get one.
/// </summary>
public sealed class NoticeService(
    BackOfficeDbContext db,
    KavaniiServiceClient kavanii,
    IEmailSender email,
    IOptionsMonitor<EmailOptions> emailOptions,
    IOptionsMonitor<StripeOptions> stripeOptions,
    IStripeGateway stripe,
    BillingService billing,
    AuditLog audit,
    TimeProvider clock,
    ILogger<NoticeService> logger)
{
    public const string AuditSend = "notices.send";
    public const string AuditResend = "notices.resend";
    public const string AuditRule = "notices.rule";
    public const string AuditTemplate = "notices.template";
    public const string AuditHold = "notices.hold";

    public static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan LongestRetry = TimeSpan.FromHours(1);
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(2);
    public const int BatchSize = 50;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public static TimeSpan Backoff(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(FirstRetry.TotalSeconds * Math.Pow(2, Math.Clamp(attempts - 1, 0, 20)), LongestRetry.TotalSeconds));

    // ---------- Rules and templates ----------

    /// <summary>Makes any missing rule and its first template from <see cref="NoticeTriggers.All"/>. Saves when it adds.</summary>
    public static async Task EnsureRulesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var rules = await db.Set<NoticeRule>().Select(r => r.Trigger).ToListAsync(ct);
        var templates = await db.Set<NoticeTemplate>().Select(t => t.Trigger).Distinct().ToListAsync(ct);
        var added = false;
        foreach (var t in NoticeTriggers.All)
        {
            if (!rules.Contains(t.Key))
            {
                db.Set<NoticeRule>().Add(new NoticeRule
                {
                    Trigger = t.Key, Enabled = t.Enabled, Severity = t.Severity, Channels = t.Channels, Days = t.Days,
                    TemplateVersion = 1, UpdatedBy = "Kavanii default", UpdatedUtc = now,
                });
                added = true;
            }
            if (!templates.Contains(t.Key))
            {
                db.Set<NoticeTemplate>().Add(new NoticeTemplate
                {
                    Trigger = t.Key, Version = 1, Title = t.Title, Message = t.Message, Link = NoticeTriggers.DefaultLink,
                    CreatedBy = "Kavanii default", CreatedUtc = now,
                });
                added = true;
            }
        }
        if (!added) return;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another request made them a moment ago.
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>The channels a rule may use: SMS only for critical notices.</summary>
    public static string[] AllowedChannels(string severity, string channels) =>
        NoticeChannels.Parse(channels).Where(c => c != NoticeChannels.Sms || severity == NoticeSeverities.Critical).ToArray();

    // ---------- Making a notice ----------

    /// <summary>
    /// Makes the notice for this account, trigger and period, unless it already exists (then that one is returned) or the
    /// rule is off (manual notices go out whatever the switch says). Saves.
    /// </summary>
    public async Task<NoticeQueueResult> QueueAsync(BillingAccount account, string trigger, string period, NoticeValues values,
        string createdBy, string? relatedId = null, string? emailLink = null, bool manual = false, CancellationToken ct = default)
    {
        var noticeId = NoticeText.NoticeId(trigger, account.Id, period);
        var existing = await db.Set<NoticeSend>().FirstOrDefaultAsync(s => s.NoticeId == noticeId, ct);
        if (existing is not null) return new NoticeQueueResult(existing, false, null);

        await EnsureRulesAsync(db, Now, ct);
        var rule = await db.Set<NoticeRule>().AsNoTracking().FirstOrDefaultAsync(r => r.Trigger == trigger, ct);
        if (rule is null) return new NoticeQueueResult(null, false, "That notice doesn't exist.");
        if (!rule.Enabled && !manual) return new NoticeQueueResult(null, false, "That notice is switched off.");
        var template = await db.Set<NoticeTemplate>().AsNoTracking()
                           .FirstOrDefaultAsync(t => t.Trigger == trigger && t.Version == rule.TemplateVersion, ct)
                       ?? await db.Set<NoticeTemplate>().AsNoTracking().Where(t => t.Trigger == trigger)
                           .OrderByDescending(t => t.Version).FirstAsync(ct);
        var channels = AllowedChannels(rule.Severity, rule.Channels);
        if (channels.Length == 0) channels = [NoticeChannels.Bell];

        var now = Now;
        var send = new NoticeSend
        {
            NoticeId = noticeId,
            AccountId = account.Id,
            PracticeId = account.PracticeId,
            Trigger = trigger,
            Period = NoticeText.Cut(period, 40),
            Severity = rule.Severity,
            Channels = NoticeChannels.Join(channels),
            TemplateVersion = template.Version,
            Title = NoticeText.Cut(NoticeText.Fill(template.Title, values).Trim(), NoticeText.MaxTitle),
            Message = NoticeText.Cut(NoticeText.Fill(template.Message, values).Trim(), NoticeText.MaxMessage),
            Link = template.Link,
            EmailLink = emailLink is null ? null : NoticeText.Cut(emailLink, 1000),
            RelatedId = relatedId,
            Status = account.NoticesHeld ? NoticeSendStatuses.Held : NoticeSendStatuses.Pending,
            LastError = account.NoticesHeld ? HeldMessage(account) : null,
            NextAttemptUtc = now,
            CreatedBy = NoticeText.Cut(createdBy, 200),
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        db.Set<NoticeSend>().Add(send);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Made a moment ago by another run: use that one.
            db.Entry(send).State = EntityState.Detached;
            var made = await db.Set<NoticeSend>().FirstAsync(s => s.NoticeId == noticeId, ct);
            return new NoticeQueueResult(made, false, null);
        }
        return new NoticeQueueResult(send, true, null);
    }

    private static string HeldMessage(BillingAccount a) =>
        NoticeText.Cut("Held back: notices are switched off for this practice" +
                       (string.IsNullOrWhiteSpace(a.NoticesHeldReason) ? "." : $" ({a.NoticesHeldReason})."), 500);

    // ---------- Sending ----------

    /// <summary>Sends every notice that is due (new ones and retries). One batch.</summary>
    public async Task<NoticeDeliverResult> DeliverDueAsync(CancellationToken ct)
    {
        var now = Now;
        var due = await db.Set<NoticeSend>().Where(s => NoticeSendStatuses.Due.Contains(s.Status) && s.NextAttemptUtc <= now)
            .OrderBy(s => s.NextAttemptUtc).ThenBy(s => s.Id).Take(BatchSize).ToListAsync(ct);
        int sent = 0, retrying = 0, failed = 0, held = 0;
        var owners = new Dictionary<Guid, OwnerCheck>();
        foreach (var send in due)
        {
            await DeliverAsync(send, owners, ct);
            switch (send.Status)
            {
                case NoticeSendStatuses.Sent: sent++; break;
                case NoticeSendStatuses.Retrying: retrying++; break;
                case NoticeSendStatuses.Held: held++; break;
                default: failed++; break;
            }
        }
        return new NoticeDeliverResult(sent, retrying, failed, held);
    }

    private sealed record OwnerCheck(bool Reachable, IReadOnlyList<string> Emails, string? Error);

    /// <summary>Sends one notice now (or tries again). Saves and audits the outcome.</summary>
    public Task DeliverAsync(NoticeSend send, CancellationToken ct) => DeliverAsync(send, new Dictionary<Guid, OwnerCheck>(), ct);

    private async Task DeliverAsync(NoticeSend send, Dictionary<Guid, OwnerCheck> owners, CancellationToken ct)
    {
        var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.Id == send.AccountId, ct);
        var now = Now;
        if (account is null)
        {
            Finish(send, NoticeSendStatuses.Failed, "The billing account no longer exists.", now);
            await db.SaveChangesAsync(ct);
            return;
        }
        if (account.NoticesHeld)
        {
            Finish(send, NoticeSendStatuses.Held, HeldMessage(account), now);
            await db.SaveChangesAsync(ct);
            return;
        }

        await db.Entry(send).Collection(s => s.Deliveries).LoadAsync(ct);
        send.Attempts++;
        send.LastAttemptUtc = now;

        // Kavanii first. A practice with no owner Kavanii can reach (or no Kavanii connection) gets a direct email instead.
        if (send.Route is null or NoticeRoutes.Kavanii)
        {
            if (!owners.TryGetValue(account.PracticeId, out var check))
            {
                check = await CheckOwnersAsync(account, ct);
                owners[account.PracticeId] = check;
            }
            if (check.Error is not null)
            {
                await RetryOrGiveUpAsync(send, account, check.Error, now, ct);
                return;
            }
            send.Route = check.Reachable ? NoticeRoutes.Kavanii : NoticeRoutes.Email;
            if (send.Route == NoticeRoutes.Kavanii)
            {
                await SendToKavaniiAsync(send, account, check.Emails, now, ct);
                return;
            }
        }

        await SendEmailAsync(send, account, now, ct);
    }

    private async Task<OwnerCheck> CheckOwnersAsync(BillingAccount account, CancellationToken ct)
    {
        if (!kavanii.IsConfigured) return new OwnerCheck(false, [], null);
        try
        {
            var summary = await kavanii.GetPracticeSummaryAsync(account.PracticeId, ct);
            var emails = summary?.Owners?.Select(o => o.Email).Where(e => !string.IsNullOrWhiteSpace(e)).ToList() ?? [];
            return new OwnerCheck(summary?.Owners is { Count: > 0 }, emails, null);
        }
        catch (KavaniiServiceException e)
        {
            // Unknown whether there's an owner: try again later rather than risk sending twice.
            return new OwnerCheck(false, [], e.Message);
        }
    }

    private async Task SendToKavaniiAsync(NoticeSend send, BillingAccount account, IReadOnlyList<string> ownerEmails,
        DateTime now, CancellationToken ct)
    {
        try
        {
            var result = await kavanii.PostNoticeAsync(account.PracticeId, new KavaniiNoticeRequest(send.NoticeId, send.Trigger,
                send.Severity, send.Title, send.Message, send.Link, NoticeChannels.Parse(send.Channels)), ct);
            Record(send, result.Deliveries ?? [], now);
        }
        catch (KavaniiServiceException e) when (e.Status == HttpStatusCode.NotFound)
        {
            // Kavanii doesn't know the practice: no owner to reach there.
            send.Route = NoticeRoutes.Email;
            await SendEmailAsync(send, account, now, ct);
            return;
        }
        catch (KavaniiServiceException e) when (e.Status is HttpStatusCode.BadRequest or HttpStatusCode.Conflict
                                                    or HttpStatusCode.UnprocessableEntity or HttpStatusCode.Forbidden)
        {
            Finish(send, NoticeSendStatuses.Failed, "Kavanii refused it: " + e.Message, now);
            await SaveAndAuditAsync(send, account, ct);
            return;
        }
        catch (KavaniiServiceException e)
        {
            await RetryOrGiveUpAsync(send, account, e.Message, now, ct);
            return;
        }

        // The billing email gets a copy of money notices when it isn't one of the owners' addresses.
        await CopyToBillingEmailAsync(send, account, ownerEmails, now, ct);

        var failed = send.Deliveries.Where(d => d.Status == "failed").ToList();
        var allSkipped = send.Deliveries.Count > 0 && send.Deliveries.All(d => d.Status == "skipped");
        if (allSkipped && send.Deliveries.Any(d => (d.Detail ?? "").Contains("test", StringComparison.OrdinalIgnoreCase)))
            Finish(send, NoticeSendStatuses.Held, "Held back by Kavanii (test practice).", now);
        else if (failed.Count > 0)
        {
            await RetryOrGiveUpAsync(send, account,
                $"{failed.Count} deliver{(failed.Count == 1 ? "y" : "ies")} failed ({string.Join(", ", failed.Select(f => f.Channel).Distinct())}).",
                now, ct);
            return;
        }
        else
        {
            Finish(send, NoticeSendStatuses.Sent, null, now);
            send.SentUtc ??= now;
        }
        await SaveAndAuditAsync(send, account, ct);
    }

    private static void Record(NoticeSend send, IEnumerable<KavaniiNoticeDelivery> deliveries, DateTime now)
    {
        foreach (var d in deliveries)
        {
            var channel = NoticeText.Cut((d.Channel ?? "").ToLowerInvariant(), 10);
            var userId = d.UserId is null ? null : NoticeText.Cut(d.UserId, 64);
            var row = send.Deliveries.FirstOrDefault(x => x.Channel == channel && x.UserId == userId && x.Address == null);
            if (row is null)
            {
                row = new NoticeDelivery { Channel = channel, UserId = userId };
                send.Deliveries.Add(row);
            }
            row.Status = NoticeText.Cut((d.Status ?? "").ToLowerInvariant(), 10);
            row.Detail = d.Detail is null ? null : NoticeText.Cut(d.Detail, 300);
            row.Attempts = Math.Max(d.Attempts, 1);
            row.UpdatedUtc = d.UpdatedUtc is { } u ? DateTime.SpecifyKind(u, DateTimeKind.Utc) : now;
        }
    }

    private async Task CopyToBillingEmailAsync(NoticeSend send, BillingAccount account, IReadOnlyList<string> ownerEmails,
        DateTime now, CancellationToken ct)
    {
        var info = NoticeTriggers.Find(send.Trigger);
        var to = account.BillingEmail?.Trim();
        if (info?.MoneyRelated != true || string.IsNullOrEmpty(to)) return;
        if (!NoticeChannels.Parse(send.Channels).Contains(NoticeChannels.Email)) return;
        if (ownerEmails.Any(o => string.Equals(o.Trim(), to, StringComparison.OrdinalIgnoreCase))) return;
        var row = send.Deliveries.FirstOrDefault(d => d.Address != null);
        if (row?.Status == "sent") return;
        await EmailOneAsync(send, account, to, row, now, ct);
    }

    private async Task SendEmailAsync(NoticeSend send, BillingAccount account, DateTime now, CancellationToken ct)
    {
        var to = account.BillingEmail?.Trim();
        if (string.IsNullOrEmpty(to))
        {
            Finish(send, NoticeSendStatuses.Failed,
                "There's no one to send it to: the practice has no owner in Kavanii and no billing email. Add a billing email in Billing details.", now);
            await SaveAndAuditAsync(send, account, ct);
            return;
        }
        var row = send.Deliveries.FirstOrDefault(d => d.Address != null);
        if (row?.Status != "sent") row = await EmailOneAsync(send, account, to, row, now, ct);
        if (row.Status == "sent")
        {
            Finish(send, NoticeSendStatuses.Sent, null, now);
            send.SentUtc ??= now;
            await SaveAndAuditAsync(send, account, ct);
        }
        else await RetryOrGiveUpAsync(send, account, row.Detail ?? "The email couldn't be sent.", now, ct);
    }

    private async Task<NoticeDelivery> EmailOneAsync(NoticeSend send, BillingAccount account, string to, NoticeDelivery? row,
        DateTime now, CancellationToken ct)
    {
        if (row is null)
        {
            row = new NoticeDelivery { Channel = NoticeChannels.Email, Address = NoticeText.Cut(to, 254) };
            send.Deliveries.Add(row);
        }
        row.Attempts++;
        row.UpdatedUtc = now;
        try
        {
            var link = await EmailLinkAsync(send, account, ct);
            var text = $"Hello {account.PracticeName},\n\n{send.Message}\n\n" +
                       (link is null ? "" : $"{link}\n\n") +
                       "Questions? Just reply to this email.\n\nKavanii Billing";
            var domain = emailOptions.CurrentValue.MessageIdDomain;
            await email.SendAsync(new OutboundEmail(to, account.PracticeName, send.Title, text,
                $"<notice-{send.Id}-{row.Attempts}@{domain}>", null), ct);
            row.Status = "sent";
            row.Detail = null;
        }
        catch (Exception e) when (e is System.Net.Mail.SmtpException or InvalidOperationException or IOException
                                      or HttpRequestException or StripeGatewayException)
        {
            logger.LogWarning("A notice email to practice {PracticeId} couldn't be sent: {Error}", account.PracticeId, e.Message);
            row.Status = "failed";
            row.Detail = e is StripeGatewayException ? NoticeText.Cut(e.Message, 300) : "The email couldn't be sent. It will be tried again.";
        }
        return row;
    }

    /// <summary>The full address for a direct email: the one stored, a fresh portal link, or the app's address.</summary>
    private async Task<string?> EmailLinkAsync(NoticeSend send, BillingAccount account, CancellationToken ct)
    {
        if (send.EmailLink == "portal")
        {
            var lasting = stripeOptions.CurrentValue.PortalLoginUrl;
            if (!string.IsNullOrWhiteSpace(lasting)) return "Update your card or bank account here:\n" + lasting.Trim();
            if (account.StripeCustomerId is null || !stripe.IsConfigured) return AppLink(send.Link);
            var returnUrl = billing.ReturnUrls.FirstOrDefault() ?? "https://app.kavanii.com.au";
            var url = await stripe.CreatePortalSessionAsync(account.StripeCustomerId, returnUrl,
                stripeOptions.CurrentValue.PortalConfigurationId, ct);
            return "Update your card or bank account here (this link is for you only and stops working after a short time):\n" + url;
        }
        if (!string.IsNullOrWhiteSpace(send.EmailLink)) return send.EmailLink;
        return AppLink(send.Link);
    }

    /// <summary>"Open Kavanii: https://app.../settings/subscription", from the first allowed return address's site.</summary>
    private string? AppLink(string path)
    {
        var first = billing.ReturnUrls.FirstOrDefault();
        if (!Uri.TryCreate(first, UriKind.Absolute, out var uri)) return null;
        return $"Open Kavanii: {uri.GetLeftPart(UriPartial.Authority)}{path}";
    }

    private async Task RetryOrGiveUpAsync(NoticeSend send, BillingAccount account, string error, DateTime now, CancellationToken ct)
    {
        if (now - send.CreatedUtc >= GiveUpAfter)
            Finish(send, NoticeSendStatuses.Failed, $"Gave up after {send.Attempts} tries over two days. Last problem: {error}", now);
        else
        {
            send.Status = NoticeSendStatuses.Retrying;
            send.LastError = NoticeText.Cut(error, 500);
            send.NextAttemptUtc = now + Backoff(send.Attempts);
            send.UpdatedUtc = now;
            logger.LogWarning("Notice {NoticeId} not sent yet (try {Attempts}): {Error}", send.NoticeId, send.Attempts, error);
        }
        await SaveAndAuditAsync(send, account, ct);
    }

    private static void Finish(NoticeSend send, string status, string? error, DateTime now)
    {
        send.Status = status;
        send.LastError = error is null ? null : NoticeText.Cut(error, 500);
        send.UpdatedUtc = now;
    }

    /// <summary>Saves, and audits a notice once it is sent, held back or given up on (retries aren't audited one by one).</summary>
    private async Task SaveAndAuditAsync(NoticeSend send, BillingAccount account, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        if (send.Status == NoticeSendStatuses.Retrying && send.Attempts > 1) return;
        var how = send.Route == NoticeRoutes.Email ? "by email to the billing email (no Kavanii owner to reach)" : "through Kavanii";
        var status = send.Status switch
        {
            NoticeSendStatuses.Sent => AuditStatus.Success,
            NoticeSendStatuses.Held => "held",
            NoticeSendStatuses.Retrying => "retrying",
            _ => AuditStatus.Failure,
        };
        var detail = send.Status switch
        {
            NoticeSendStatuses.Sent => $"Sent \"{send.Title}\" {how} ({send.Channels}, wording v{send.TemplateVersion}).",
            NoticeSendStatuses.Held => send.LastError ?? "Held back.",
            NoticeSendStatuses.Retrying => $"Not sent yet; trying again. {send.LastError}",
            _ => $"Not sent: {send.LastError}",
        };
        await audit.WriteAsync(AuditActorTypes.System, "billing-notices", "Billing notices", AuditSend,
            $"{account.PracticeName} ({account.PracticeId}) {send.NoticeId}", status, detail);
    }

    /// <summary>
    /// Asks Kavanii how a notice's deliveries stand now (no new delivery is made). Returns false when there was nothing to
    /// ask (a direct email, or Kavanii doesn't know it). Saves.
    /// </summary>
    public async Task<bool> RefreshAsync(NoticeSend send, CancellationToken ct)
    {
        if (send.Route != NoticeRoutes.Kavanii || !kavanii.IsConfigured) return false;
        var result = await kavanii.GetNoticeAsync(send.PracticeId, send.NoticeId, ct);
        if (result is null) return false;
        await db.Entry(send).Collection(s => s.Deliveries).LoadAsync(ct);
        Record(send, result.Deliveries ?? [], Now);
        send.UpdatedUtc = Now;
        await db.SaveChangesAsync(ct);
        return true;
    }
    /// <summary>The plan's name, or null.</summary>
    public async Task<string?> PlanNameAsync(string? code, CancellationToken ct) => code is null ? null
        : await db.Plans.AsNoTracking().Where(p => p.Code == code).Select(p => p.Name).FirstOrDefaultAsync(ct);

    /// <summary>A notice that failed (or that has a failed delivery) can be sent again.</summary>
    public static bool CanResend(NoticeSend send) =>
        send.Status == NoticeSendStatuses.Failed ||
        (send.Status == NoticeSendStatuses.Sent && send.Deliveries.Any(d => d.Status == "failed"));

    /// <summary>
    /// Sends a failed notice again now, with the same notice id, so Kavanii only retries the deliveries that failed.
    /// Saves; the outcome is audited by the send. False when there's nothing to resend.
    /// </summary>
    public async Task<bool> ResendAsync(NoticeSend send, CancellationToken ct)
    {
        await db.Entry(send).Collection(s => s.Deliveries).LoadAsync(ct);
        if (!CanResend(send)) return false;
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == send.AccountId, ct);
        if (account is { NoticesHeld: true }) return false;
        send.Status = NoticeSendStatuses.Pending;
        send.LastError = null;
        send.NextAttemptUtc = Now;
        // A fresh two days of tries from now.
        send.CreatedUtc = Now;
        await DeliverAsync(send, ct);
        return true;
    }
}
