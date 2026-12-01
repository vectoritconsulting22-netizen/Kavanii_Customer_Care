using System.Security.Claims;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Knowledge;

public sealed record ArticleRequest(
    string? Title,
    string? Body,
    string? Summary,
    string? ChangeNote,
    string? Kind,
    string? Audience,
    string? Module,
    Guid? OwnerId,
    DateTime? ReviewDueUtc,
    string? ExternalHelpUrl,
    List<string?>? Tags,
    bool? UsableByAi,
    string? IssueState);

public sealed record DecisionRequest(string? Comment);

public sealed record IssueStateRequest(string? State);

public sealed record TicketLinkRequest(Guid? TicketId);

public sealed record DraftFromTicketsRequest(List<Guid>? TicketIds);

public sealed record KbArticleDto(
    Guid Id,
    string Slug,
    string Title,
    string Kind,
    string Audience,
    string? Module,
    Guid? OwnerId,
    string? OwnerName,
    DateTime? ReviewDueUtc,
    string Status,
    int CurrentVersion,
    int? PublishedVersion,
    string? ExternalHelpUrl,
    string[] Tags,
    bool UsableByAi,
    bool AiUsable,
    string? IssueState,
    bool IsAiDraft,
    int AiSourceTicketCount,
    string? ReviewRequestedBy,
    string? Summary,
    DateTime CreatedUtc,
    DateTime UpdatedUtc);

public sealed record KbVersionDto(
    int Version,
    string Title,
    string Body,
    string? Summary,
    string? ChangeNote,
    Guid AuthorId,
    string AuthorName,
    DateTime CreatedUtc);

public sealed record KbVersionSummaryDto(int Version, string Title, string? ChangeNote, string AuthorName, DateTime CreatedUtc);

public sealed record KbApprovalDto(int Version, string? RequestedBy, string ApprovedBy, string Decision, string? Comment, DateTime Utc);

public sealed record KbLinkedTicketDto(Guid TicketId, string Number, string Subject, string Status);

public sealed record KbArticleDetailDto(
    KbArticleDto Article,
    KbVersionDto Current,
    KbVersionDto? Published,
    List<KbVersionSummaryDto> Versions,
    List<KbApprovalDto> Approvals,
    List<KbLinkedTicketDto> Tickets,
    bool CanEdit,
    bool CanApprove,
    string? ApproveNote);

public sealed record KbOwnerDto(Guid Id, string Name);

/// <summary>
/// The knowledge base (/api/knowledge). Every staff role but Technical can read everything; Technical staff read
/// published articles only. Support, Admin and Platform Owner write. An owner or an Admin approves a version before it's
/// published, and nobody approves their own version unless they're a Platform Owner.
/// </summary>
public static partial class KnowledgeEndpoints
{
    public const int MaxTags = 20;
    public const int MaxTagLength = 40;
    public const int ReviewWindowDays = 30;
    public const int DefaultReviewMonths = 6;
    public const int MinDraftTickets = 2;
    public const int MaxDraftTickets = 20;

    /// <summary>Ticket statuses that count as resolved (the desk may add more; these are tolerated).</summary>
    public static readonly string[] ResolvedTicketStatuses = ["solved", "resolved", "closed", "customer-confirmation"];

    public static void MapKnowledgeEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/knowledge").WithTags("Knowledge base").RequireAuthorization(Policies.Staff);
        view.MapGet("/", List);
        view.MapGet("/known-issues", KnownIssues);
        view.MapGet("/review-due", ReviewDue);
        view.MapGet("/owners", Owners);
        view.MapGet("/{id:guid}", Get);
        view.MapGet("/{id:guid}/versions/{version:int}", GetVersion);

        var act = app.MapGroup("/api/knowledge").WithTags("Knowledge base").RequireAuthorization(Policies.Support);
        act.MapPost("/", Create);
        act.MapPut("/{id:guid}", Edit);
        act.MapPost("/{id:guid}/submit", Submit);
        act.MapPost("/{id:guid}/approve", Approve);
        act.MapPost("/{id:guid}/request-changes", RequestChanges);
        act.MapPost("/{id:guid}/archive", Archive);
        act.MapPost("/{id:guid}/issue-state", SetIssueState);
        act.MapPost("/{id:guid}/tickets", LinkTicket);
        act.MapDelete("/{id:guid}/tickets/{ticketId:guid}", UnlinkTicket);
        act.MapPost("/drafts/from-tickets", DraftFromTickets);
    }

    // ---------- Roles ----------

    private static string? RoleOf(ClaimsPrincipal user) => user.FindFirst(StaffClaims.Role)?.Value;

    /// <summary>Technical staff read published articles only (a small inline rule rather than another policy).</summary>
    private static bool IsTechnical(ClaimsPrincipal user) => RoleOf(user) == nameof(StaffRole.Technical);

    private static bool IsPlatformOwner(ClaimsPrincipal user) => RoleOf(user) == nameof(StaffRole.PlatformOwner);

    private static bool IsAdminLike(ClaimsPrincipal user) =>
        RoleOf(user) is nameof(StaffRole.Admin) or nameof(StaffRole.PlatformOwner);

    private static bool CanEdit(ClaimsPrincipal user) =>
        RoleOf(user) is nameof(StaffRole.Admin) or nameof(StaffRole.PlatformOwner) or nameof(StaffRole.Support);

    private static (Guid Id, string Name) Me(ClaimsPrincipal user) =>
        (Guid.TryParse(user.FindFirst(StaffClaims.Subject)?.Value, out var id) ? id : Guid.Empty,
            user.FindFirst(StaffClaims.Name)?.Value ?? "Kavanii staff");

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    private static IResult Bad(string message) => Problem(StatusCodes.Status400BadRequest, message);

    private static IResult NotFound() => Problem(StatusCodes.Status404NotFound, "That article wasn't found.");

    private static IResult Conflict(string message) => Problem(StatusCodes.Status409Conflict, message);

    private static IResult TechnicalCant() =>
        Problem(StatusCodes.Status403Forbidden, "Technical staff can read published articles only.");

    private static string Target(KbArticle a) => $"KB {a.Slug} ({a.Id})";

    private static DateTime Now(TimeProvider clock) => clock.GetUtcNow().UtcDateTime;

    // ---------- Reading ----------

    /// <summary>What this person may see: everything, or (Technical) published articles that aren't archived.</summary>
    private static IQueryable<KbArticle> Visible(BackOfficeDbContext db, ClaimsPrincipal user)
    {
        var query = db.Set<KbArticle>().AsNoTracking();
        return IsTechnical(user)
            ? query.Where(a => a.PublishedVersion != null && a.Status != KbStatuses.Archived)
            : query;
    }

    private static async Task<IResult> List(BackOfficeDbContext db, ClaimsPrincipal user, TimeProvider clock,
        string? search, string? kind, string? status, string? audience, string? module, string? owner, string? reviewDue,
        int? page, int? pageSize, CancellationToken ct)
    {
        var technical = IsTechnical(user);
        var size = Math.Clamp(pageSize ?? 50, 1, 200);
        var number = Math.Max(1, page ?? 1);
        var query = Visible(db, user);

        var st = (status ?? "").Trim().ToLowerInvariant();
        if (st is "" or "active") query = query.Where(a => a.Status != KbStatuses.Archived);
        else if (st == "all") { }
        else if (KbStatuses.All.Contains(st))
            query = st == KbStatuses.Published
                ? query.Where(a => a.Status == KbStatuses.Published)
                : query.Where(a => a.Status == st);
        else return Bad("Status must be draft, in-review, published, archived, active or all.");

        if (!string.IsNullOrWhiteSpace(kind))
        {
            var k = kind.Trim().ToLowerInvariant();
            if (!KbKinds.All.Contains(k)) return Bad("That kind of article isn't known.");
            query = query.Where(a => a.Kind == k);
        }
        if (!string.IsNullOrWhiteSpace(audience))
        {
            var au = audience.Trim().ToLowerInvariant();
            if (!KbAudiences.All.Contains(au)) return Bad("Audience must be public, customers or staff.");
            query = query.Where(a => a.Audience == au);
        }
        if (!string.IsNullOrWhiteSpace(module))
        {
            var m = module.Trim().ToLowerInvariant();
            query = query.Where(a => a.Module != null && a.Module.ToLower() == m);
        }
        if (!string.IsNullOrWhiteSpace(owner))
        {
            if (owner.Trim() == "me")
            {
                var me = Me(user).Id;
                query = query.Where(a => a.OwnerId == me);
            }
            else if (owner.Trim() == "none") query = query.Where(a => a.OwnerId == null);
            else if (Guid.TryParse(owner, out var ownerId)) query = query.Where(a => a.OwnerId == ownerId);
            else return Bad("Owner must be a staff id, me or none.");
        }
        if (!string.IsNullOrWhiteSpace(reviewDue))
        {
            var now = Now(clock);
            var soon = now.AddDays(ReviewWindowDays);
            query = reviewDue.Trim().ToLowerInvariant() switch
            {
                "overdue" => query.Where(a => a.ReviewDueUtc != null && a.ReviewDueUtc < now),
                "soon" => query.Where(a => a.ReviewDueUtc != null && a.ReviewDueUtc <= soon),
                _ => query,
            };
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            if (term.Length > 200) return Bad("Search for up to 200 characters.");
            // Archived articles never come up in a search unless asked for.
            if (st != KbStatuses.Archived) query = query.Where(a => a.Status != KbStatuses.Archived);
            var versions = db.Set<KbArticleVersion>();
            query = technical
                ? query.Where(a =>
                    (a.PublishedTitle != null && a.PublishedTitle.ToLower().Contains(term)) ||
                    (a.Tags != null && a.Tags.Contains(term)) ||
                    versions.Any(v => v.ArticleId == a.Id && v.Version == a.PublishedVersion && v.Body.ToLower().Contains(term)))
                : query.Where(a =>
                    a.Title.ToLower().Contains(term) ||
                    (a.Tags != null && a.Tags.Contains(term)) ||
                    (a.Module != null && a.Module.ToLower().Contains(term)) ||
                    versions.Any(v => v.ArticleId == a.Id &&
                                      (v.Version == a.CurrentVersion || v.Version == a.PublishedVersion) &&
                                      v.Body.ToLower().Contains(term)));
        }

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(a => a.UpdatedUtc).ThenBy(a => a.Title)
            .Skip((number - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(new { items = await RowsAsync(db, rows, technical, ct), total, page = number, pageSize = size });
    }

    private static async Task<List<KbArticleDto>> RowsAsync(BackOfficeDbContext db, List<KbArticle> rows, bool technical,
        CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var ids = rows.Select(a => a.Id).ToList();
        var ownerIds = rows.Where(a => a.OwnerId != null).Select(a => a.OwnerId!.Value).Distinct().ToList();
        var owners = await db.StaffUsers.AsNoTracking().Where(s => ownerIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var summaries = await db.Set<KbArticleVersion>().AsNoTracking().Where(v => ids.Contains(v.ArticleId))
            .Select(v => new { v.ArticleId, v.Version, v.Summary }).ToListAsync(ct);
        return rows.Select(a =>
        {
            var shown = technical ? a.PublishedVersion : a.CurrentVersion;
            var summary = summaries.FirstOrDefault(s => s.ArticleId == a.Id && s.Version == shown)?.Summary;
            return Dto(a, a.OwnerId is { } o ? owners.GetValueOrDefault(o) : null, summary, technical);
        }).ToList();
    }

    private static KbArticleDto Dto(KbArticle a, string? ownerName, string? summary, bool technical) => new(
        a.Id, a.Slug, technical ? a.PublishedTitle ?? a.Title : a.Title, a.Kind, a.Audience, a.Module, a.OwnerId, ownerName,
        a.ReviewDueUtc, a.Status, technical ? a.PublishedVersion ?? 0 : a.CurrentVersion, a.PublishedVersion,
        a.ExternalHelpUrl, SplitTags(a.Tags), a.UsableByAi, AiUsable(a), a.IssueState, a.IsAiDraft, a.AiSourceTicketCount,
        technical ? null : a.ReviewRequestedBy, summary, a.CreatedUtc, a.UpdatedUtc);

    /// <summary>The AI support agent may use an article only when the owner allows it and a version is published.</summary>
    public static bool AiUsable(KbArticle a) => a.UsableByAi && a.PublishedVersion != null && a.Status != KbStatuses.Archived;

    private static string[] SplitTags(string? tags) =>
        string.IsNullOrEmpty(tags) ? [] : tags.Split(',', StringSplitOptions.RemoveEmptyEntries);

    private static KbVersionDto Dto(KbArticleVersion v) =>
        new(v.Version, v.Title, v.Body, v.Summary, v.ChangeNote, v.AuthorId, v.AuthorName, v.CreatedUtc);

    private static async Task<IResult> Get(Guid id, BackOfficeDbContext db, ClaimsPrincipal user, CancellationToken ct)
    {
        var a = await Visible(db, user).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        return Results.Ok(await DetailAsync(db, a, user, ct));
    }

    private static async Task<KbArticleDetailDto> DetailAsync(BackOfficeDbContext db, KbArticle a, ClaimsPrincipal user,
        CancellationToken ct)
    {
        var technical = IsTechnical(user);
        var owner = a.OwnerId is { } o
            ? await db.StaffUsers.AsNoTracking().Where(s => s.Id == o).Select(s => s.Name).FirstOrDefaultAsync(ct)
            : null;
        var versions = await db.Set<KbArticleVersion>().AsNoTracking().Where(v => v.ArticleId == a.Id)
            .OrderByDescending(v => v.Version).ToListAsync(ct);
        var current = versions.First(v => v.Version == a.CurrentVersion);
        var published = a.PublishedVersion is { } p ? versions.FirstOrDefault(v => v.Version == p) : null;

        if (technical)
        {
            var only = Dto(published!);
            return new KbArticleDetailDto(Dto(a, owner, published!.Summary, true), only, only,
                [new KbVersionSummaryDto(only.Version, only.Title, only.ChangeNote, only.AuthorName, only.CreatedUtc)],
                [], [], false, false, null);
        }

        var approvals = await db.Set<KbApproval>().AsNoTracking().Where(x => x.ArticleId == a.Id)
            .OrderByDescending(x => x.Utc).ToListAsync(ct);
        var ticketIds = await db.Set<KbTicketLink>().AsNoTracking().Where(l => l.ArticleId == a.Id)
            .Select(l => l.TicketId).ToListAsync(ct);
        var tickets = (await db.SupportTickets.AsNoTracking().Where(t => ticketIds.Contains(t.Id))
                .OrderByDescending(t => t.Number).ToListAsync(ct))
            .Select(t => new KbLinkedTicketDto(t.Id, t.NumberText, t.Subject, t.Status)).ToList();

        var why = WhyCantApprove(a, current, user);
        return new KbArticleDetailDto(
            Dto(a, owner, current.Summary, false), Dto(current), published is null ? null : Dto(published),
            versions.Select(v => new KbVersionSummaryDto(v.Version, v.Title, v.ChangeNote, v.AuthorName, v.CreatedUtc)).ToList(),
            approvals.Select(x => new KbApprovalDto(x.Version, x.RequestedBy, x.ApprovedBy, x.Decision, x.Comment, x.Utc)).ToList(),
            tickets, CanEdit(user) && a.Status != KbStatuses.Archived, why is null, why);
    }

    private static async Task<IResult> GetVersion(Guid id, int version, BackOfficeDbContext db, ClaimsPrincipal user,
        CancellationToken ct)
    {
        var a = await Visible(db, user).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (IsTechnical(user) && version != a.PublishedVersion) return TechnicalCant();
        var v = await db.Set<KbArticleVersion>().AsNoTracking()
            .FirstOrDefaultAsync(x => x.ArticleId == id && x.Version == version, ct);
        return v is null ? Problem(StatusCodes.Status404NotFound, "That version wasn't found.") : Results.Ok(Dto(v));
    }

    /// <summary>Published, active known issues (optionally for one module), for the ticket screen and the contact centre.</summary>
    private static async Task<IResult> KnownIssues(BackOfficeDbContext db, ClaimsPrincipal user, string? module,
        CancellationToken ct)
    {
        var query = db.Set<KbArticle>().AsNoTracking().Where(a =>
            a.Kind == KbKinds.KnownIssue && a.IssueState == KbIssueStates.Active && a.PublishedVersion != null &&
            a.Status != KbStatuses.Archived);
        if (!string.IsNullOrWhiteSpace(module))
        {
            var m = module.Trim().ToLowerInvariant();
            query = query.Where(a => a.Module != null && a.Module.ToLower() == m);
        }
        var rows = await query.OrderByDescending(a => a.UpdatedUtc).Take(100).ToListAsync(ct);
        // Everyone sees the published words here.
        return Results.Ok(new { items = await RowsAsync(db, rows, technical: true, ct) });
    }

    /// <summary>Articles to review: the review date is in the next 30 days or has passed.</summary>
    private static async Task<IResult> ReviewDue(BackOfficeDbContext db, ClaimsPrincipal user, TimeProvider clock,
        CancellationToken ct)
    {
        if (IsTechnical(user)) return TechnicalCant();
        var soon = Now(clock).AddDays(ReviewWindowDays);
        var rows = await db.Set<KbArticle>().AsNoTracking()
            .Where(a => a.Status != KbStatuses.Archived && a.ReviewDueUtc != null && a.ReviewDueUtc <= soon)
            .OrderBy(a => a.ReviewDueUtc).Take(500).ToListAsync(ct);
        return Results.Ok(new { items = await RowsAsync(db, rows, false, ct) });
    }

    /// <summary>Who can own an article: active Support, Admin and Platform Owner staff.</summary>
    private static async Task<IResult> Owners(BackOfficeDbContext db, ClaimsPrincipal user, CancellationToken ct)
    {
        if (IsTechnical(user)) return TechnicalCant();
        var items = await db.StaffUsers.AsNoTracking()
            .Where(s => s.IsActive && (s.Role == StaffRole.Support || s.Role == StaffRole.Admin || s.Role == StaffRole.PlatformOwner))
            .OrderBy(s => s.Name).Select(s => new KbOwnerDto(s.Id, s.Name)).ToListAsync(ct);
        return Results.Ok(new { items });
    }

    // ---------- Writing ----------

    private sealed record CheckedArticle(
        string Title, string Body, string? Summary, string? ChangeNote, string Kind, string Audience, string? Module,
        Guid? OwnerId, DateTime? ReviewDueUtc, string? ExternalHelpUrl, string? Tags, bool UsableByAi, string? IssueState);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9 _\-]*$")]
    private static partial Regex TagShape();

    private static async Task<(CheckedArticle? Value, IResult? Error)> CheckAsync(ArticleRequest? r, BackOfficeDbContext db,
        CancellationToken ct)
    {
        if (r is null) return (null, Bad("Send the article."));
        var title = (r.Title ?? "").Trim();
        if (title.Length is 0 or > KbLimits.Title) return (null, Bad($"Give the article a title of up to {KbLimits.Title} characters."));
        var body = (r.Body ?? "").Replace("\r\n", "\n").TrimEnd();
        if (body.Length > KbLimits.Body) return (null, Bad("An article can be up to 50,000 characters."));
        var summary = Blank(r.Summary);
        if (summary is { Length: > KbLimits.Summary }) return (null, Bad($"The summary can be up to {KbLimits.Summary} characters."));
        var note = Blank(r.ChangeNote);
        if (note is { Length: > KbLimits.ChangeNote }) return (null, Bad($"The change note can be up to {KbLimits.ChangeNote} characters."));
        var kind = (r.Kind ?? KbKinds.Guide).Trim().ToLowerInvariant();
        if (!KbKinds.All.Contains(kind)) return (null, Bad("That kind of article isn't known."));
        var audience = (r.Audience ?? KbAudiences.Staff).Trim().ToLowerInvariant();
        if (!KbAudiences.All.Contains(audience)) return (null, Bad("Audience must be public, customers or staff."));
        var module = Blank(r.Module);
        if (module is { Length: > KbLimits.Module }) return (null, Bad($"The module can be up to {KbLimits.Module} characters."));

        if (r.OwnerId is { } ownerId && !await db.StaffUsers.AnyAsync(s => s.Id == ownerId && s.IsActive &&
                (s.Role == StaffRole.Support || s.Role == StaffRole.Admin || s.Role == StaffRole.PlatformOwner), ct))
            return (null, Bad("The owner must be an active Support, Admin or Platform Owner staff member."));

        var url = Blank(r.ExternalHelpUrl);
        if (url is not null && (url.Length > KbLimits.Url || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                                uri.Scheme != Uri.UriSchemeHttps))
            return (null, Bad("The help link must be a full https:// address of up to 500 characters."));

        var tags = (r.Tags ?? []).Select(x => (x ?? "").Trim().ToLowerInvariant()).Where(x => x.Length > 0).Distinct().ToList();
        if (tags.Count > MaxTags) return (null, Bad($"An article can have up to {MaxTags} tags."));
        if (tags.Any(x => x.Length > MaxTagLength || !TagShape().IsMatch(x)))
            return (null, Bad($"Tags can use letters, numbers, spaces, - and _, up to {MaxTagLength} characters each."));
        var joined = tags.Count == 0 ? null : string.Join(",", tags);
        if (joined is { Length: > KbLimits.Tags }) return (null, Bad("Those tags are too long together. Use fewer."));

        string? issue = null;
        if (kind == KbKinds.KnownIssue)
        {
            issue = (r.IssueState ?? KbIssueStates.Active).Trim().ToLowerInvariant();
            if (issue is not (KbIssueStates.Active or KbIssueStates.Resolved)) return (null, Bad("A known issue is active or resolved."));
        }

        DateTime? due = r.ReviewDueUtc is { } d ? DateTime.SpecifyKind(d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : d, DateTimeKind.Utc) : null;
        return (new CheckedArticle(title, body, summary, note, kind, audience, module, r.OwnerId, due, url, joined,
            r.UsableByAi ?? false, issue), null);
    }

    private static string? Blank(string? value)
    {
        var v = (value ?? "").Trim();
        return v.Length == 0 ? null : v;
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NotSlug();

    private static async Task<string> UniqueSlugAsync(BackOfficeDbContext db, string title, CancellationToken ct)
    {
        var slug = NotSlug().Replace(title.ToLowerInvariant(), "-").Trim('-');
        if (slug.Length > 100) slug = slug[..100].TrimEnd('-');
        if (slug.Length == 0) slug = "article";
        var prefix = slug + "-";
        var taken = (await db.Set<KbArticle>().Where(a => a.Slug == slug || a.Slug.StartsWith(prefix))
            .Select(a => a.Slug).ToListAsync(ct)).ToHashSet();
        if (!taken.Contains(slug)) return slug;
        for (var i = 2; ; i++)
            if (!taken.Contains(prefix + i)) return prefix + i;
    }

    private static async Task<IResult> Create(ArticleRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var (c, error) = await CheckAsync(request, db, ct);
        if (error is not null) return error;
        var me = Me(user);
        var now = Now(clock);
        var article = new KbArticle
        {
            Slug = await UniqueSlugAsync(db, c!.Title, ct), Title = c.Title, Kind = c.Kind, Audience = c.Audience,
            Module = c.Module, OwnerId = c.OwnerId ?? me.Id, ReviewDueUtc = c.ReviewDueUtc, Status = KbStatuses.Draft,
            CurrentVersion = 1, ExternalHelpUrl = c.ExternalHelpUrl, Tags = c.Tags, UsableByAi = c.UsableByAi,
            IssueState = c.IssueState, CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<KbArticle>().Add(article);
        db.Set<KbArticleVersion>().Add(new KbArticleVersion
        {
            ArticleId = article.Id, Version = 1, Title = c.Title, Body = c.Body, Summary = c.Summary,
            ChangeNote = c.ChangeNote ?? "First draft.", AuthorId = me.Id, AuthorName = me.Name, CreatedUtc = now,
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, KbAuditActions.Create, Target(article), AuditStatus.Success, $"Draft \"{article.Title}\".");
        return Results.Ok(await DetailAsync(db, article, user, ct));
    }

    /// <summary>Saves the details; a changed title, summary or body makes a new version, which goes back to draft.</summary>
    private static async Task<IResult> Edit(Guid id, ArticleRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.Set<KbArticle>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (a.Status == KbStatuses.Archived) return Conflict("This article is archived and can't be changed.");
        var (c, error) = await CheckAsync(request, db, ct);
        if (error is not null) return error;
        var current = await db.Set<KbArticleVersion>().FirstAsync(v => v.ArticleId == id && v.Version == a.CurrentVersion, ct);
        var me = Me(user);
        var now = Now(clock);

        var newVersion = c!.Title != current.Title || c.Body != current.Body || c.Summary != current.Summary;
        if (newVersion)
        {
            a.CurrentVersion++;
            db.Set<KbArticleVersion>().Add(new KbArticleVersion
            {
                ArticleId = a.Id, Version = a.CurrentVersion, Title = c.Title, Body = c.Body, Summary = c.Summary,
                ChangeNote = c.ChangeNote, AuthorId = me.Id, AuthorName = me.Name, CreatedUtc = now,
            });
            a.Title = c.Title;
            a.Status = KbStatuses.Draft;
            a.ReviewRequestedBy = null;
        }
        a.Kind = c.Kind;
        a.Audience = c.Audience;
        a.Module = c.Module;
        if (c.OwnerId is { } owner) a.OwnerId = owner;
        a.ReviewDueUtc = c.ReviewDueUtc;
        a.ExternalHelpUrl = c.ExternalHelpUrl;
        a.Tags = c.Tags;
        a.UsableByAi = c.UsableByAi;
        a.IssueState = c.IssueState;
        a.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, KbAuditActions.Edit, Target(a), AuditStatus.Success,
            newVersion ? $"Version {a.CurrentVersion} of \"{a.Title}\"." : $"Details of \"{a.Title}\".");
        return Results.Ok(await DetailAsync(db, a, user, ct));
    }

    private static async Task<IResult> Submit(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var a = await db.Set<KbArticle>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (a.Status != KbStatuses.Draft) return Conflict("Only a draft can be submitted for review.");
        if (a.PublishedVersion == a.CurrentVersion) return Conflict("This version is already published.");
        a.Status = KbStatuses.InReview;
        a.ReviewRequestedBy = Me(user).Name;
        a.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, KbAuditActions.Submit, Target(a), AuditStatus.Success,
            $"Version {a.CurrentVersion} of \"{a.Title}\" for review.");
        return Results.Ok(await DetailAsync(db, a, user, ct));
    }

    /// <summary>
    /// Why this person can't approve the current version, or null when they can: they must be the owner or an Admin
    /// (or Platform Owner), and not the version's author unless they're a Platform Owner.
    /// </summary>
    private static string? WhyCantApprove(KbArticle a, KbArticleVersion version, ClaimsPrincipal user)
    {
        if (!CanEdit(user)) return "Only Support, Admins and Platform Owners can approve articles.";
        if (a.Status == KbStatuses.Archived) return "This article is archived.";
        if (a.Status != KbStatuses.InReview) return "Submit it for review first.";
        var me = Me(user).Id;
        if (a.OwnerId != me && !IsAdminLike(user)) return "Only the article's owner or an Admin can approve it.";
        if (version.AuthorId == me && !IsPlatformOwner(user))
            return "You wrote this version, so someone else needs to approve it.";
        return null;
    }

    private static async Task<IResult> Approve(Guid id, DecisionRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.Set<KbArticle>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        var version = await db.Set<KbArticleVersion>().FirstAsync(v => v.ArticleId == id && v.Version == a.CurrentVersion, ct);
        if (WhyCantApprove(a, version, user) is { } why)
            return a.Status != KbStatuses.InReview ? Conflict(why) : Problem(StatusCodes.Status403Forbidden, why);
        var comment = Blank(request?.Comment);
        if (comment is { Length: > KbLimits.Comment }) return Bad("A comment can be up to 2,000 characters.");
        var me = Me(user);
        var now = Now(clock);
        db.Set<KbApproval>().Add(new KbApproval
        {
            ArticleId = a.Id, Version = a.CurrentVersion, RequestedBy = a.ReviewRequestedBy, ApprovedById = me.Id,
            ApprovedBy = me.Name, Decision = KbDecisions.Approved, Comment = comment, Utc = now,
        });
        a.Status = KbStatuses.Published;
        a.PublishedVersion = a.CurrentVersion;
        a.PublishedTitle = version.Title;
        a.ReviewRequestedBy = null;
        a.ReviewDueUtc ??= now.AddMonths(DefaultReviewMonths);
        a.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, KbAuditActions.Approve, Target(a), AuditStatus.Success,
            $"Published version {a.PublishedVersion} of \"{a.Title}\".");
        return Results.Ok(await DetailAsync(db, a, user, ct));
    }

    private static async Task<IResult> RequestChanges(Guid id, DecisionRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.Set<KbArticle>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (a.Status != KbStatuses.InReview) return Conflict("Only an article in review can be sent back.");
        var me = Me(user);
        if (a.OwnerId != me.Id && !IsAdminLike(user))
            return Problem(StatusCodes.Status403Forbidden, "Only the article's owner or an Admin can request changes.");
        var comment = Blank(request?.Comment);
        if (comment is null) return Bad("Say what needs to change.");
        if (comment.Length > KbLimits.Comment) return Bad("A comment can be up to 2,000 characters.");
        var now = Now(clock);
        db.Set<KbApproval>().Add(new KbApproval
        {
            ArticleId = a.Id, Version = a.CurrentVersion, RequestedBy = a.ReviewRequestedBy, ApprovedById = me.Id,
            ApprovedBy = me.Name, Decision = KbDecisions.ChangesRequested, Comment = comment, Utc = now,
        });
        a.Status = KbStatuses.Draft;
        a.ReviewRequestedBy = null;
        a.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, KbAuditActions.RequestChanges, Target(a), AuditStatus.Success,
            $"Changes requested on version {a.CurrentVersion} of \"{a.Title}\".");
        return Results.Ok(await DetailAsync(db, a, user, ct));
    }

    private static async Task<IResult> Archive(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var a = await db.Set<KbArticle>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (a.Status == KbStatuses.Archived) return Conflict("This article is already archived.");
        a.Status = KbStatuses.Archived;
        a.ReviewRequestedBy = null;
        a.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, KbAuditActions.Archive, Target(a), AuditStatus.Success, $"Archived \"{a.Title}\".");
        return Results.Ok(await DetailAsync(db, a, user, ct));
    }

    private static async Task<IResult> SetIssueState(Guid id, IssueStateRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.Set<KbArticle>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (a.Kind != KbKinds.KnownIssue) return Conflict("Only a known issue is active or resolved.");
        if (a.Status == KbStatuses.Archived) return Conflict("This article is archived and can't be changed.");
        var state = (request?.State ?? "").Trim().ToLowerInvariant();
        if (state is not (KbIssueStates.Active or KbIssueStates.Resolved)) return Bad("A known issue is active or resolved.");
        if (state != a.IssueState)
        {
            a.IssueState = state;
            a.UpdatedUtc = Now(clock);
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, KbAuditActions.Issue, Target(a), AuditStatus.Success,
                $"\"{a.Title}\" marked {state}.");
        }
        return Results.Ok(await DetailAsync(db, a, user, ct));
    }

    private static async Task<IResult> LinkTicket(Guid id, TicketLinkRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.Set<KbArticle>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (request?.TicketId is not { } ticketId) return Bad("Say which ticket this article answered.");
        var ticket = await db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return Problem(StatusCodes.Status404NotFound, "That ticket wasn't found.");
        if (!await db.Set<KbTicketLink>().AnyAsync(l => l.ArticleId == id && l.TicketId == ticketId, ct))
        {
            db.Set<KbTicketLink>().Add(new KbTicketLink { ArticleId = id, TicketId = ticketId, CreatedUtc = Now(clock) });
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, KbAuditActions.Link, Target(a), AuditStatus.Success,
                $"\"{a.Title}\" answered {ticket.NumberText}.");
        }
        return Results.Ok(await DetailAsync(db, a, user, ct));
    }

    private static async Task<IResult> UnlinkTicket(Guid id, Guid ticketId, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, CancellationToken ct)
    {
        var a = await db.Set<KbArticle>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        var link = await db.Set<KbTicketLink>().FirstOrDefaultAsync(l => l.ArticleId == id && l.TicketId == ticketId, ct);
        if (link is not null)
        {
            db.Set<KbTicketLink>().Remove(link);
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, KbAuditActions.Link, Target(a), AuditStatus.Success,
                $"Ticket link removed from \"{a.Title}\".");
        }
        return Results.Ok(await DetailAsync(db, a, user, ct));
    }

    // ---------- AI draft from resolved tickets ----------

    private static async Task<IResult> DraftFromTickets(DraftFromTicketsRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, IServiceProvider services, CancellationToken ct)
    {
        var ids = (request?.TicketIds ?? []).Distinct().ToList();
        if (ids.Count is < MinDraftTickets or > MaxDraftTickets)
            return Bad($"Choose {MinDraftTickets} to {MaxDraftTickets} resolved tickets.");
        var tickets = await db.SupportTickets.AsNoTracking().Where(t => ids.Contains(t.Id)).ToListAsync(ct);
        if (tickets.Count != ids.Count) return Problem(StatusCodes.Status404NotFound, "One of those tickets wasn't found.");
        var open = tickets.Where(t => !ResolvedTicketStatuses.Contains((t.Status ?? "").ToLowerInvariant())).ToList();
        if (open.Count > 0)
            return Bad($"Only resolved tickets can be used. Not resolved yet: {string.Join(", ", open.Select(t => t.NumberText))}.");

        var messages = await db.SupportMessages.AsNoTracking()
            .Where(m => ids.Contains(m.TicketId) && m.Visibility == MessageVisibility.Public)
            .OrderBy(m => m.Id).ToListAsync(ct);
        var sources = tickets.OrderBy(t => t.Number).Select(t =>
        {
            var mine = messages.Where(m => m.TicketId == t.Id).ToList();
            var names = new List<string>();
            void Add(string? v) { if (!string.IsNullOrWhiteSpace(v)) names.Add(v); }
            Add(t.RequesterName);
            Add(t.PracticeName);
            foreach (var m in mine.Where(m => m.From == MessageFrom.Customer)) Add(m.AuthorName);
            // The requester's email and phone are removed by pattern; give them too, in case they're written oddly.
            Add(t.RequesterEmail);
            Add(t.Phone);
            return new KnowledgeTicketSource(t.NumberText, t.Subject, t.Resolution, t.Module,
                mine.Where(m => m.From == MessageFrom.Support).Select(m => m.Text).ToList(), names);
        }).ToList();

        var drafter = services.GetService<IKnowledgeDrafter>() ?? new TemplateKnowledgeDrafter();
        var draft = drafter.Draft(sources);
        var me = Me(user);
        var now = Now(clock);
        var title = string.IsNullOrWhiteSpace(draft.Title) ? "Draft from resolved tickets" : draft.Title.Trim();
        if (title.Length > KbLimits.Title) title = title[..KbLimits.Title];
        var body = draft.Body.Length > KbLimits.Body ? draft.Body[..KbLimits.Body] : draft.Body;
        var summary = draft.Summary.Length > KbLimits.Summary ? draft.Summary[..KbLimits.Summary] : draft.Summary;
        var tags = draft.Tags.Select(x => x.ToLowerInvariant()).Where(x => x.Length <= MaxTagLength && TagShape().IsMatch(x))
            .Distinct().Take(MaxTags).ToList();
        var module = draft.Module is { Length: > KbLimits.Module } m2 ? m2[..KbLimits.Module] : draft.Module;

        var article = new KbArticle
        {
            Slug = await UniqueSlugAsync(db, title, ct), Title = title, Kind = KbKinds.Troubleshooting,
            Audience = KbAudiences.Staff, Module = module, OwnerId = me.Id, Status = KbStatuses.Draft, CurrentVersion = 1,
            Tags = tags.Count == 0 ? null : string.Join(",", tags),
            // The owner's intent; the AI agent still can't use it until a version is approved and published.
            UsableByAi = true, IsAiDraft = true, AiSourceTicketCount = tickets.Count, CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<KbArticle>().Add(article);
        db.Set<KbArticleVersion>().Add(new KbArticleVersion
        {
            ArticleId = article.Id, Version = 1, Title = title, Body = body, Summary = summary,
            ChangeNote = $"AI draft from {tickets.Count} resolved tickets. Needs approval.", AuthorId = me.Id,
            AuthorName = me.Name, CreatedUtc = now,
        });
        foreach (var t in tickets)
            db.Set<KbTicketLink>().Add(new KbTicketLink { ArticleId = article.Id, TicketId = t.Id, CreatedUtc = now });
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, KbAuditActions.Draft, Target(article), AuditStatus.Success,
            $"AI draft \"{title}\" from {tickets.Count} tickets.");
        return Results.Ok(await DetailAsync(db, article, user, ct));
    }
}
