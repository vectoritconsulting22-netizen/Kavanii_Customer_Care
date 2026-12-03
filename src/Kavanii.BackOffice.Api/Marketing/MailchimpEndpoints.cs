using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record MailchimpSendRequest(Guid ContentDraftId, string? Tag, Guid? CampaignId, string? SubjectB);

public sealed record MailchimpSyncResult(int Checked, int Subscribed, int Unsubscribed, int Excluded, string? Error);

public static class MailchimpAuditActions
{
    public const string Sync = "marketing.mailchimp.sync";
    public const string Send = "marketing.mailchimp.send";
    public const string Report = "marketing.mailchimp.report";
    public const string Webhook = "marketing.mailchimp.webhook";
}

/// <summary>
/// Rules for Mailchimp broadcasts. Why only broadcasts: the Marketing API sends campaigns to an audience; one-to-one
/// email (support, sales replies, review requests) and nurture sequences need a message per person at its own time,
/// which Mailchimp only offers through its separate Transactional (Mandrill) product. So those stay on SMTP / Microsoft
/// 365, and Mailchimp takes tag broadcasts when it is connected and "Send broadcasts through Mailchimp" is on.
/// </summary>
public static class MailchimpRules
{
    public const int AbWaitMinutes = 240;
    public const int AbTestPercent = 20;
    public const int MaxSyncPerRun = 500;
    public static readonly TimeSpan ReportEvery = TimeSpan.FromHours(6);
    public const int ReportForDays = 30;

    /// <summary>The public webhook path (outside /api). The secret is the last segment.</summary>
    public const string WebhookPath = "/webhooks/marketing/mailchimp";

    private const string LinkPlaceholder = "https://mailchimp-link.invalid/";

    /// <summary>
    /// The approved email as Mailchimp content: the same rendering as SMTP sends, with Mailchimp merge tags for the
    /// first name and the unsubscribe link (Mailchimp handles the unsubscribe and tracks opens and clicks itself).
    /// </summary>
    public static RenderedEmail Render(ContentDraft d, string senderName, string? postalAddress)
    {
        var person = new MarketingSubscriber { Name = "*|IF:FNAME|**|FNAME|**|ELSE:|*there*|END:IF|*" };
        var r = EngageRules.RenderEmail(d, person, senderName, postalAddress ?? "*|LIST:ADDRESSLINE|*", "*|UNSUB|*",
            i => $"{LinkPlaceholder}{i}/", null);
        var html = r.Html;
        for (var i = 0; i < r.Links.Count; i++)
            html = html.Replace($"{LinkPlaceholder}{i}/", WebUtility.HtmlEncode(r.Links[i]));
        return r with { Html = html };
    }

    /// <summary>"Pat Lee" → ("Pat", "Lee").</summary>
    public static (string? First, string? Last) SplitName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return (null, null);
        var parts = name.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        return (parts[0], parts.Length > 1 ? parts[1] : null);
    }

    public static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    public static List<string> Tags(string tags) => tags.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

    public static bool SecretMatches(string? configured, string? given) =>
        configured is { Length: > 0 } c && given is { Length: > 0 } g &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(c), Encoding.UTF8.GetBytes(g));
}

/// <summary>
/// Mailchimp: audience sync of consented subscribers (never resubscribing anyone), broadcasts as Mailchimp campaigns to
/// exactly the people the Back Office cleared (a static segment), report figures pulled back, and a webhook that turns
/// Mailchimp unsubscribes, bounces and email changes into suppressions and consent events here.
/// </summary>
public static partial class MarketingEndpoints
{
    private static void MapMailchimpEndpoints(IEndpointRouteBuilder app, RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/mailchimp", MailchimpOverview);
        manage.MapPost("/mailchimp/sync", MailchimpSync);
        view.MapPost("/mailchimp/campaigns/preview", MailchimpPreview);
        manage.MapPost("/mailchimp/campaigns", MailchimpSend);
        manage.MapPost("/mailchimp/campaigns/{id:guid}/report", MailchimpPullReport);

        var hook = app.MapGroup(MailchimpRules.WebhookPath).WithTags("Marketing: public links").AllowAnonymous()
            .RequireRateLimiting(EngageSetup.PublicPolicy);
        // Mailchimp checks the address with a GET when the webhook is added.
        hook.MapGet("/{secret}", (string secret, IConfiguration config) =>
            MailchimpRules.SecretMatches(MailchimpSettings.From(config).WebhookSecret, secret) ? Results.Ok() : Results.NotFound());
        hook.MapPost("/{secret}", MailchimpWebhook).DisableAntiforgery();
    }

    private static async Task<IResult> MailchimpOverview(IConfiguration config, BackOfficeDbContext db, MarketingSettings m,
        CancellationToken ct)
    {
        var s = MailchimpSettings.From(config);
        var members = await db.Set<MailchimpMember>().AsNoTracking().GroupBy(x => x.Status)
            .Select(g => new { status = g.Key, count = g.Count() }).ToListAsync(ct);
        var lastSync = await db.Set<MailchimpMember>().AsNoTracking().MaxAsync(x => (DateTime?)x.SyncedUtc, ct);
        var campaigns = await db.Set<MailchimpCampaign>().AsNoTracking().OrderByDescending(c => c.CreatedUtc).Take(50).ToListAsync(ct);
        return Results.Ok(new
        {
            connected = s.Configured,
            missing = s.Missing(),
            sendsBroadcasts = s.SendsBroadcasts,
            datacenter = s.Datacenter,
            audienceId = s.AudienceId,
            webhookReady = s.WebhookSecret is not null && m.PublicBaseUrl is not null,
            // The secret is never shown: staff copy it from Settings.
            webhookUrl = m.PublicBaseUrl is null ? null : $"{m.PublicBaseUrl}{MailchimpRules.WebhookPath}/<webhook secret>",
            members,
            lastSync,
            campaigns = campaigns.Select(c => new
            {
                c.Id, c.ContentDraftId, c.CampaignId, c.Tag, c.Title, c.Subject, c.SubjectB, c.Status, c.Error, c.Recipients,
                c.EmailsSent, c.Opens, c.UniqueOpens, c.Clicks, c.UniqueClicks, c.Bounces, c.Unsubscribes, c.ReportUtc,
                c.CreatedBy, c.CreatedUtc, c.SentUtc,
                openRate = c.EmailsSent > 0 ? Math.Round(c.UniqueOpens * 100.0 / c.EmailsSent, 1) : (double?)null,
                clickRate = c.EmailsSent > 0 ? Math.Round(c.UniqueClicks * 100.0 / c.EmailsSent, 1) : (double?)null,
            }),
            note = "Mailchimp sends tag broadcasts only. One-to-one email and sequences stay on the Back Office's own email.",
        });
    }

    private static IResult MailchimpNotConnected(MailchimpSettings s) =>
        Problem(StatusCodes.Status409Conflict, "Mailchimp isn't connected. Add " + string.Join(", ", s.Missing()) + " in Settings → Mailchimp.");

    // ---------- Audience sync ----------

    private static async Task<IResult> MailchimpSync(ClaimsPrincipal user, IConfiguration config, BackOfficeDbContext db,
        MailchimpClient client, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var s = MailchimpSettings.From(config);
        if (!s.Configured) return MailchimpNotConnected(s);
        var result = await MailchimpSyncer.SyncAsync(db, client, s, Now(clock), ct);
        await audit.WriteStaffAsync(user, MailchimpAuditActions.Sync, s.AudienceId, result.Error is null ? AuditStatus.Success : AuditStatus.Failure,
            $"{result.Subscribed} subscribed, {result.Unsubscribed} unsubscribed, {result.Excluded} left out{(result.Error is null ? "" : ": " + result.Error)}");
        return result.Error is null ? Results.Ok(result) : Problem(StatusCodes.Status502BadGateway, result.Error);
    }

    // ---------- Broadcasts ----------

    private static async Task<IResult> MailchimpPreview(MailchimpSendRequest? request, IConfiguration config, BackOfficeDbContext db,
        EngageSender sender, CancellationToken ct)
    {
        if (EngageRules.Tag(request?.Tag) is not { } tag) return Bad("Choose a tag to send to.");
        var plan = await PlanSendAsync(db, sender, "email", request!.ContentDraftId, tag, AlreadyGot(db, request.ContentDraftId, "email", ct), ct);
        if (plan.Problem is not null) return Problem(StatusCodes.Status409Conflict, plan.Problem);
        var s = MailchimpSettings.From(config);
        return Results.Ok(new
        {
            connected = s.Configured,
            included = plan.People.Count(p => p.Reason is null),
            excluded = plan.People.Count(p => p.Reason is not null),
            exclusions = plan.People.Where(p => p.Reason is not null).Take(200)
                .Select(p => new { p.S.Id, p.S.Name, address = p.S.Email, reason = p.Reason }),
            stopped = await Automation.StoppedAsync(db, AutomationStops.Outbound, ct),
        });
    }

    private static async Task<IResult> MailchimpSend(MailchimpSendRequest? request, ClaimsPrincipal user, IConfiguration config,
        BackOfficeDbContext db, EngageSender sender, MailchimpClient client, MarketingSettings m, EngageSettings e, ICampaignGate gate,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var s = MailchimpSettings.From(config);
        if (!s.Configured) return MailchimpNotConnected(s);
        if (EngageRules.Tag(request?.Tag) is not { } tag) return Bad("Choose a tag to send to.");
        if (m.SenderName is null) return Problem(StatusCodes.Status409Conflict, "Add the sender name in Settings → Sender details first.");
        if (s.ReplyTo is null) return Problem(StatusCodes.Status409Conflict, "Add a reply-to address in Settings → Mailchimp.");
        var subjectB = Clean(request!.SubjectB, 150);
        var now = Now(clock);
        if (await Automation.StoppedAsync(db, AutomationStops.Outbound, ct) is { } stopped) return Problem(StatusCodes.Status409Conflict, stopped);
        if (await UsageCosts.CapReachedAsync(db, UsageCategories.Email, now, ct) is { } capped) return Problem(StatusCodes.Status409Conflict, capped);

        var batch = new MarketingBatch
        {
            Kind = MessageKinds.Broadcast, Channel = "email", Tag = tag, ContentDraftId = request.ContentDraftId,
            CampaignId = request.CampaignId, CreatedBy = StaffName(user), CreatedUtc = now, Simulated = false,
        };
        if (await GateAsync(gate, request.CampaignId, CampaignChannels.Email, n => batch.CampaignName = n, ct) is { } refused) return refused;
        var plan = await PlanSendAsync(db, sender, "email", request.ContentDraftId, tag, AlreadyGot(db, request.ContentDraftId, "email", ct), ct);
        if (plan.Problem is not null) return Problem(StatusCodes.Status409Conflict, plan.Problem);
        var ready = plan.People.Where(p => p.Reason is null).Select(p => p.S).ToList();
        if (ready.Count == 0) return Problem(StatusCodes.Status409Conflict, "Nobody with this tag can get this message (no consent, unsubscribed, or they already got it).");
        if (ready.Count > MaxSendRecipients)
            return Problem(StatusCodes.Status409Conflict, $"That's more than {MaxSendRecipients} people. Split the tag and send in parts.");

        // Make sure each person is in the audience, and leave out anyone Mailchimp has as unsubscribed or bounced.
        var included = new List<MarketingSubscriber>();
        var excluded = plan.People.Count - ready.Count;
        try
        {
            foreach (var person in ready)
            {
                var status = await MailchimpSyncer.UpsertAsync(db, client, s, person, now, ct);
                if (status == "subscribed") included.Add(person);
                else excluded++;
            }
        }
        catch (Exception ex) when (ex is MailchimpException or HttpRequestException)
        {
            await db.SaveChangesAsync(ct);
            return Problem(StatusCodes.Status502BadGateway, ex is MailchimpException ? ex.Message : "Mailchimp couldn't be reached. Nothing was sent.");
        }
        if (included.Count == 0)
        {
            await db.SaveChangesAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "Everyone with this tag is unsubscribed or bounced in Mailchimp. Nothing was sent.");
        }

        var content = plan.Content!;
        var rendered = MailchimpRules.Render(content, m.SenderName, e.PostalAddress);
        var record = new MailchimpCampaign
        {
            ContentDraftId = content.Id, CampaignId = request.CampaignId, BatchId = batch.Id, Tag = tag,
            Title = MailchimpRules.Cut($"{content.Title} → #{tag} ({now:d MMM yyyy})", 300),
            Subject = MailchimpRules.Cut(rendered.Subject, 300), SubjectB = subjectB,
            Recipients = included.Count, CreatedBy = StaffName(user), CreatedUtc = now,
        };
        db.Set<MarketingBatch>().Add(batch);
        db.Set<MailchimpCampaign>().Add(record);
        // The "never twice" rows are claimed before anything is sent, like every other send.
        var messages = included.Select(p => new MarketingMessage
        {
            Channel = "email", Kind = MessageKinds.Broadcast, SubscriberId = p.Id, Address = p.Email!, ContentDraftId = content.Id,
            CampaignId = request.CampaignId, BatchId = batch.Id, DedupeKey = ContentKey(content.Id, "email", p.Id),
            Status = MessageStatuses.Pending, CreatedUtc = now,
        }).ToList();
        db.Set<MarketingMessage>().AddRange(messages);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            return Problem(StatusCodes.Status409Conflict, "Someone else is sending this to the same people. Refresh and try again.");
        }

        try
        {
            var segment = await client.CreateStaticSegmentAsync(s, $"Back Office {now:yyyy-MM-dd HH:mm} #{tag}",
                included.Select(p => p.Email!).ToList(), ct);
            record.SegmentId = segment;
            var created = await client.CreateCampaignAsync(s, segment, record.Title, record.Subject, subjectB, m.SenderName, s.ReplyTo, ct);
            record.MailchimpId = created.Id;
            record.WebId = created.WebId;
            await client.SetContentAsync(s, created.Id, rendered.Html, rendered.Text, ct);
            await client.SendCampaignAsync(s, created.Id, ct);
            record.Status = MailchimpCampaignStatuses.Sent;
            record.SentUtc = now;
            foreach (var msg in messages)
            {
                msg.Status = MessageStatuses.Sent;
                msg.SentUtc = now;
                msg.ProviderId = created.Id;
            }
            batch.Sent = messages.Count;
            batch.Skipped = excluded;
        }
        catch (Exception ex) when (ex is MailchimpException or HttpRequestException)
        {
            record.Status = MailchimpCampaignStatuses.Failed;
            record.Error = ex is MailchimpException ? MailchimpRules.Cut(ex.Message, 500) : "Mailchimp couldn't be reached.";
            foreach (var msg in messages)
            {
                msg.Status = MessageStatuses.Failed;
                msg.Error = "Mailchimp didn't send the campaign.";
            }
            batch.Skipped = plan.People.Count;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MailchimpAuditActions.Send, record.MailchimpId ?? record.Id.ToString(),
            record.Status == MailchimpCampaignStatuses.Sent ? AuditStatus.Success : AuditStatus.Failure,
            $"#{tag}: {(record.Status == MailchimpCampaignStatuses.Sent ? $"{messages.Count} sent through Mailchimp" : record.Error)}, {excluded} left out" +
            (subjectB is null ? "" : " (A/B subject test)"));
        if (record.Status == MailchimpCampaignStatuses.Failed) return Problem(StatusCodes.Status502BadGateway, record.Error!);
        return Results.Ok(new
        {
            id = record.Id, mailchimpId = record.MailchimpId, sent = messages.Count, skipped = excluded, abTest = subjectB is not null,
            message = subjectB is null
                ? $"{messages.Count} sent through Mailchimp."
                : $"A/B test started: {MailchimpRules.AbTestPercent}% get one of the two subjects; after {MailchimpRules.AbWaitMinutes / 60} hours the one with more opens goes to the rest.",
        });
    }

    private static async Task<IResult> MailchimpPullReport(Guid id, ClaimsPrincipal user, IConfiguration config, BackOfficeDbContext db,
        MailchimpClient client, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var s = MailchimpSettings.From(config);
        if (!s.Configured) return MailchimpNotConnected(s);
        var c = await db.Set<MailchimpCampaign>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("Mailchimp campaign");
        if (c.MailchimpId is null) return Problem(StatusCodes.Status409Conflict, "This campaign never reached Mailchimp, so there's no report.");
        try
        {
            await MailchimpJobs.PullAsync(db, client, s, c, Now(clock), ct);
        }
        catch (Exception ex) when (ex is MailchimpException or HttpRequestException)
        {
            return Problem(StatusCodes.Status502BadGateway, ex is MailchimpException ? ex.Message : "Mailchimp couldn't be reached.");
        }
        await audit.WriteStaffAsync(user, MailchimpAuditActions.Report, c.MailchimpId, AuditStatus.Success);
        return Results.Ok(new { c.EmailsSent, c.Opens, c.UniqueOpens, c.Clicks, c.UniqueClicks, c.Bounces, c.Unsubscribes, c.ReportUtc });
    }

    // ---------- Webhook ----------

    /// <summary>
    /// Mailchimp's webhook (form-encoded). unsubscribe → the address is suppressed and every subscriber with it loses
    /// email consent (a consent event each); cleaned (hard bounce or abuse) → suppressed; upemail → the subscriber's
    /// address changes; profile → their name. Subscribes are ignored: consent comes from the Back Office's own records.
    /// Always answers 200 for a valid secret so Mailchimp doesn't retry or disable the hook.
    /// </summary>
    private static async Task<IResult> MailchimpWebhook(string secret, HttpRequest request, IConfiguration config, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var s = MailchimpSettings.From(config);
        if (!MailchimpRules.SecretMatches(s.WebhookSecret, secret)) return Results.NotFound();
        if (!request.HasFormContentType) return Results.Ok();
        var form = await request.ReadFormAsync(ct);
        var outcome = await MailchimpWebhookHandler.HandleAsync(db, s, form.ToDictionary(k => k.Key, k => k.Value.ToString()), Now(clock), ct);
        if (outcome is not null)
            await audit.WriteAsync(AuditActorTypes.System, null, "Mailchimp", MailchimpAuditActions.Webhook, form["type"].ToString(),
                AuditStatus.Success, outcome);
        return Results.Ok();
    }
}

public static class MailchimpWebhookHandler
{
    /// <summary>Applies one webhook event. Returns what changed (for the audit), or null when it was ignored. Saves.</summary>
    public static async Task<string?> HandleAsync(BackOfficeDbContext db, MailchimpSettings s, IReadOnlyDictionary<string, string> form,
        DateTime now, CancellationToken ct)
    {
        string? Get(string key) => form.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
        // Events from another audience in the same account aren't ours.
        if (Get("data[list_id]") is { } list && s.AudienceId is not null && list != s.AudienceId) return null;
        var type = Get("type");
        var email = Get("data[email]")?.ToLowerInvariant();
        switch (type)
        {
            case "unsubscribe" when email is not null && email.Length <= 254:
                await EngageAudience.WithdrawAsync(db, "email", email, "mailchimp-unsubscribe", "Mailchimp unsubscribe", now, ct);
                await SetMemberStatusAsync(db, email, "unsubscribed", now, ct);
                await db.SaveChangesAsync(ct);
                return "Unsubscribed in Mailchimp: suppressed and consent withdrawn.";
            case "cleaned" when email is not null && email.Length <= 254:
                // A hard bounce or abuse report: the address is suppressed so nothing goes to it again.
                await MarketingEndpoints.SuppressAsync(db, "email", email, "mailchimp-cleaned", now, ct);
                await SetMemberStatusAsync(db, email, "cleaned", now, ct);
                await db.SaveChangesAsync(ct);
                return "Cleaned in Mailchimp (bounced): suppressed.";
            case "upemail":
                var old = Get("data[old_email]")?.ToLowerInvariant();
                var @new = Get("data[new_email]")?.ToLowerInvariant();
                if (old is null || @new is null || @new.Length > 254 || !@new.Contains('@') || old == @new) return null;
                if (await db.Set<MarketingSubscriber>().AnyAsync(x => x.Email == @new, ct)) return "Email change ignored: the new address is already a subscriber.";
                var moved = await db.Set<MarketingSubscriber>().Where(x => x.Email == old).ToListAsync(ct);
                foreach (var sub in moved)
                {
                    sub.Email = @new;
                    sub.UpdatedUtc = now;
                }
                foreach (var mm in await db.Set<MailchimpMember>().Where(x => x.Email == old).ToListAsync(ct))
                {
                    mm.Email = @new;
                    mm.SyncedUtc = now;
                }
                await db.SaveChangesAsync(ct);
                return moved.Count == 0 ? null : $"Email changed in Mailchimp for {moved.Count} subscriber(s).";
            case "profile" when email is not null:
                var name = string.Join(' ', new[] { Get("data[merges][FNAME]"), Get("data[merges][LNAME]") }.Where(x => x is not null)).Trim();
                if (name.Length == 0) return null;
                var subs = await db.Set<MarketingSubscriber>().Where(x => x.Email == email).ToListAsync(ct);
                foreach (var sub in subs.Where(x => x.Name != name))
                {
                    sub.Name = name.Length > 200 ? name[..200] : name;
                    sub.UpdatedUtc = now;
                }
                await db.SaveChangesAsync(ct);
                return subs.Count == 0 ? null : "Profile updated in Mailchimp: name changed.";
            default:
                return null;
        }
    }

    private static async Task SetMemberStatusAsync(BackOfficeDbContext db, string email, string status, DateTime now, CancellationToken ct)
    {
        foreach (var mm in await db.Set<MailchimpMember>().Where(x => x.Email == email).ToListAsync(ct))
        {
            mm.Status = status;
            mm.SyncedUtc = now;
        }
    }
}

public static class MailchimpSyncer
{
    /// <summary>
    /// Pushes one consented subscriber (new members only become subscribed; existing ones keep Mailchimp's status), and
    /// brings an unsubscribe or bounce found in Mailchimp back here. Returns Mailchimp's status. Doesn't save.
    /// </summary>
    public static async Task<string> UpsertAsync(BackOfficeDbContext db, MailchimpClient client, MailchimpSettings s,
        MarketingSubscriber person, DateTime now, CancellationToken ct)
    {
        var email = person.Email!.Trim().ToLowerInvariant();
        var (first, last) = MailchimpRules.SplitName(person.Name);
        var status = await client.UpsertMemberAsync(s, email, first, last, ct);
        var member = await db.Set<MailchimpMember>().FirstOrDefaultAsync(x => x.SubscriberId == person.Id, ct);
        if (member is null) db.Set<MailchimpMember>().Add(member = new MailchimpMember { SubscriberId = person.Id });
        member.Email = email;
        member.Status = status.Length > 20 ? status[..20] : status;
        member.SyncedUtc = now;
        if (status is "unsubscribed")
            await EngageAudience.WithdrawAsync(db, "email", email, "mailchimp-unsubscribe", "Mailchimp sync", now, ct);
        else if (status is "cleaned")
            await MarketingEndpoints.SuppressAsync(db, "email", email, "mailchimp-cleaned", now, ct);
        return status;
    }

    /// <summary>
    /// The audience sync: every subscriber with email consent who isn't suppressed or marked do not contact is added
    /// (with their tags); anyone we synced before who has since unsubscribed here is marked unsubscribed in Mailchimp.
    /// People who never consented are never sent to Mailchimp. Saves.
    /// </summary>
    public static async Task<MailchimpSyncResult> SyncAsync(BackOfficeDbContext db, MailchimpClient client, MailchimpSettings s,
        DateTime now, CancellationToken ct)
    {
        var suppressed = (await db.Set<MarketingSuppression>().AsNoTracking().Where(x => x.Kind == "email").Select(x => x.Value)
            .ToListAsync(ct)).ToHashSet();
        var dnc = (await db.Set<Lead>().AsNoTracking().Where(l => l.Status == LeadStatuses.DoNotContact).Select(l => l.Id)
            .ToListAsync(ct)).ToHashSet();
        var members = await db.Set<MailchimpMember>().ToDictionaryAsync(x => x.SubscriberId, ct);
        var people = await db.Set<MarketingSubscriber>().Where(x => x.Email != null).ToListAsync(ct);
        // Least recently synced first, so a big audience catches up over a few runs.
        people = people.OrderBy(p => members.TryGetValue(p.Id, out var mm) ? mm.SyncedUtc : DateTime.MinValue)
            .Take(MailchimpRules.MaxSyncPerRun).ToList();
        int subscribed = 0, unsubscribed = 0, excluded = 0;
        string? error = null;
        try
        {
            foreach (var p in people)
            {
                var email = p.Email!.Trim().ToLowerInvariant();
                var allowed = EngageRules.CannotMessage(p, "email", suppressed.Contains(email)) is null &&
                              !(p.LeadId is { } l && dnc.Contains(l));
                if (allowed)
                {
                    var status = await UpsertAsync(db, client, s, p, now, ct);
                    if (status == "subscribed")
                    {
                        subscribed++;
                        await client.AddTagsAsync(s, email, MailchimpRules.Tags(p.Tags), ct);
                    }
                    else excluded++;
                }
                else if (members.TryGetValue(p.Id, out var known) && known.Status == "subscribed")
                {
                    // They were in the audience and have since unsubscribed or lost consent here.
                    await client.UnsubscribeAsync(s, known.Email, ct);
                    known.Status = "unsubscribed";
                    known.SyncedUtc = now;
                    unsubscribed++;
                }
                else excluded++;
            }
        }
        catch (Exception ex) when (ex is MailchimpException or HttpRequestException)
        {
            error = ex is MailchimpException ? ex.Message : "Mailchimp couldn't be reached.";
        }
        await db.SaveChangesAsync(ct);
        return new MailchimpSyncResult(people.Count, subscribed, unsubscribed, excluded, error);
    }
}

public static class MailchimpJobs
{
    /// <summary>Copies a campaign's report figures into its record. Doesn't catch Mailchimp errors. Saves.</summary>
    public static async Task PullAsync(BackOfficeDbContext db, MailchimpClient client, MailchimpSettings s, MailchimpCampaign c,
        DateTime now, CancellationToken ct)
    {
        var r = await client.ReportAsync(s, c.MailchimpId!, ct);
        if (r is not null)
        {
            (c.EmailsSent, c.Opens, c.UniqueOpens, c.Clicks, c.UniqueClicks, c.Bounces, c.Unsubscribes) =
                (r.EmailsSent, r.Opens, r.UniqueOpens, r.Clicks, r.UniqueClicks, r.Bounces, r.Unsubscribes);
        }
        c.ReportUtc = now;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Every 6 hours, refreshes reports for campaigns sent in the last 30 days. From the engage loop.</summary>
    public static async Task<int> PullReportsIfDueAsync(IServiceProvider sp, CancellationToken ct)
    {
        var s = MailchimpSettings.From(sp.GetRequiredService<IConfiguration>());
        if (!s.Configured) return 0;
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var client = sp.GetRequiredService<MailchimpClient>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var since = now.AddDays(-MailchimpRules.ReportForDays);
        var due = now - MailchimpRules.ReportEvery;
        var campaigns = await db.Set<MailchimpCampaign>()
            .Where(c => c.Status == MailchimpCampaignStatuses.Sent && c.MailchimpId != null && c.SentUtc >= since &&
                        (c.ReportUtc == null || c.ReportUtc <= due))
            .Take(20).ToListAsync(ct);
        var pulled = 0;
        foreach (var c in campaigns)
        {
            try
            {
                await PullAsync(db, client, s, c, now, ct);
                pulled++;
            }
            catch (Exception ex) when (ex is MailchimpException or HttpRequestException) { break; }
        }
        return pulled;
    }
}
