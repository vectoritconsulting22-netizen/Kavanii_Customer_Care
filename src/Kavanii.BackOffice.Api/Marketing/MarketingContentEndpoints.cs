using System.Security.Claims;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record ContentRequest(string? Type, string? Title, string? Brief, string? Body, string? TargetKeyword);

public sealed record AiDraftRequest(string? Type, string? Title, string? Brief, string? TargetKeyword);

public sealed record PublishRequest(string? Url);

public sealed record RejectRequest(string? Reason);

public sealed record CampaignRequest(string? Name, string? Channel, string? AudienceKind, string? LeadStatuses,
    string? Specialty, string? State, string? Suburb, string? PlanCode, DateTime? ScheduledUtc, Guid? ContentDraftId);

public sealed record ContentSummaryDto(Guid Id, string Type, string Title, string? TargetKeyword, string Status,
    Guid OwnerId, string OwnerName, string? ApproverName, bool AiDrafted, int Version, string? PublishedUrl,
    DateTime? PublishedUtc, DateTime UpdatedUtc);

public sealed record CampaignDto(Guid Id, string Name, string Channel, string AudienceKind, string? LeadStatuses,
    string? Specialty, string? State, string? Suburb, string? PlanCode, DateTime? ScheduledUtc, string Status,
    Guid? ContentDraftId, string? ContentTitle, string? ContentStatus, int Sends, string CreatedBy, DateTime CreatedUtc,
    DateTime UpdatedUtc);

/// <summary>Content drafts with second-person approval, and campaigns with consent-checked audiences.</summary>
public static partial class MarketingEndpoints
{
    private static void MapContentEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/content", ContentList);
        view.MapGet("/content/{id:guid}", ContentDetail);
        manage.MapPost("/content", CreateContent);
        manage.MapPost("/content/ai-draft", AiDraft);
        manage.MapPut("/content/{id:guid}", UpdateContent);
        manage.MapPost("/content/{id:guid}/submit", SubmitContent);
        manage.MapPost("/content/{id:guid}/approve", ApproveContent);
        manage.MapPost("/content/{id:guid}/reject", RejectContent);
        manage.MapPost("/content/{id:guid}/publish", PublishContent);
        manage.MapPost("/content/{id:guid}/archive", ArchiveContent);

        view.MapGet("/campaigns", Campaigns);
        view.MapGet("/campaigns/{id:guid}", CampaignDetail);
        view.MapGet("/campaigns/{id:guid}/preview", CampaignPreview);
        manage.MapPost("/campaigns", CreateCampaign);
        manage.MapPut("/campaigns/{id:guid}", UpdateCampaign);
        manage.MapPost("/campaigns/{id:guid}/send", SendCampaign);
        manage.MapPost("/campaigns/{id:guid}/cancel", CancelCampaign);
    }

    // ---------- Content ----------

    private static ContentSummaryDto Summary(ContentDraft d) => new(d.Id, d.Type, d.Title, d.TargetKeyword, d.Status,
        d.OwnerId, d.OwnerName, d.ApproverName, d.AiDrafted, d.Version, d.PublishedUrl, d.PublishedUtc, d.UpdatedUtc);

    private static async Task<IResult> ContentList(string? status, string? type, BackOfficeDbContext db, CancellationToken ct)
    {
        var q = db.Set<ContentDraft>().AsNoTracking();
        if (Clean(status, 20) is { } s) q = q.Where(d => d.Status == s);
        else q = q.Where(d => d.Status != ContentStatuses.Archived);
        if (Clean(type, 20) is { } t) q = q.Where(d => d.Type == t);
        var rows = await q.OrderByDescending(d => d.UpdatedUtc).Take(300).ToListAsync(ct);
        return Results.Ok(new { items = rows.Select(Summary).ToList() });
    }

    private static async Task<object> ContentDetailAsync(BackOfficeDbContext db, ContentDraft d, ClaimsPrincipal user,
        CancellationToken ct)
    {
        var versions = await db.Set<ContentVersion>().AsNoTracking().Where(v => v.DraftId == d.Id)
            .OrderByDescending(v => v.Version).Take(20).ToListAsync(ct);
        var me = StaffId(user);
        var checks = ContentChecks(d, await BrandRules.LoadAsync(db, ct)).ToList();
        // A new page for a keyword an existing page already shows for: suggest updating that page instead.
        if (WebsitePublishing.IsWebsiteContent(d.Type) && d.PublishedUrl is null &&
            await SearchOpportunities.ExistingPageAsync(db, d.TargetKeyword, ct) is { } existing)
            checks.Add(new StudioCheck("existing-page", StudioCheck.Warning,
                $"Consider updating {existing.Url} instead of a new page. {existing.Why}"));
        var checkError = checks.FirstOrDefault(c => c.Level == StudioCheck.Error);
        return new
        {
            checks,
            draft = new
            {
                d.Id, d.Type, d.Title, d.Brief, d.Body, d.TargetKeyword, d.Status, d.OwnerId, d.OwnerName, d.ApproverId,
                d.ApproverName, d.ApprovedUtc, d.PublishedUrl, d.PublishedUtc, d.AiDrafted, d.Version, d.CreatedUtc,
                d.UpdatedUtc,
            },
            versions = versions.Select(v => new { v.Version, v.Title, v.Body, v.CreatedBy, v.CreatedUtc }),
            canApprove = CanManageArea(user, "content") && MarketingRules.CannotApprove(d, me, IsPlatformOwner(user)) is null && checkError is null,
            approveBlockedReason = d.Status != ContentStatuses.InReview ? null
                : MarketingRules.CannotApprove(d, me, IsPlatformOwner(user)) ?? (checkError is null ? null : "Fix the checks first: " + checkError.Message),
        };
    }

    /// <summary>The same claim and brand-profile checks the Campaign Studio runs. Errors block approval.</summary>
    internal static IReadOnlyList<StudioCheck> ContentChecks(ContentDraft d, BrandProfile brand)
    {
        var text = d.Title + "\n" + d.Body;
        return [.. StudioRules.ClaimChecks(text), .. BrandRules.Check(brand, text)];
    }

    private static async Task<IResult> ContentDetail(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, CancellationToken ct)
    {
        var d = await db.Set<ContentDraft>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return d is null ? NotFound("draft") : Results.Ok(await ContentDetailAsync(db, d, user, ct));
    }

    private static void AddVersion(BackOfficeDbContext db, ContentDraft d, string by, DateTime now) =>
        db.Set<ContentVersion>().Add(new ContentVersion
        {
            DraftId = d.Id, Version = d.Version, Title = d.Title, Body = d.Body, CreatedBy = by, CreatedUtc = now,
        });

    private static async Task<IResult> CreateContent(ContentRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var type = Clean(request?.Type, 20);
        if (type is null || !ContentTypes.All.Contains(type)) return Bad("Choose a type: blog, landing page, social, email, ad copy or SMS.");
        var title = Clean(request!.Title, 300);
        if (title is null) return Bad("Enter a title.");
        var now = Now(clock);
        var d = new ContentDraft
        {
            Type = type, Title = title, Brief = Clean(request.Brief, MaxText), Body = Clean(request.Body, 100000) ?? "",
            TargetKeyword = Clean(request.TargetKeyword, 200), OwnerId = StaffId(user), OwnerName = StaffName(user),
            CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<ContentDraft>().Add(d);
        AddVersion(db, d, d.OwnerName, now);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Content, $"content {d.Id}", AuditStatus.Success, "create");
        return Results.Ok(await ContentDetailAsync(db, d, user, ct));
    }

    private static async Task<IResult> AiDraft(AiDraftRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        IAiClient ai, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var type = Clean(request?.Type, 20);
        if (type is null || !ContentTypes.All.Contains(type)) return Bad("Choose a type: blog, landing page, social, email, ad copy or SMS.");
        var brief = Clean(request!.Brief, MaxText);
        if (brief is null) return Bad("Write a short brief for the draft.");
        if (!ai.IsConfigured) return AiUnavailable(AiResult.NotConnected);
        var keyword = Clean(request.TargetKeyword, 200);
        var brand = await BrandRules.LoadAsync(db, ct);
        var result = await ai.CompleteAsync(new AiRequest("content-draft",
            "You write marketing content for Kavanii. " + CopyRules + "Answer in Markdown. Start with a single '# ' " +
            "heading as the title.\n\n" + BrandRules.PromptFacts(brand),
            [new AiMessage("user", $"Type: {type}\nTarget keyword: {keyword ?? "none"}\nBrief:\n{brief}")],
            MaxTokens: 3000), ct);
        if (!result.Ok) return AiUnavailable(result);
        var body = result.Text.Trim();
        var title = Clean(request.Title, 300);
        if (title is null)
        {
            var first = body.Split('\n').FirstOrDefault(l => l.StartsWith("# "));
            title = Clean(first?[2..], 300) ?? Clean(brief, 80)!;
        }
        var now = Now(clock);
        var d = new ContentDraft
        {
            Type = type, Title = title, Brief = brief, Body = Clean(body, 100000) ?? "", TargetKeyword = keyword,
            OwnerId = StaffId(user), OwnerName = StaffName(user), AiDrafted = true, CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<ContentDraft>().Add(d);
        AddVersion(db, d, "AI draft for " + d.OwnerName, now);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Content, $"content {d.Id}", AuditStatus.Success, "ai draft");
        return Results.Ok(await ContentDetailAsync(db, d, user, ct));
    }

    /// <summary>Editing approved content sends it back to draft: it must be approved again.</summary>
    private static async Task<IResult> UpdateContent(Guid id, ContentRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var d = await db.Set<ContentDraft>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound("draft");
        if (d.Status is ContentStatuses.Published or ContentStatuses.Archived)
            return Problem(StatusCodes.Status409Conflict, "Published and archived content can't be edited. Make a new draft.");
        var title = Clean(request?.Title, 300);
        if (title is null) return Bad("Enter a title.");
        var now = Now(clock);
        var bodyChanged = title != d.Title || (Clean(request!.Body, 100000) ?? "") != d.Body;
        d.Title = title;
        d.Brief = Clean(request!.Brief, MaxText);
        d.Body = Clean(request.Body, 100000) ?? "";
        d.TargetKeyword = Clean(request.TargetKeyword, 200);
        var wasApproved = d.Status == ContentStatuses.Approved;
        if (bodyChanged)
        {
            d.Version++;
            AddVersion(db, d, StaffName(user), now);
            if (d.Status is ContentStatuses.Approved or ContentStatuses.InReview)
            {
                d.Status = ContentStatuses.Draft;
                d.ApproverId = null;
                d.ApproverName = null;
                d.ApprovedUtc = null;
            }
        }
        d.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Content, $"content {d.Id}", AuditStatus.Success,
            $"edit v{d.Version}{(wasApproved && bodyChanged ? ", approval cleared" : "")}");
        return Results.Ok(await ContentDetailAsync(db, d, user, ct));
    }

    private static async Task<IResult> ContentTransition(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, string action, Func<ContentDraft, DateTime, string?> apply, CancellationToken ct)
    {
        var d = await db.Set<ContentDraft>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound("draft");
        var now = Now(clock);
        if (apply(d, now) is { } problem)
        {
            await audit.WriteStaffAsync(user, MarketingAuditActions.Content, $"content {d.Id}", AuditStatus.Failure, action);
            return Problem(StatusCodes.Status409Conflict, problem);
        }
        d.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Content, $"content {d.Id}", AuditStatus.Success, action);
        return Results.Ok(await ContentDetailAsync(db, d, user, ct));
    }

    private static Task<IResult> SubmitContent(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct) =>
        ContentTransition(id, user, db, audit, clock, "submit", (d, _) =>
        {
            if (d.Status != ContentStatuses.Draft) return "Only a draft can be sent for review.";
            if (string.IsNullOrWhiteSpace(d.Body)) return "Write the content before sending it for review.";
            d.Status = ContentStatuses.InReview;
            return null;
        }, ct);

    private static async Task<IResult> ApproveContent(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, WebsiteSettings website, WebsitePublisher publisher, CancellationToken ct)
    {
        var brand = await BrandRules.LoadAsync(db, ct);
        var approved = await ContentTransition(id, user, db, audit, clock, "approve", (d, now) =>
        {
            if (MarketingRules.CannotApprove(d, StaffId(user), IsPlatformOwner(user)) is { } reason) return reason;
            var errors = ContentChecks(d, brand).Where(c => c.Level == StudioCheck.Error).ToList();
            if (errors.Count > 0)
                return "Fix the checks before approving: " + errors[0].Message;
            d.Status = ContentStatuses.Approved;
            d.ApproverId = StaffId(user);
            d.ApproverName = StaffName(user);
            d.ApprovedUtc = now;
            return null;
        }, ct);
        if (!website.AutoPublish || !website.Configured) return approved;
        if (await Automation.ModeAsync(db, AutomationActivities.WebsitePublishing, ct) == AutomationModes.Advisory) return approved;

        // Auto-publish (Website:AutoPublish): approved blog posts and landing pages go straight to the website.
        var draft = await db.Set<ContentDraft>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (draft is not { Status: ContentStatuses.Approved } || !WebsitePublishing.IsWebsiteContent(draft.Type)) return approved;
        return await PublishToWebsiteAsync(draft, user, db, audit, clock, website, publisher, auto: true, ct);
    }

    /// <summary>Publishes an approved blog post or landing page to the website (GitHub) and records where it went.</summary>
    private static async Task<IResult> PublishToWebsiteAsync(ContentDraft d, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, WebsiteSettings website, WebsitePublisher publisher, bool auto, CancellationToken ct)
    {
        var now = Now(clock);
        if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is { } stopped)
            return Problem(StatusCodes.Status409Conflict, stopped);
        try
        {
            var result = await WebsitePublishing.PublishDraftAsync(publisher, website, d, now, ct);
            d.Status = ContentStatuses.Published;
            d.PublishedUrl = result.Url ?? result.ChangeUrl;
            d.PublishedUtc = now;
            d.UpdatedUtc = now;
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, MarketingAuditActions.Content, $"content {d.Id}", AuditStatus.Success,
                $"{(auto ? "auto-" : "")}published to website: {result.ChangeUrl}");
            return Results.Ok(new
            {
                detail = await ContentDetailAsync(db, d, user, ct),
                message = result.PullRequest
                    ? $"Sent to the website as a pull request. It goes live when it's merged: {result.ChangeUrl}"
                    : $"Published to the website{(result.Url is null ? "" : $" at {result.Url}")}. It's live after the site's next deploy.",
            });
        }
        catch (WebsitePublishException ex)
        {
            await audit.WriteStaffAsync(user, MarketingAuditActions.Content, $"content {d.Id}", AuditStatus.Failure,
                $"{(auto ? "auto-" : "")}publish to website failed: {ex.Message}");
            if (auto)
                return Results.Ok(new
                {
                    detail = await ContentDetailAsync(db, d, user, ct),
                    message = "Approved, but publishing to the website failed: " + ex.Message,
                });
            return Results.Problem(title: "Publishing to the website failed: " + ex.Message,
                statusCode: StatusCodes.Status502BadGateway, extensions: new Dictionary<string, object?> { ["code"] = "website_publish_failed" });
        }
    }

    private static Task<IResult> RejectContent(Guid id, RejectRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        ContentTransition(id, user, db, audit, clock, "send back", (d, _) =>
        {
            if (d.Status is not (ContentStatuses.InReview or ContentStatuses.Approved)) return "Only content in review or approved can be sent back.";
            d.Status = ContentStatuses.Draft;
            d.ApproverId = null;
            d.ApproverName = null;
            d.ApprovedUtc = null;
            return null;
        }, ct);

    /// <summary>
    /// Publish: with the website connected (Admin → Settings), blog posts and landing pages go to it through GitHub when no
    /// address is given; otherwise it records where it went live and when.
    /// </summary>
    private static async Task<IResult> PublishContent(Guid id, PublishRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, WebsiteSettings website, WebsitePublisher publisher,
        CancellationToken ct)
    {
        var url = Clean(request?.Url, 500);
        if (url is null && website.Configured)
        {
            var draft = await db.Set<ContentDraft>().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (draft is null) return NotFound("draft");
            if (WebsitePublishing.IsWebsiteContent(draft.Type))
            {
                if (draft.Status != ContentStatuses.Approved) return Problem(StatusCodes.Status409Conflict, "Only approved content can be published.");
                return await PublishToWebsiteAsync(draft, user, db, audit, clock, website, publisher, auto: false, ct);
            }
        }
        return await RecordPublished(id, url, user, db, audit, clock, ct);
    }

    private static Task<IResult> RecordPublished(Guid id, string? url, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (url is not null && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")))
            return Task.FromResult(Bad("Enter the full web address it was published at (https://...)."));
        return ContentTransition(id, user, db, audit, clock, "publish", (d, now) =>
        {
            if (d.Status != ContentStatuses.Approved) return "Only approved content can be published.";
            if (url is null && d.Type is ContentTypes.Blog or ContentTypes.LandingPage)
                return "Enter the address it was published at, or connect the website in Admin → Settings to publish it there.";
            d.Status = ContentStatuses.Published;
            d.PublishedUrl = url;
            d.PublishedUtc = now;
            return null;
        }, ct);
    }

    private static Task<IResult> ArchiveContent(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct) =>
        ContentTransition(id, user, db, audit, clock, "archive", (d, _) =>
        {
            if (d.Status == ContentStatuses.Archived) return "It's already archived.";
            d.Status = ContentStatuses.Archived;
            return null;
        }, ct);

    // ---------- Campaigns ----------

    private static async Task<List<CampaignDto>> CampaignDtosAsync(BackOfficeDbContext db, List<MarketingCampaign> rows,
        CancellationToken ct)
    {
        var contentIds = rows.Select(r => r.ContentDraftId).OfType<Guid>().Distinct().ToList();
        var content = await db.Set<ContentDraft>().AsNoTracking().Where(d => contentIds.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, ct);
        var ids = rows.Select(r => r.Id).ToList();
        var sends = await db.Set<CampaignSend>().AsNoTracking().Where(s => ids.Contains(s.CampaignId))
            .GroupBy(s => s.CampaignId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return rows.Select(c =>
        {
            var d = c.ContentDraftId is { } cid ? content.GetValueOrDefault(cid) : null;
            return new CampaignDto(c.Id, c.Name, c.Channel, c.AudienceKind, c.LeadStatuses, c.Specialty, c.State,
                c.Suburb, c.PlanCode, c.ScheduledUtc, c.Status, c.ContentDraftId, d?.Title, d?.Status,
                sends.GetValueOrDefault(c.Id), c.CreatedBy, c.CreatedUtc, c.UpdatedUtc);
        }).ToList();
    }

    private static async Task<IResult> Campaigns(BackOfficeDbContext db, CancellationToken ct)
    {
        var rows = await db.Set<MarketingCampaign>().AsNoTracking().OrderByDescending(c => c.UpdatedUtc).Take(300).ToListAsync(ct);
        return Results.Ok(new { items = await CampaignDtosAsync(db, rows, ct) });
    }

    private static async Task<object> CampaignDetailAsync(BackOfficeDbContext db, MarketingCampaign c, MarketingSettings s,
        CancellationToken ct)
    {
        var content = c.ContentDraftId is { } cid
            ? await db.Set<ContentDraft>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == cid, ct)
            : null;
        var sends = await db.Set<CampaignSend>().AsNoTracking().Where(x => x.CampaignId == c.Id)
            .GroupBy(x => x.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        return new
        {
            campaign = (await CampaignDtosAsync(db, [c], ct))[0],
            checks = MarketingRules.CampaignChecks(c, content, s),
            sends,
            senderConnected = false,
        };
    }

    private static async Task<IResult> CampaignDetail(Guid id, BackOfficeDbContext db, MarketingSettings s, CancellationToken ct)
    {
        var c = await db.Set<MarketingCampaign>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return c is null ? NotFound("campaign") : Results.Ok(await CampaignDetailAsync(db, c, s, ct));
    }

    private static async Task<string?> ApplyCampaignAsync(BackOfficeDbContext db, MarketingCampaign c, CampaignRequest r,
        CancellationToken ct)
    {
        var name = Clean(r.Name, 200);
        if (name is null) return "Enter a campaign name.";
        var channel = Clean(r.Channel, 20);
        if (channel is null || !CampaignChannels.All.Contains(channel)) return "Choose a channel: email, SMS, ads or social.";
        var audience = Clean(r.AudienceKind, 20) ?? "leads";
        if (audience is not ("leads" or "customers")) return "The audience is leads or customers.";
        var statuses = (r.LeadStatuses ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (statuses.Any(x => !LeadStatuses.All.Contains(x))) return "Choose valid lead statuses.";
        if (statuses.Contains(LeadStatuses.DoNotContact)) return "Do-not-contact leads can't be in an audience.";
        if (r.ContentDraftId is { } cid && !await db.Set<ContentDraft>().AnyAsync(d => d.Id == cid, ct))
            return "That content draft wasn't found.";
        c.Name = name;
        c.Channel = channel;
        c.AudienceKind = audience;
        c.LeadStatuses = statuses.Count == 0 ? null : string.Join(',', statuses);
        c.Specialty = Clean(r.Specialty, 60)?.ToLowerInvariant();
        c.State = Clean(r.State, 10)?.ToUpperInvariant();
        c.Suburb = Clean(r.Suburb, 100);
        c.PlanCode = Clean(r.PlanCode, 20);
        c.ScheduledUtc = r.ScheduledUtc is { } when ? DateTime.SpecifyKind(when, DateTimeKind.Utc) : null;
        c.ContentDraftId = r.ContentDraftId;
        if (c.Status is CampaignStatuses.Draft or CampaignStatuses.Scheduled)
            c.Status = c.ScheduledUtc is null ? CampaignStatuses.Draft : CampaignStatuses.Scheduled;
        return null;
    }

    private static async Task<IResult> CreateCampaign(CampaignRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, MarketingSettings s, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Bad("Enter the campaign's details.");
        var now = Now(clock);
        var c = new MarketingCampaign { CreatedBy = StaffName(user), CreatedUtc = now, UpdatedUtc = now };
        if (await ApplyCampaignAsync(db, c, request, ct) is { } error) return Bad(error);
        db.Set<MarketingCampaign>().Add(c);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Campaign, $"campaign {c.Id}", AuditStatus.Success, "create");
        return Results.Ok(await CampaignDetailAsync(db, c, s, ct));
    }

    private static async Task<IResult> UpdateCampaign(Guid id, CampaignRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, MarketingSettings s, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var c = await db.Set<MarketingCampaign>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("campaign");
        if (c.Status is not (CampaignStatuses.Draft or CampaignStatuses.Scheduled))
            return Problem(StatusCodes.Status409Conflict, "Only draft or scheduled campaigns can be changed.");
        if (request is null) return Bad("Enter the campaign's details.");
        if (await ApplyCampaignAsync(db, c, request, ct) is { } error) return Bad(error);
        c.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Campaign, $"campaign {c.Id}", AuditStatus.Success, "update");
        return Results.Ok(await CampaignDetailAsync(db, c, s, ct));
    }

    /// <summary>Dry run: who would get this, who is left out and why, and the Spam Act checks.</summary>
    private static async Task<IResult> CampaignPreview(Guid id, BackOfficeDbContext db, MarketingSettings s,
        MarketingAudience audience, CancellationToken ct)
    {
        var c = await db.Set<MarketingCampaign>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("campaign");
        var content = c.ContentDraftId is { } cid
            ? await db.Set<ContentDraft>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == cid, ct)
            : null;
        var preview = await audience.ResolveAsync(c, ct);
        return Results.Ok(new
        {
            preview.Included,
            preview.Excluded,
            recipients = preview.Recipients.Take(MarketingAudience.PreviewLimit),
            exclusions = preview.Exclusions.Take(MarketingAudience.PreviewLimit),
            preview.Note,
            checks = MarketingRules.CampaignChecks(c, content, s),
            footer = CampaignChannels.IsMessage(c.Channel) && s.SenderName is not null && s.SenderContact is not null
                ? MarketingRules.Footer(s, (s.PublicBaseUrl ?? "https://<Marketing:PublicBaseUrl>") + "/api/marketing/unsubscribe?t=...")
                : null,
        });
    }

    /// <summary>
    /// Runs every check, then records a send per recipient. No email or SMS sender is connected yet, so nothing is
    /// actually sent: sends are recorded as "not-sent" and the campaign as "recorded". A sender, when added, puts
    /// <see cref="MarketingRules.Footer"/> with a link from <see cref="UnsubscribeTokens.Create"/> on every message. Ads and social campaigns are
    /// only marked sent (they're run in those platforms).
    /// </summary>
    private static async Task<IResult> SendCampaign(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        MarketingSettings s, MarketingAudience audience, AuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        var c = await db.Set<MarketingCampaign>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("campaign");
        if (c.Status is not (CampaignStatuses.Draft or CampaignStatuses.Scheduled))
            return Problem(StatusCodes.Status409Conflict, "This campaign has already gone out or was cancelled.");
        var content = c.ContentDraftId is { } cid
            ? await db.Set<ContentDraft>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == cid, ct)
            : null;
        var checks = MarketingRules.CampaignChecks(c, content, s);
        if (checks.Any(x => !x.Passed))
        {
            await audit.WriteStaffAsync(user, MarketingAuditActions.Campaign, $"campaign {c.Id}", AuditStatus.Failure,
                "send blocked: " + string.Join(", ", checks.Where(x => !x.Passed).Select(x => x.Id)));
            return Results.Problem(title: "This campaign can't go out yet: " +
                                          string.Join(" ", checks.Where(x => !x.Passed).Select(x => x.Detail)),
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["code"] = "checks_failed", ["checks"] = checks });
        }
        var now = Now(clock);
        var preview = await audience.ResolveAsync(c, ct);
        if (CampaignChannels.IsMessage(c.Channel))
        {
            if (preview.Included == 0) return Problem(StatusCodes.Status409Conflict, "Nobody in this audience can be contacted.");
            foreach (var r in preview.Recipients)
            {
                db.Set<CampaignSend>().Add(new CampaignSend
                {
                    CampaignId = c.Id, RecipientType = r.RecipientType, RecipientId = r.RecipientId, Address = r.Address,
                    Status = "not-sent", ConsentBasis = r.Basis.Length > 200 ? r.Basis[..200] : r.Basis, CreatedUtc = now,
                });
            }
            c.Status = CampaignStatuses.Recorded;
        }
        else c.Status = CampaignStatuses.Sent;
        c.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Campaign, $"campaign {c.Id}", AuditStatus.Success,
            $"{c.Status}: {preview.Included} recipients, {preview.Excluded} left out");
        return Results.Ok(new
        {
            sent = 0,
            recorded = preview.Included,
            excluded = preview.Excluded,
            message = CampaignChannels.IsMessage(c.Channel)
                ? $"No email or SMS sender is connected, so nothing was sent. {preview.Included} recipients were recorded."
                : "Marked as running. Ads and social campaigns are run in those platforms.",
        });
    }

    private static async Task<IResult> CancelCampaign(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        MarketingSettings s, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var c = await db.Set<MarketingCampaign>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("campaign");
        if (c.Status is not (CampaignStatuses.Draft or CampaignStatuses.Scheduled))
            return Problem(StatusCodes.Status409Conflict, "Only draft or scheduled campaigns can be cancelled.");
        c.Status = CampaignStatuses.Cancelled;
        c.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Campaign, $"campaign {c.Id}", AuditStatus.Success, "cancel");
        return Results.Ok(await CampaignDetailAsync(db, c, s, ct));
    }
}
