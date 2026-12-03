using Kavanii.BackOffice.Api.ContactCentre;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>What happened for one recipient: sent (or simulated), or skipped and why.</summary>
public sealed record SendOutcome(bool Sent, string? Skipped)
{
    public static SendOutcome Done { get; } = new(true, null);

    public static SendOutcome Skip(string reason) => new(false, reason);
}

/// <summary>What one message is: its kind, the never-twice key, and what it belongs to.</summary>
public sealed record MessagePlan(string Kind, string DedupeKey, Guid? CampaignId = null, Guid? BatchId = null,
    Guid? SequenceId = null, Guid? StepId = null, string? AppendText = null);

/// <summary>
/// Sends one marketing email or SMS to one subscriber, after checking consent and unsubscribes at that moment. The
/// message row is saved (with its unique never-twice key) before anything goes out, so a step or a piece of content
/// can never reach the same person twice, even if two sends race. Without an email provider or Twilio, everything is
/// checked and recorded as "simulated", and nothing leaves the server.
/// </summary>
public sealed class EngageSender(BackOfficeDbContext db, MarketingSettings marketing, EngageSettings settings,
    IMarketingEmailSender email, UnsubscribeTokens tokens, ITwilioGateway twilio, IOptionsMonitor<TwilioOptions> twilioOptions,
    TimeProvider clock, ILogger<EngageSender> logger, IConfiguration configuration)
{
    public bool EmailIsReal => email.SendsRealEmail;

    public bool SmsIsReal => twilioOptions.CurrentValue.IsConfigured;

    /// <summary>Why no marketing email can go out at all right now (missing settings), or null.</summary>
    public string? EmailBlocked()
    {
        var missing = settings.MissingForEmail(marketing);
        return missing.Count == 0
            ? null
            : $"Marketing email needs the sender's name, postal address and a public address for unsubscribe links. Add: {string.Join(", ", missing)}.";
    }

    public async Task<HashSet<string>> SuppressedAsync(string channel, CancellationToken ct)
    {
        var kind = channel == "sms" ? "phone" : "email";
        return (await db.Set<MarketingSuppression>().AsNoTracking().Where(s => s.Kind == kind).Select(s => s.Value)
            .ToListAsync(ct)).ToHashSet();
    }

    private async Task<bool> AlreadyAsync(string key, CancellationToken ct) =>
        await db.Set<MarketingMessage>().AnyAsync(m => m.DedupeKey == key, ct);

    /// <summary>Saves the message row first. False when the never-twice key already exists (someone else got there first).</summary>
    private async Task<bool> ClaimAsync(MarketingMessage m, CancellationToken ct)
    {
        db.Set<MarketingMessage>().Add(m);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            db.Entry(m).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<SendOutcome> EmailAsync(MarketingSubscriber s, ContentDraft d, MessagePlan plan, bool suppressed,
        CancellationToken ct)
    {
        if (EmailBlocked() is { } blocked) return SendOutcome.Skip(blocked);
        // With Mailchimp connected and chosen, tag broadcasts go through it (MailchimpEndpoints); sequences stay here.
        if (plan.Kind == MessageKinds.Broadcast && MailchimpSettings.From(configuration).SendsBroadcasts)
            return SendOutcome.Skip(MailchimpSettings.BroadcastsGoThroughMailchimp);
        if (await Automation.StoppedAsync(db, AutomationStops.Outbound, ct) is { } stopped) return SendOutcome.Skip(stopped);
        if (await UsageCosts.CapReachedAsync(db, UsageCategories.Email, clock.GetUtcNow().UtcDateTime, ct) is { } capped)
            return SendOutcome.Skip(capped);
        if (EngageRules.CannotSendContent(d, "email") is { } bad) return SendOutcome.Skip(bad);
        if (EngageRules.CannotMessage(s, "email", suppressed) is { } reason) return SendOutcome.Skip(reason);
        if (await AlreadyAsync(plan.DedupeKey, ct)) return SendOutcome.Skip("Already sent");

        var now = clock.GetUtcNow().UtcDateTime;
        var token = EngageRules.NewToken();
        var baseUrl = marketing.PublicBaseUrl!;
        var unsubscribe = $"{baseUrl}{EngagePaths.Unsubscribe}?t={Uri.EscapeDataString(tokens.Create("email", s.Email!))}";
        var content = plan.AppendText is null ? d : new ContentDraft { Title = d.Title, Body = d.Body.TrimEnd() + "\n\n" + plan.AppendText };
        var rendered = EngageRules.RenderEmail(content, s, marketing.SenderName!, settings.PostalAddress!, unsubscribe,
            i => $"{baseUrl}{EngagePaths.Click}/{token}/{i}", $"{baseUrl}{EngagePaths.Open}/{token}");
        var message = new MarketingMessage
        {
            Channel = "email", Kind = plan.Kind, SubscriberId = s.Id, Address = s.Email!, ContentDraftId = d.Id,
            CampaignId = plan.CampaignId, BatchId = plan.BatchId, SequenceId = plan.SequenceId, StepId = plan.StepId,
            DedupeKey = plan.DedupeKey, Status = MessageStatuses.Pending, Token = token,
            Links = string.Join('\n', rendered.Links), CreatedUtc = now,
        };
        if (!await ClaimAsync(message, ct)) return SendOutcome.Skip("Already sent");

        try
        {
            message.ProviderId = await email.SendAsync(new MarketingEmail(s.Email!, s.Name, marketing.SenderName!, rendered.Subject,
                rendered.Text, rendered.Html, new Dictionary<string, string>
                {
                    // One-click unsubscribe (RFC 8058): mail apps POST "List-Unsubscribe=One-Click" to this address.
                    ["List-Unsubscribe"] = $"<{unsubscribe}>",
                    ["List-Unsubscribe-Post"] = "List-Unsubscribe=One-Click",
                }), ct);
            message.Status = email.SendsRealEmail ? MessageStatuses.Sent : MessageStatuses.Simulated;
            message.SentUtc = now;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "A marketing email failed to send (message {Id}).", message.Id);
            message.Status = MessageStatuses.Failed;
            message.Error = "The email provider refused or couldn't be reached.";
        }
        await db.SaveChangesAsync(ct);
        return message.Status == MessageStatuses.Failed ? SendOutcome.Skip("Sending failed") : SendOutcome.Done;
    }

    public async Task<SendOutcome> SmsAsync(MarketingSubscriber s, ContentDraft d, MessagePlan plan, bool suppressed,
        CancellationToken ct)
    {
        if (await Automation.StoppedAsync(db, AutomationStops.Outbound, ct) is { } stopped) return SendOutcome.Skip(stopped);
        if (await UsageCosts.CapReachedAsync(db, UsageCategories.Sms, clock.GetUtcNow().UtcDateTime, ct) is { } capped)
            return SendOutcome.Skip(capped);
        if (EngageRules.CannotSendContent(d, "sms") is { } bad) return SendOutcome.Skip(bad);
        if (EngageRules.CannotMessage(s, "sms", suppressed) is { } reason) return SendOutcome.Skip(reason);
        var body = plan.AppendText is null ? d.Body : d.Body.TrimEnd() + " " + plan.AppendText;
        var sms = EngageRules.ComposeSms(marketing.SenderName, body);
        if (sms.Problem is not null) return SendOutcome.Skip(sms.Problem);
        if (await AlreadyAsync(plan.DedupeKey, ct)) return SendOutcome.Skip("Already sent");

        var now = clock.GetUtcNow().UtcDateTime;
        var message = new MarketingMessage
        {
            Channel = "sms", Kind = plan.Kind, SubscriberId = s.Id, Address = s.Mobile!, ContentDraftId = d.Id,
            CampaignId = plan.CampaignId, BatchId = plan.BatchId, SequenceId = plan.SequenceId, StepId = plan.StepId,
            DedupeKey = plan.DedupeKey, Status = MessageStatuses.Pending, Segments = sms.Segments, CreatedUtc = now,
        };
        if (!await ClaimAsync(message, ct)) return SendOutcome.Skip("Already sent");
        if (!SmsIsReal) message.Status = MessageStatuses.Simulated;
        else
        {
            try
            {
                message.ProviderId = await twilio.SendSmsAsync(E164.From(s.Mobile)!, sms.Text, ct);
                message.Status = MessageStatuses.Sent;
            }
            catch (TwilioException e)
            {
                logger.LogWarning("A marketing SMS failed to send (message {Id}): {Error}", message.Id, e.Message);
                message.Status = MessageStatuses.Failed;
                message.Error = e.Message.Length > 500 ? e.Message[..500] : e.Message;
            }
        }
        message.SentUtc = now;
        await db.SaveChangesAsync(ct);
        return message.Status == MessageStatuses.Failed ? SendOutcome.Skip("Sending failed") : SendOutcome.Done;
    }
}

/// <summary>The public paths (outside /api, so mail apps and browsers can call them without the Back Office header).</summary>
public static class EngagePaths
{
    public const string Unsubscribe = "/m/unsubscribe";
    public const string Open = "/m/o";
    public const string Click = "/m/c";
    public const string SmsWebhook = "/webhooks/marketing/sms";
}
