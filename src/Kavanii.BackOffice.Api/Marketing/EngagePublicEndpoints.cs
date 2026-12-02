using System.Net;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.ContactCentre;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// The anonymous links in marketing messages, outside /api so mail apps can use them without the Back Office header:
/// the unsubscribe page (a button, so link scanners that open every link can't unsubscribe anyone) and RFC 8058
/// one-click unsubscribe, the open pixel, tracked clicks (only to links that were in that email), and Twilio's STOP
/// webhook (signature checked). Each is protected by its unguessable token or Twilio's signature, and rate limited.
/// </summary>
public static partial class MarketingEndpoints
{
    private static readonly byte[] Pixel = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");

    private static void MapEngagePublicEndpoints(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("").WithTags("Marketing: public links").AllowAnonymous().RequireRateLimiting(EngageSetup.PublicPolicy);
        g.MapGet(EngagePaths.Unsubscribe, UnsubscribePage);
        g.MapPost(EngagePaths.Unsubscribe, UnsubscribeConfirm).DisableAntiforgery();
        g.MapGet(EngagePaths.Open + "/{token}", Open);
        g.MapGet(EngagePaths.Click + "/{token}/{index:int}", Click);
        app.MapPost(EngagePaths.SmsWebhook, SmsWebhook).AllowAnonymous().WithTags("Marketing: public links").DisableAntiforgery();
    }

    /// <summary>Shows who will be unsubscribed and a button. Opening the link alone changes nothing.</summary>
    private static IResult UnsubscribePage(string? t, UnsubscribeTokens tokens)
    {
        if (tokens.Read(t) is not { } entry)
            return Results.Content(Page("This unsubscribe link isn't valid. Reply to the message and ask us to stop, and we will."),
                "text/html", statusCode: StatusCodes.Status400BadRequest);
        var who = entry.Kind == "email" ? entry.Value : "this number";
        return Results.Content(PageHtml(
            $"<p>Stop Kavanii's marketing messages to <strong>{WebUtility.HtmlEncode(who)}</strong>?</p>" +
            $"<form method=\"post\" action=\"{EngagePaths.Unsubscribe}\"><input type=\"hidden\" name=\"t\" value=\"{WebUtility.HtmlEncode(t!)}\">" +
            "<button type=\"submit\" style=\"font:inherit;padding:.6rem 1.2rem;border-radius:6px;border:0;background:#1b2333;color:#fff;cursor:pointer\">" +
            "Unsubscribe</button></form><p style=\"color:#555;font-size:.875rem\">You'll still get emails about your Kavanii account " +
            "if you're a customer.</p>"), "text/html");
    }

    /// <summary>
    /// The button on the page, and one-click unsubscribe from mail apps (a POST with "List-Unsubscribe=One-Click" to
    /// the List-Unsubscribe address, token in the query). Honoured straight away and suppressed for good.
    /// </summary>
    private static async Task<IResult> UnsubscribeConfirm(HttpRequest request, UnsubscribeTokens tokens, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        string? token = request.Query["t"];
        var oneClick = false;
        if (request.HasFormContentType)
        {
            var form = await request.ReadFormAsync(ct);
            token = form["t"].FirstOrDefault() ?? token;
            oneClick = form["List-Unsubscribe"].ToString() == "One-Click";
        }
        if (tokens.Read(token) is not { } entry)
            return Results.Content(Page("This unsubscribe link isn't valid. Reply to the message and ask us to stop, and we will."),
                "text/html", statusCode: StatusCodes.Status400BadRequest);
        var channel = entry.Kind == "phone" ? "sms" : "email";
        var value = channel == "sms" ? PhoneNumbers.Normalise(entry.Value) ?? entry.Value : entry.Value.Trim().ToLowerInvariant();
        var now = Now(clock);
        await EngageAudience.WithdrawAsync(db, channel, value, oneClick ? "one-click unsubscribe" : "unsubscribe-link",
            "unsubscribe link", now, ct);
        await audit.WriteAsync(AuditActorTypes.System, null, oneClick ? "one-click unsubscribe" : "unsubscribe link",
            MarketingAuditActions.Unsubscribe, entry.Kind, AuditStatus.Success);
        return oneClick
            ? Results.Ok(new { unsubscribed = true })
            : Results.Content(Page("You're unsubscribed. Kavanii won't send you marketing messages any more."), "text/html");
    }

    private static async Task<IResult> Open(string token, BackOfficeDbContext db, TimeProvider clock, HttpResponse response,
        CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store, max-age=0";
        if (token.Length is > 0 and <= 64)
        {
            var m = await db.Set<MarketingMessage>().FirstOrDefaultAsync(x => x.Token == token, ct);
            if (m is not null)
            {
                var now = Now(clock);
                m.Opens = Math.Min(m.Opens + 1, 100_000);
                m.FirstOpenUtc ??= now;
                var s = await db.Set<MarketingSubscriber>().FirstOrDefaultAsync(x => x.Id == m.SubscriberId, ct);
                if (s is not null) s.LastOpenUtc = now;
                await db.SaveChangesAsync(ct);
            }
        }
        return Results.File(Pixel, "image/gif");
    }

    /// <summary>
    /// Goes on to the link only if it was in that email (by its number), so this can't be used to send people anywhere
    /// else. A subscriber's first click marks their lead engaged (it scores higher) and sets a follow-up for its owner.
    /// </summary>
    private static async Task<IResult> Click(string token, int index, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        var m = token.Length is > 0 and <= 64
            ? await db.Set<MarketingMessage>().FirstOrDefaultAsync(x => x.Token == token, ct)
            : null;
        var links = (m?.Links ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (m is null || index < 0 || index >= links.Length || !EngageRules.IsWebLink(links[index]))
            return Results.Content(Page("This link isn't valid any more."), "text/html", statusCode: StatusCodes.Status404NotFound);
        var now = Now(clock);
        m.Clicks = Math.Min(m.Clicks + 1, 100_000);
        m.FirstClickUtc ??= now;
        m.FirstOpenUtc ??= now; // a click means it was opened, even when images were blocked
        var s = await db.Set<MarketingSubscriber>().FirstOrDefaultAsync(x => x.Id == m.SubscriberId, ct);
        if (s is not null)
        {
            s.LastClickUtc = now;
            if (s.FirstClickUtc is null)
            {
                s.FirstClickUtc = now;
                if (s.LeadId is { } leadId && await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == leadId, ct) is { } lead &&
                    lead.Status != LeadStatuses.DoNotContact)
                {
                    var title = await db.Set<ContentDraft>().AsNoTracking().Where(d => d.Id == m.ContentDraftId)
                        .Select(d => d.Title).FirstOrDefaultAsync(ct);
                    lead.EngagedUtc ??= now;
                    lead.NextAction = Clean($"Follow up: clicked a link in \"{title ?? "a marketing email"}\"", 300);
                    lead.NextActionDueUtc = now.AddDays(1);
                    lead.UpdatedUtc = now;
                    await RescoreAsync(db, lead, ct);
                }
            }
        }
        await db.SaveChangesAsync(ct);
        return Results.Redirect(links[index]);
    }

    /// <summary>
    /// Twilio's incoming SMS webhook for the number marketing SMS come from (its Messaging webhook:
    /// POST /webhooks/marketing/sms). A STOP reply suppresses the number at once and withdraws SMS consent. The
    /// signature is checked against Twilio:AuthToken and Twilio:PublicBaseUrl, like the contact centre's webhooks.
    /// </summary>
    private static async Task<IResult> SmsWebhook(HttpRequest request, IOptionsMonitor<TwilioOptions> options,
        BackOfficeDbContext db, AuditLog audit, RepeatedFailureGate failures, TimeProvider clock, CancellationToken ct)
    {
        var o = options.CurrentValue;
        if (string.IsNullOrWhiteSpace(o.AuthToken) || string.IsNullOrWhiteSpace(o.PublicBaseUrl))
            return Results.Problem(title: "Twilio isn't connected on this server.", statusCode: StatusCodes.Status503ServiceUnavailable);
        if (!request.HasFormContentType || request.ContentLength is > 64 * 1024)
            return Results.Problem(title: "Expected a form post from Twilio.", statusCode: StatusCodes.Status400BadRequest);
        var form = await request.ReadFormAsync(ct);
        var url = o.PublicBaseUrl!.TrimEnd('/') + request.Path + request.QueryString;
        var pairs = form.SelectMany(kv => kv.Value.Select(v => new KeyValuePair<string, string>(kv.Key, v ?? "")));
        var signature = request.Headers[TwilioSignature.Header].ToString();
        if (!TwilioSignature.IsValid(o.AuthToken, url, pairs, signature))
        {
            var ip = request.HttpContext.Connection.RemoteIpAddress?.ToString();
            if (failures.ShouldAudit("marketing-sms-webhook", ip))
                await audit.WriteAsync(AuditActorTypes.Service, "twilio", "Twilio webhook", EngageAuditActions.SmsStop,
                    request.Path, AuditStatus.Failure, string.IsNullOrEmpty(signature) ? "Missing X-Twilio-Signature." : "Invalid X-Twilio-Signature.");
            else failures.Warn("marketing-sms-webhook", ip, "a marketing SMS webhook with a missing or wrong signature");
            return Results.Problem(title: "The Twilio signature isn't valid.", statusCode: StatusCodes.Status403Forbidden);
        }
        var from = PhoneNumbers.Normalise(form["From"].ToString());
        if (EngageRules.IsStop(form["Body"].ToString()) && from is { Length: >= 8 })
        {
            await EngageAudience.WithdrawAsync(db, "sms", from, "STOP reply", "SMS reply", Now(clock), ct);
            await audit.WriteAsync(AuditActorTypes.Service, "twilio", "SMS reply", EngageAuditActions.SmsStop, "phone",
                AuditStatus.Success);
        }
        return Results.Content("<?xml version=\"1.0\" encoding=\"UTF-8\"?><Response/>", "application/xml");
    }

    private static string PageHtml(string inner) =>
        "<!doctype html><html lang=\"en-AU\"><head><meta charset=\"utf-8\"><title>Kavanii</title>" +
        "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta name=\"robots\" content=\"noindex\"></head>" +
        $"<body style=\"font-family:Inter,system-ui,sans-serif;font-size:1rem;max-width:36rem;margin:3rem auto;padding:0 1rem;color:#1b2333\"><h1 style=\"font-size:1.5rem\">Kavanii</h1>{inner}</body></html>";
}
