using System.Security.Claims;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record ReviewRequestInput(string? Channel, Guid ContentDraftId, string? Tag, Guid? CampaignId);

public sealed record ReviewTextRequest(string? Text);

public sealed record ReviewReplyRequest(string? Author, int? Rating, string? Text);

public static class ReviewAuditActions
{
    public const string Refresh = "marketing.reviews.refresh";
    public const string Request = "marketing.reviews.request";
    public const string ReplyDraft = "marketing.reviews.reply-draft";
}

/// <summary>
/// Google reviews: Kavanii's rating and recent reviews (Places API, checked daily; a labelled sample until it's set
/// up), review requests to a tag (approved content, no incentives or gating, nobody asked twice in 90 days), and AI
/// reply drafts that a person checks and posts on Google themselves. Nothing is ever posted automatically.
/// </summary>
public static partial class MarketingEndpoints
{
    private static void MapReviewsEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/reviews", Reviews);
        manage.MapPost("/reviews/refresh", RefreshReviews);
        view.MapPost("/reviews/check-text", CheckReviewText);
        view.MapPost("/reviews/requests/preview", ReviewRequestPreview);
        manage.MapPost("/reviews/requests", SendReviewRequests);
        manage.MapPost("/reviews/reply-draft", ReviewReplyDraft);
    }

    private static async Task<IResult> Reviews(BackOfficeDbContext db, MarketingSettings m, EngageSettings e, TimeProvider clock,
        CancellationToken ct)
    {
        var configured = m.PlacesApiKey is not null && e.GooglePlaceId is not null;
        var snapshot = configured
            ? await db.Set<GoogleReviewSnapshot>().AsNoTracking().Where(s => s.PlaceId == e.GooglePlaceId)
                .OrderByDescending(s => s.CheckedUtc).FirstOrDefaultAsync(ct)
            : null;
        var missing = new List<string>();
        if (m.PlacesApiKey is null) missing.Add("Google:PlacesApiKey");
        if (e.GooglePlaceId is null) missing.Add("Marketing:GooglePlaceId");
        var recent = await db.Set<MarketingBatch>().AsNoTracking().Where(b => b.Kind == MessageKinds.ReviewRequest)
            .OrderByDescending(b => b.CreatedUtc).Take(20).ToListAsync(ct);
        var asked90 = await db.Set<MarketingMessage>().AsNoTracking()
            .Where(x => x.Kind == MessageKinds.ReviewRequest && MessageStatuses.Delivered.Contains(x.Status) &&
                        x.CreatedUtc >= Now(clock).AddDays(-ReviewsRules.AskAgainAfterDays))
            .Select(x => x.SubscriberId).Distinct().CountAsync(ct);
        var sample = ReviewsRules.Sample(Now(clock));
        return Results.Ok(new
        {
            connected = configured,
            missingSettings = missing,
            isSample = snapshot is null,
            sampleNote = snapshot is null
                ? configured
                    ? "Not checked yet. Press \"Check now\", or wait for the daily check. Showing a sample until then."
                    : "Sample only: connect Google Places and set Kavanii's place id to see the real rating and reviews."
                : null,
            rating = snapshot?.Rating ?? sample.Rating,
            reviewCount = snapshot?.ReviewCount ?? sample.ReviewCount,
            reviews = snapshot is null ? sample.Reviews : ReviewsJobs.Reviews(snapshot),
            checkedUtc = snapshot?.CheckedUtc,
            reviewLink = e.ReviewLink,
            askedLast90Days = asked90,
            requests = recent.Select(b => new { b.Id, b.Channel, b.Tag, b.Sent, b.Skipped, b.Simulated, b.CreatedBy, b.CreatedUtc }),
        });
    }

    private static async Task<IResult> RefreshReviews(HttpContext http, ClaimsPrincipal user, MarketingSettings m,
        EngageSettings e, AuditLog audit, CancellationToken ct)
    {
        var missing = new List<string>();
        if (m.PlacesApiKey is null) missing.Add("Google:PlacesApiKey");
        if (e.GooglePlaceId is null) missing.Add("Marketing:GooglePlaceId");
        if (missing.Count > 0) return NotConnected(ConnectionStatus.Missing("Google reviews", missing));
        return await Google(async () =>
        {
            var snapshot = await ReviewsJobs.RefreshAsync(http.RequestServices, ct);
            await audit.WriteStaffAsync(user, ReviewAuditActions.Refresh, null, AuditStatus.Success,
                $"rating {snapshot.Rating?.ToString("0.0") ?? "none"}, {snapshot.ReviewCount ?? 0} reviews");
            return Results.Ok(new { snapshot.Rating, snapshot.ReviewCount, reviews = ReviewsJobs.Reviews(snapshot), snapshot.CheckedUtc });
        });
    }

    private static IResult CheckReviewText(ReviewTextRequest? request) =>
        Results.Ok(new { problems = ReviewsRules.CheckRequestText(request?.Text) });

    private static async Task<(Planned? Plan, IResult? Problem)> PlanReviewRequestAsync(ReviewRequestInput? request,
        BackOfficeDbContext db, EngageSender sender, EngageSettings e, TimeProvider clock, CancellationToken ct)
    {
        if (Channel(request?.Channel) is not { } channel) return (null, Bad("Choose email or SMS."));
        if (EngageRules.Tag(request!.Tag) is not { } tag) return (null, Bad("Choose a tag to ask."));
        if (e.ReviewLink is null)
            return (null, NotConnected(ConnectionStatus.Missing("Google review link", ["Marketing:GooglePlaceId (or Marketing:ReviewLink)"])));
        var content = await db.Set<ContentDraft>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == request.ContentDraftId, ct);
        if (content is not null && ReviewsRules.CheckRequestText(content.Title + "\n" + content.Body) is { Count: > 0 } problems)
            return (null, Results.Problem(title: "This request can't be used: " + string.Join(" ", problems),
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["code"] = "review_text", ["problems"] = problems }));
        var since = Now(clock).AddDays(-ReviewsRules.AskAgainAfterDays);
        var asked = (await db.Set<MarketingMessage>().AsNoTracking()
            .Where(x => x.Kind == MessageKinds.ReviewRequest && x.CreatedUtc >= since && x.Status != MessageStatuses.Failed)
            .Select(x => x.SubscriberId).ToListAsync(ct)).ToHashSet();
        var plan = await PlanSendAsync(db, sender, channel, request.ContentDraftId, tag,
            s => Task.FromResult(asked.Contains(s.Id) ? $"Asked in the last {ReviewsRules.AskAgainAfterDays} days" : null), ct);
        if (plan.Problem is not null) return (null, Problem(StatusCodes.Status409Conflict, plan.Problem));
        return (plan, null);
    }

    private static async Task<IResult> ReviewRequestPreview(ReviewRequestInput? request, BackOfficeDbContext db,
        EngageSender sender, EngageSettings e, MarketingSettings m, TimeProvider clock, CancellationToken ct)
    {
        var (plan, problem) = await PlanReviewRequestAsync(request, db, sender, e, clock, ct);
        if (problem is not null) return problem;
        var channel = Channel(request!.Channel)!;
        return Results.Ok(new
        {
            included = plan!.People.Count(p => p.Reason is null),
            excluded = plan.People.Count(p => p.Reason is not null),
            recipients = plan.People.Where(p => p.Reason is null).Take(200)
                .Select(p => new { p.S.Id, p.S.Name, p.S.PracticeName, address = channel == "sms" ? p.S.Mobile : p.S.Email }),
            exclusions = plan.People.Where(p => p.Reason is not null).Take(200)
                .Select(p => new { p.S.Id, p.S.Name, address = channel == "sms" ? p.S.Mobile : p.S.Email, reason = p.Reason }),
            reviewLink = e.ReviewLink,
            blocked = channel == "email" ? sender.EmailBlocked() : null,
            simulated = channel == "email" ? !sender.EmailIsReal : !sender.SmsIsReal,
            sms = channel == "sms" ? EngageRules.ComposeSms(m.SenderName, plan.Content!.Body + " " + e.ReviewLink) : null,
        });
    }

    private static async Task<IResult> SendReviewRequests(ReviewRequestInput? request, ClaimsPrincipal user, BackOfficeDbContext db,
        EngageSender sender, EngageSettings e, ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var (plan, problem) = await PlanReviewRequestAsync(request, db, sender, e, clock, ct);
        if (problem is not null)
        {
            await audit.WriteStaffAsync(user, ReviewAuditActions.Request, $"content {request?.ContentDraftId}", AuditStatus.Failure, "refused");
            return problem;
        }
        var channel = Channel(request!.Channel)!;
        if (channel == "email" && sender.EmailBlocked() is { } blocked) return Problem(StatusCodes.Status409Conflict, blocked);
        var batch = new MarketingBatch
        {
            Kind = MessageKinds.ReviewRequest, Channel = channel, Tag = EngageRules.Tag(request.Tag)!,
            ContentDraftId = request.ContentDraftId, CampaignId = request.CampaignId, CreatedBy = StaffName(user),
            CreatedUtc = Now(clock), Simulated = channel == "email" ? !sender.EmailIsReal : !sender.SmsIsReal,
        };
        if (await GateAsync(gate, request.CampaignId, channel, n => batch.CampaignName = n, ct) is { } refused) return refused;
        var ready = plan!.People.Where(p => p.Reason is null).ToList();
        if (ready.Count == 0) return Problem(StatusCodes.Status409Conflict, "Nobody with this tag can be asked right now.");
        if (ready.Count > MaxSendRecipients)
            return Problem(StatusCodes.Status409Conflict, $"That's more than {MaxSendRecipients} people. Split the tag and send in parts.");
        db.Set<MarketingBatch>().Add(batch);
        await db.SaveChangesAsync(ct);
        var skipped = plan.People.Count - ready.Count;
        var link = channel == "sms" ? e.ReviewLink! : $"[Leave a Google review]({e.ReviewLink})";
        foreach (var (s, _) in ready)
        {
            // One review request per person per 90 days (key per batch; the 90-day check above covers other batches).
            var messagePlan = new MessagePlan(MessageKinds.ReviewRequest, $"review:{batch.Id:N}:{s.Id:N}", request.CampaignId,
                batch.Id, AppendText: link);
            var outcome = channel == "sms"
                ? await sender.SmsAsync(s, plan.Content!, messagePlan, false, ct)
                : await sender.EmailAsync(s, plan.Content!, messagePlan, false, ct);
            if (outcome.Sent) batch.Sent++;
            else skipped++;
        }
        batch.Skipped = skipped;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ReviewAuditActions.Request, $"batch {batch.Id}", AuditStatus.Success,
            $"{channel} to #{batch.Tag}: {batch.Sent} {(batch.Simulated ? "simulated" : "sent")}, {skipped} left out");
        return Results.Ok(new
        {
            batchId = batch.Id, sent = batch.Sent, skipped, simulated = batch.Simulated,
            message = batch.Simulated
                ? $"{batch.Sent} review requests checked and recorded. Nothing was delivered because no {(channel == "sms" ? "SMS" : "email")} provider is connected."
                : $"{batch.Sent} review requests sent.",
        });
    }

    /// <summary>An AI draft reply to one review, for a person to check, edit and post on Google themselves.</summary>
    private static async Task<IResult> ReviewReplyDraft(ReviewReplyRequest? request, ClaimsPrincipal user, IAiClient ai,
        BackOfficeDbContext db, AuditLog audit, CancellationToken ct)
    {
        var text = Clean(request?.Text, 4000);
        var rating = request?.Rating;
        if (text is null && rating is null) return Bad("Paste the review (and its star rating) to draft a reply.");
        if (rating is < 1 or > 5) return Bad("The rating is 1 to 5 stars.");
        if (!ai.IsConfigured) return AiUnavailable(AiResult.NotConnected);
        var brand = await BrandRules.LoadAsync(db, ct);
        var result = await ai.CompleteAsync(new AiRequest("review-reply",
            "You draft a short public reply from the Kavanii team to a Google review of Kavanii, Australian practice " +
            "management software. Plain, warm Australian English, 2 to 4 sentences, no hype. Thank them by first name " +
            "if given. For criticism: acknowledge it, don't argue, and invite them to contact support@kavanii.com.au. " +
            "Never mention or guess at anyone's health, patients or account details, never offer anything in return, " +
            "and don't invent facts or promises: if you mention a feature, it must be in the approved facts below as " +
            "available today. Answer with the reply text only.\n\n" + BrandRules.PromptFacts(brand),
            [new AiMessage("user", $"Reviewer: {Clean(request!.Author, 100) ?? "unknown"}\nStars: {rating?.ToString() ?? "unknown"}\nReview:\n{text ?? "(no text)"}")],
            MaxTokens: 400), ct);
        if (!result.Ok) return AiUnavailable(result);
        await audit.WriteStaffAsync(user, ReviewAuditActions.ReplyDraft, null, AuditStatus.Success);
        return Results.Ok(new
        {
            draft = result.Text.Trim(),
            note = "Drafted by AI. Check and edit it, then post it on Google yourself. Nothing is posted automatically.",
        });
    }
}
