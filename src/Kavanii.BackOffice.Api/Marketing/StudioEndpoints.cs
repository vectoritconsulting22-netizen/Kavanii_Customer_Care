using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

// ---------- Requests and DTOs ----------

public sealed record ProgramRequest(string? Name, string? Objective, string? Offer, string? Audience, decimal? Budget,
    DateOnly? StartDate, DateOnly? EndDate, string? TargetConversion, string? CallToAction, string? LandingUrl,
    Guid? OwnerId, string[]? Channels, string? ContentMode = null, string? Plan = null, string? ImagePrompt = null);

/// <summary>"Create with AI": a goal in plain words, plus anything already decided. AI fills in the rest of the brief.</summary>
public sealed record ProgramAiDraftRequest(string? Goal, string[]? Channels, decimal? Budget, DateOnly? StartDate,
    DateOnly? EndDate, string? LandingUrl, string? ContentMode);

public sealed record ReasonRequest(string? Reason);

public sealed record ImageChoiceRequest(Guid? ImageId);

public sealed record StudioItemRequest(string? Channel, string? Headline, string? Body, string? ShortBody,
    string? Hashtags, string? Cta, string? LandingUrl, string? TargetKeyword, string? PageTitle,
    string? MetaDescription, string? Headings, string? InternalLinks, bool? Paid);

/// <summary>
/// Makes the content package. <see cref="CopySource"/> "user" or "ai"; <see cref="ImageSource"/> "user" (with
/// <see cref="ImageId"/>), "ai" (with <see cref="ImagePrompt"/>), "default" or "none".
/// </summary>
public sealed record PackageRequest(string? CopySource, string? ImageSource, Guid? ImageId, string? ImagePrompt,
    string? ImageAltText, bool AiSuggest, string[]? Channels, List<StudioItemRequest>? Items);

public sealed record ScheduleRequest(DateTime? ScheduledUtc);

public sealed record StudioCheckRequest(Guid ProgramId, Guid? ItemId, Guid? ImageId, StudioItemRequest? Item);

public sealed record StudioSettingsRequest(string? Disclaimer, string? ForbiddenTerms, int? MaxHashtags);

public sealed record ProgramDto(Guid Id, string Name, string? Objective, string? Offer, string? Audience, decimal? Budget,
    DateOnly? StartDate, DateOnly? EndDate, string? TargetConversion, string? CallToAction, string? LandingUrl,
    Guid? OwnerId, string? OwnerName, IReadOnlyList<string> Channels, string Status, bool Paused, string? PausedReason,
    string DisplayStatus, Guid? ImageId, string? ImageUrl, string? SubmittedByName, DateTime? SubmittedUtc,
    string? ApprovedByName, DateTime? ApprovedUtc, string? RejectedReason, string Slug, string CreatedBy,
    DateTime CreatedUtc, DateTime UpdatedUtc, IReadOnlyDictionary<string, int> ItemCounts, string? ContentMode = null,
    string? Plan = null, string? ImagePrompt = null, bool AiDrafted = false);

public sealed record StudioItemSummaryDto(Guid Id, Guid ProgramId, string ProgramName, string Channel, string Mode,
    string CopySource, string ImageSource, string? Headline, string? Snippet, string Status, int Version, Guid? ImageId,
    string? ImageUrl, string? ImageAlt, int Errors, int Warnings, DateTime? ScheduledUtc, DateTime? QueuedUtc,
    DateTime UpdatedUtc);

public static class StudioAuditActions
{
    public const string Program = "marketing.program";
    public const string Studio = "marketing.studio";
    public const string Queue = "marketing.studio.queue";
    public const string Media = "marketing.media";
    public const string Settings = "marketing.studio.settings";
}

public static class StudioSetup
{
    public static IServiceCollection AddStudio(this IServiceCollection services)
    {
        services.AddScoped<ICampaignGate, ProgramCampaignGate>();
        services.AddTransient(sp => ImageGenerators.From(sp.GetRequiredService<IConfiguration>(),
            sp.GetService<OpenAiProvider>(), sp.GetService<AiOptions>(), sp.GetService<AiUsageLog>()));
        return services;
    }
}

/// <summary>
/// Campaign Studio under /api/marketing: campaign briefs (<see cref="MarketingProgram"/>, "Campaign" in the app) with an
/// approval gate, and one content package per campaign with quality checks, versions, tracking and a simulated queue.
/// Nothing is posted or sent anywhere: queueing records an outbound event in the audit log.
/// <para>
/// Approval rule (campaigns and content): the approver must be someone other than the person who submitted it (for
/// content, whoever last changed it), unless the approver holds Marketing oversight (standard Admin and Platform owner roles).
/// </para>
/// </summary>
public static partial class MarketingEndpoints
{
    /// <summary>Marketing oversight (standard Admin and Platform owner roles): approve own work, archive campaigns.</summary>
    private static readonly string[] AdminRoles = [Perms.MarketingOversight];

    internal static bool IsAdminLike(ClaimsPrincipal user) => Perms.Can(user, AdminRoles);

    private static void MapStudioEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/programs", Programs);
        view.MapGet("/programs/{id:guid}", ProgramDetail);
        manage.MapPost("/programs", CreateProgram);
        manage.MapPost("/programs/ai-draft", DraftProgramWithAi);
        manage.MapPut("/programs/{id:guid}", UpdateProgram);
        manage.MapPost("/programs/{id:guid}/submit", SubmitProgram);
        manage.MapPost("/programs/{id:guid}/approve", ApproveProgram);
        manage.MapPost("/programs/{id:guid}/reject", RejectProgram);
        manage.MapPost("/programs/{id:guid}/pause", PauseProgram);
        manage.MapPost("/programs/{id:guid}/resume", ResumeProgram);
        manage.MapPost("/programs/{id:guid}/archive", ArchiveProgram).AddEndpointFilter(RoleFilter(AdminRoles));
        manage.MapPut("/programs/{id:guid}/image", SetProgramImage);
        manage.MapPost("/programs/{id:guid}/package", CreatePackage);
        manage.MapPost("/programs/{id:guid}/package/submit", SubmitPackage);
        manage.MapPost("/programs/{id:guid}/package/approve", ApprovePackage);
        manage.MapPost("/programs/{id:guid}/package/reject", RejectPackage);

        view.MapGet("/studio/items", StudioItems);
        view.MapGet("/studio/items/{id:guid}", StudioItemDetail);
        view.MapGet("/studio/items/{id:guid}/schema", StudioItemSchema);
        manage.MapPut("/studio/items/{id:guid}", UpdateStudioItem);
        manage.MapPut("/studio/items/{id:guid}/image", SetStudioItemImage);
        manage.MapPost("/studio/items/{id:guid}/regenerate", RegenerateStudioItem);
        manage.MapPost("/studio/items/{id:guid}/suggest", SuggestStudioItem);
        manage.MapPost("/studio/items/{id:guid}/submit", SubmitStudioItem);
        manage.MapPost("/studio/items/{id:guid}/approve", ApproveStudioItem);
        manage.MapPost("/studio/items/{id:guid}/reject", RejectStudioItem);
        manage.MapPost("/studio/items/{id:guid}/schedule", ScheduleStudioItem);
        manage.MapPost("/studio/items/{id:guid}/queue", QueueStudioItem);
        manage.MapPost("/studio/items/{id:guid}/publish", PublishStudioItemAgain);
        manage.MapPost("/studio/check", CheckStudioDraft);

        view.MapGet("/studio/settings", GetStudioSettings);
        manage.MapPut("/studio/settings", UpdateStudioSettings);
        MapRankingEndpoints(view, manage);
    }

    // ================= Campaign briefs =================

    private static string DisplayStatus(MarketingProgram p) =>
        p.Paused && p.Status != ProgramStatuses.Archived ? "paused" : p.Status;

    private static async Task<List<ProgramDto>> ProgramDtosAsync(BackOfficeDbContext db, List<MarketingProgram> rows,
        CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var counts = (await db.Set<StudioItem>().AsNoTracking().Where(i => ids.Contains(i.ProgramId))
                .GroupBy(i => new { i.ProgramId, i.Status }).Select(g => new { g.Key.ProgramId, g.Key.Status, Count = g.Count() })
                .ToListAsync(ct))
            .GroupBy(x => x.ProgramId).ToDictionary(g => g.Key, g => g.ToDictionary(x => x.Status, x => x.Count));
        var names = await NamesAsync(db, rows.Select(r => r.OwnerId), ct);
        return rows.Select(p => new ProgramDto(p.Id, p.Name, p.Objective, p.Offer, p.Audience, p.Budget, p.StartDate,
            p.EndDate, p.TargetConversion, p.CallToAction, p.LandingUrl, p.OwnerId,
            p.OwnerId is { } o ? names.GetValueOrDefault(o) : null, p.ChannelList(), p.Status, p.Paused, p.PausedReason,
            DisplayStatus(p), p.ImageId, p.ImageId is { } img ? MediaUrl(img) : null, p.SubmittedByName, p.SubmittedUtc,
            p.ApprovedByName, p.ApprovedUtc, p.RejectedReason, StudioRules.CampaignSlug(p), p.CreatedBy, p.CreatedUtc,
            p.UpdatedUtc, counts.GetValueOrDefault(p.Id) ?? new Dictionary<string, int>(), p.ContentMode, p.Plan,
            p.ImagePrompt, p.AiDrafted)).ToList();
    }

    internal static string? CannotApproveProgram(MarketingProgram p, Guid approverId, bool adminLike)
    {
        if (p.Status != ProgramStatuses.Submitted) return "Only a submitted campaign can be approved.";
        if (p.SubmittedById == approverId && !adminLike)
            return "Someone other than the person who submitted it must approve it (Admins and Platform Owners can approve their own).";
        return null;
    }

    private static async Task<object> ProgramDetailAsync(BackOfficeDbContext db, MarketingProgram p, ClaimsPrincipal user,
        CancellationToken ct)
    {
        var dto = (await ProgramDtosAsync(db, [p], ct))[0];
        var items = await StudioSummariesAsync(db, db.Set<StudioItem>().Where(i => i.ProgramId == p.Id), ct);
        var blocked = CannotApproveProgram(p, StaffId(user), IsAdminLike(user));
        var gate = ProgramCampaignGate.Evaluate(p, null);
        return new
        {
            campaign = dto,
            items,
            canApprove = CanManageArea(user, "content") && blocked is null,
            approveBlockedReason = p.Status == ProgramStatuses.Submitted ? blocked : null,
            gate = new { gate.Allowed, gate.Reason },
        };
    }

    private static async Task<IResult> Programs(string? status, BackOfficeDbContext db, CancellationToken ct)
    {
        var q = db.Set<MarketingProgram>().AsNoTracking();
        var s = Clean(status, 20);
        if (s == "paused") q = q.Where(p => p.Paused && p.Status != ProgramStatuses.Archived);
        else if (s is not null) q = q.Where(p => p.Status == s);
        else q = q.Where(p => p.Status != ProgramStatuses.Archived);
        var rows = await q.OrderByDescending(p => p.UpdatedUtc).Take(300).ToListAsync(ct);
        return Results.Ok(new { items = await ProgramDtosAsync(db, rows, ct) });
    }

    private static async Task<IResult> ProgramDetail(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, CancellationToken ct)
    {
        var p = await db.Set<MarketingProgram>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return p is null ? NotFound("campaign") : Results.Ok(await ProgramDetailAsync(db, p, user, ct));
    }

    private static async Task<string?> ApplyProgramAsync(BackOfficeDbContext db, MarketingProgram p, ProgramRequest r,
        CancellationToken ct)
    {
        var name = Clean(r.Name, 201);
        if (name is null) return "Enter a campaign name.";
        if (name.Length > 200) return "Keep the name to 200 characters.";
        if (r.Budget is { } budget && (budget < 0 || budget > 100_000_000m)) return "The budget must be zero or more (in AUD).";
        if (r.StartDate is { } start && r.EndDate is { } end && end < start) return "The end date must be on or after the start date.";
        var landing = Clean(r.LandingUrl, 501);
        if (landing is not null && (landing.Length > 500 || !StudioRules.IsWebUrl(landing)))
            return "The landing page must be a full web address starting with http:// or https://.";
        var channels = (r.Channels ?? []).Select(c => (c ?? "").Trim().ToLowerInvariant()).Where(c => c.Length > 0).Distinct().ToList();
        if (channels.FirstOrDefault(c => !StudioChannels.All.Contains(c)) is { } unknown)
            return $"\"{unknown}\" isn't a channel. Choose from LinkedIn, Facebook, Instagram, email, landing page, ads, SEO article and SMS.";
        if (r.OwnerId is { } ownerId && !await db.StaffUsers.AnyAsync(s => s.Id == ownerId && s.IsActive, ct))
            return "Choose an active staff member as the owner.";
        string? Field(string? v, int max, string label, ref string? error)
        {
            var c = Clean(v, max + 1);
            if (c is not null && c.Length > max) error ??= $"Keep the {label} to {max} characters.";
            return c;
        }
        string? err = null;
        var objective = Field(r.Objective, 2000, "objective", ref err);
        var offer = Field(r.Offer, 500, "product or offer", ref err);
        var audience = Field(r.Audience, 1000, "audience", ref err);
        var target = Field(r.TargetConversion, 500, "target conversion", ref err);
        var cta = Field(r.CallToAction, 200, "call to action", ref err);
        var plan = Field(r.Plan, 8000, "plan", ref err);
        var imagePrompt = Field(r.ImagePrompt, 1000, "graphic idea", ref err);
        if (err is not null) return err;
        var mode = Clean(r.ContentMode, 20)?.ToLowerInvariant();
        if (mode is not null && !ContentModes.All.Contains(mode))
            return "Choose how the content is made: Fully AI, your graphics with AI copy, or fully manual.";
        p.Name = name;
        p.Objective = objective;
        p.Offer = offer;
        p.Audience = audience;
        p.Budget = r.Budget;
        p.StartDate = r.StartDate;
        p.EndDate = r.EndDate;
        p.TargetConversion = target;
        p.CallToAction = cta;
        p.LandingUrl = landing;
        p.OwnerId = r.OwnerId;
        p.Channels = string.Join(',', StudioChannels.All.Where(channels.Contains));
        p.ContentMode = mode;
        p.Plan = plan;
        p.ImagePrompt = imagePrompt;
        return null;
    }

    private static async Task<IResult> CreateProgram(ProgramRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Bad("Enter the campaign brief.");
        var now = Now(clock);
        var p = new MarketingProgram { CreatedById = StaffId(user), CreatedBy = StaffName(user), CreatedUtc = now, UpdatedUtc = now };
        if (await ApplyProgramAsync(db, p, request, ct) is { } error) return Bad(error);
        db.Set<MarketingProgram>().Add(p);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Program, $"campaign {p.Id}", AuditStatus.Success, "create");
        return Results.Ok(await ProgramDetailAsync(db, p, user, ct));
    }

    private const string CampaignDraftSchema = """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["name", "objective", "offer", "audience", "targetConversion", "callToAction", "channels",
                       "contentMode", "imagePrompt", "plan"],
          "properties": {
            "name": { "type": "string", "description": "Short campaign name, under 80 characters." },
            "objective": { "type": "string", "description": "What the campaign should achieve, 1-3 sentences." },
            "offer": { "type": "string", "description": "The Kavanii product, feature or offer promoted." },
            "audience": { "type": "string", "description": "Which practices and roles (businesses only, no individuals)." },
            "targetConversion": { "type": "string", "description": "The measurable action counted as success." },
            "callToAction": { "type": "string", "description": "Short call to action, under 60 characters." },
            "channels": { "type": "array", "items": { "type": "string",
              "enum": ["linkedin", "facebook", "instagram", "email", "landing-page", "ads", "seo-article", "sms"] } },
            "contentMode": { "type": "string", "enum": ["ai-full", "ai-text", "manual"] },
            "imagePrompt": { "type": "string", "description": "What the campaign graphic should show. No words, logos, real people or patients." },
            "plan": { "type": "string", "description": "The campaign plan in plain text: key messages, a week-by-week timeline, the idea for each channel and what to measure. Use short lines starting with '- ' under headings ending with ':'." }
          }
        }
        """;

    /// <summary>
    /// "Create with AI": AI (the Growth provider, OpenAI by default) drafts the whole brief and plan from a goal. It's saved
    /// as a draft marked AI-drafted, so it still needs a person to review, submit and approve it before any content is made.
    /// Only the goal and campaign facts are sent (redacted), never lead or customer records.
    /// </summary>
    private static async Task<IResult> DraftProgramWithAi(ProgramAiDraftRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IAiClient ai, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var goal = Clean(request?.Goal, 2001);
        if (goal is null || goal.Length < 10) return Bad("Describe the campaign goal in a sentence or two.");
        if (goal.Length > 2000) return Bad("Keep the goal to 2000 characters.");
        var mode = Clean(request!.ContentMode, 20)?.ToLowerInvariant();
        if (mode is not null && !ContentModes.All.Contains(mode))
            return Bad("Choose how the content is made: Fully AI, your graphics with AI copy, or fully manual.");
        if (!ai.IsConfigured) return AiUnavailable(AiResult.NotConnected);

        var asked = new StringBuilder($"Goal: {goal}\n");
        if (request.Channels is { Length: > 0 } wanted) asked.Append($"Channels to use: {string.Join(", ", wanted)}\n");
        if (request.Budget is { } budget) asked.Append($"Budget: AUD {budget:0.##}\n");
        if (request.StartDate is { } start) asked.Append($"Starts: {start:yyyy-MM-dd}\n");
        if (request.EndDate is { } end) asked.Append($"Ends: {end:yyyy-MM-dd}\n");
        if (mode is not null) asked.Append($"Content mode: {mode}\n");
        asked.Append($"Today: {Now(clock):yyyy-MM-dd}");

        var system = StudioSystem(await BrandRules.LoadAsync(db, ct)) +
                     "Plan one marketing campaign from the goal you're given. Choose the channels that suit it (two to " +
                     "four unless told). Content mode: ai-full when AI should write and design everything, ai-text when " +
                     "the team should supply real screenshots or photos, manual for sensitive or regulated messages. " +
                     "Answer with JSON matching the schema.";
        var result = await ai.CompleteAsync(new AiRequest(AiPurposes.MarketingCampaign, system,
            [new AiMessage("user", asked.ToString())], MaxTokens: 4000, JsonSchema: CampaignDraftSchema), ct);
        if (!result.Ok) return AiUnavailable(result);

        JsonElement root;
        try
        {
            var text = result.Text;
            var (from, to) = (text.IndexOf('{'), text.LastIndexOf('}'));
            if (from < 0 || to <= from) throw new JsonException();
            using var doc = JsonDocument.Parse(text[from..(to + 1)]);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return AiUnavailable(AiResult.Failed("The AI's campaign couldn't be read. Try again."));
        }
        string? Str(string name, int max) =>
            root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && Clean(v.GetString(), max + 1) is { } c
                ? Cut(c, max) : null;
        var aiChannels = root.TryGetProperty("channels", out var ch) && ch.ValueKind == JsonValueKind.Array
            ? ch.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.ToLowerInvariant())
                .Where(StudioChannels.All.Contains).ToArray()
            : [];
        var channels = request.Channels is { Length: > 0 } given ? given : aiChannels.Length > 0 ? aiChannels : [StudioChannels.LinkedIn, StudioChannels.Email];
        var aiMode = Str("contentMode", 20) is { } m && ContentModes.All.Contains(m) ? m : ContentModes.AiFull;

        var brief = new ProgramRequest(Str("name", 200) ?? Cut(goal, 200), Str("objective", 2000) ?? goal,
            Str("offer", 500), Str("audience", 1000), request.Budget, request.StartDate, request.EndDate,
            Str("targetConversion", 500), Str("callToAction", 200), request.LandingUrl, StaffId(user), channels,
            mode ?? aiMode, Str("plan", 8000), Str("imagePrompt", 1000));
        var now = Now(clock);
        var p = new MarketingProgram
        {
            CreatedById = StaffId(user), CreatedBy = StaffName(user), CreatedUtc = now, UpdatedUtc = now, AiDrafted = true,
        };
        if (await ApplyProgramAsync(db, p, brief, ct) is { } error) return Bad(error);
        db.Set<MarketingProgram>().Add(p);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Program, $"campaign {p.Id}", AuditStatus.Success,
            $"create (AI draft, {result.Model ?? "ai"}, mode {p.ContentMode})");
        return Results.Ok(await ProgramDetailAsync(db, p, user, ct));
    }

    /// <summary>Editing a submitted, approved or rejected brief sends it back to draft (it must be approved again).</summary>
    private static async Task<IResult> UpdateProgram(Guid id, ProgramRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var p = await db.Set<MarketingProgram>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound("campaign");
        if (p.Status == ProgramStatuses.Archived) return Problem(StatusCodes.Status409Conflict, "Archived campaigns can't be changed.");
        if (request is null) return Bad("Enter the campaign brief.");
        if (await ApplyProgramAsync(db, p, request, ct) is { } error) return Bad(error);
        var old = p.Status;
        if (p.Status != ProgramStatuses.Draft) ResetProgramApproval(p);
        p.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Program, $"campaign {p.Id}", AuditStatus.Success,
            old == ProgramStatuses.Draft ? "update" : $"update ({old} -> draft, approval needed again)");
        return Results.Ok(await ProgramDetailAsync(db, p, user, ct));
    }

    private static void ResetProgramApproval(MarketingProgram p)
    {
        p.Status = ProgramStatuses.Draft;
        p.SubmittedById = null;
        p.SubmittedByName = null;
        p.SubmittedUtc = null;
        p.ApprovedById = null;
        p.ApprovedByName = null;
        p.ApprovedUtc = null;
    }

    private static async Task<IResult> ProgramTransition(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, string action, Func<MarketingProgram, DateTime, Task<string?>> apply,
        CancellationToken ct)
    {
        var p = await db.Set<MarketingProgram>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound("campaign");
        var now = Now(clock);
        if (await apply(p, now) is { } problem)
        {
            await audit.WriteStaffAsync(user, StudioAuditActions.Program, $"campaign {p.Id}", AuditStatus.Failure, action);
            return Problem(StatusCodes.Status409Conflict, problem);
        }
        p.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Program, $"campaign {p.Id}", AuditStatus.Success, action);
        return Results.Ok(await ProgramDetailAsync(db, p, user, ct));
    }

    private static Task<IResult> SubmitProgram(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct) =>
        ProgramTransition(id, user, db, audit, clock, "submit", (p, now) =>
        {
            string? problem = null;
            if (p.Status is not (ProgramStatuses.Draft or ProgramStatuses.Rejected)) problem = "Only a draft or rejected campaign can be submitted.";
            else if (string.IsNullOrWhiteSpace(p.Name)) problem = "Give the campaign a name before submitting it.";
            else if (p.ChannelList().Count == 0) problem = "Choose at least one channel before submitting.";
            else
            {
                p.Status = ProgramStatuses.Submitted;
                p.SubmittedById = StaffId(user);
                p.SubmittedByName = StaffName(user);
                p.SubmittedUtc = now;
                p.RejectedReason = null;
            }
            return Task.FromResult(problem);
        }, ct);

    private static Task<IResult> ApproveProgram(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct) =>
        ProgramTransition(id, user, db, audit, clock, "approve", (p, now) =>
        {
            if (CannotApproveProgram(p, StaffId(user), IsAdminLike(user)) is { } reason) return Task.FromResult<string?>(reason);
            p.Status = ProgramStatuses.Approved;
            p.ApprovedById = StaffId(user);
            p.ApprovedByName = StaffName(user);
            p.ApprovedUtc = now;
            return Task.FromResult<string?>(null);
        }, ct);

    private static Task<IResult> RejectProgram(Guid id, ReasonRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        ProgramTransition(id, user, db, audit, clock, "reject", (p, _) =>
        {
            if (p.Status != ProgramStatuses.Submitted) return Task.FromResult<string?>("Only a submitted campaign can be rejected.");
            p.Status = ProgramStatuses.Rejected;
            p.RejectedReason = Clean(request?.Reason, 1000);
            p.ApprovedById = null;
            p.ApprovedByName = null;
            p.ApprovedUtc = null;
            return Task.FromResult<string?>(null);
        }, ct);

    private static Task<IResult> PauseProgram(Guid id, ReasonRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        ProgramTransition(id, user, db, audit, clock, "pause", (p, now) =>
        {
            if (p.Status == ProgramStatuses.Archived) return Task.FromResult<string?>("Archived campaigns can't be paused.");
            if (p.Paused) return Task.FromResult<string?>("This campaign is already paused.");
            p.Paused = true;
            p.PausedReason = Clean(request?.Reason, 500);
            p.PausedUtc = now;
            return Task.FromResult<string?>(null);
        }, ct);

    private static Task<IResult> ResumeProgram(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct) =>
        ProgramTransition(id, user, db, audit, clock, "resume", (p, _) =>
        {
            if (p.Status == ProgramStatuses.Archived) return Task.FromResult<string?>("Archived campaigns can't be resumed.");
            if (!p.Paused) return Task.FromResult<string?>("This campaign isn't paused.");
            p.Paused = false;
            p.PausedReason = null;
            p.PausedUtc = null;
            return Task.FromResult<string?>(null);
        }, ct);

    /// <summary>Admin and Platform Owner only. Keeps everything for history; content waiting for approval is cancelled.</summary>
    private static Task<IResult> ArchiveProgram(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct) =>
        ProgramTransition(id, user, db, audit, clock, "archive", async (p, now) =>
        {
            if (p.Status == ProgramStatuses.Archived) return "This campaign is already archived.";
            p.Status = ProgramStatuses.Archived;
            p.ArchivedUtc = now;
            var pending = await db.Set<StudioItem>().Where(i => i.ProgramId == p.Id && i.Status == StudioItemStatuses.InReview).ToListAsync(ct);
            foreach (var item in pending)
            {
                item.Status = StudioItemStatuses.Cancelled;
                item.UpdatedUtc = now;
            }
            return null;
        }, ct);

    // ================= Content package =================

    internal sealed record AiCopy(string? Headline, string? Body, string? ShortBody, string? Hashtags, string? Cta,
        string? TargetKeyword, string? PageTitle, string? MetaDescription, string? Headings, string? InternalLinks);

    /// <summary>The rules every piece of marketing copy follows. The product facts come from the brand profile.</summary>
    internal const string CopyRules =
        "A Kavanii staff member reviews everything before it's used. Rules: write in the voice below. Never make " +
        "unverifiable claims or use superlatives such as best, leading, number one, #1, guaranteed, cheapest, " +
        "world-class, unbeatable or 100%. No made-up statistics, prices, testimonials, customer or practitioner names. " +
        "Never include patient information or anyone's health details. ";

    private static string StudioSystem(BrandProfile? brand) =>
        "You are an AI assistant writing marketing copy for Kavanii. " + CopyRules + "\n\n" +
        BrandRules.PromptFacts(brand ?? BrandRules.Default()) + "\n";

    private static string BriefFacts(MarketingProgram p) =>
        $"Campaign: {p.Name}\nObjective: {p.Objective ?? "not given"}\nProduct or offer: {p.Offer ?? "Kavanii"}\n" +
        $"Audience: {p.Audience ?? "practice owners and managers"}\nCall to action: {p.CallToAction ?? "not given"}\n" +
        $"Target conversion: {p.TargetConversion ?? "not given"}\nLanding page: {p.LandingUrl ?? "not given"}";

    /// <summary>AI copy for one channel. <paramref name="extraBrief"/> adds to the brief (a blog post's topic).</summary>
    internal static async Task<(AiCopy? Copy, AiResult? Failure)> WriteCopyAsync(IAiClient ai, MarketingProgram p,
        string channel, StudioSettings settings, CancellationToken ct, string? extraBrief = null,
        IReadOnlyList<LinkCandidate>? links = null)
    {
        // SEO articles: related pages on our own site to link to (also filled into the internal links list).
        var linkBrief = channel == StudioChannels.SeoArticle && links is { Count: > 0 } ? InternalLinkRules.Brief(links) : "";
        var system = StudioSystem(settings.Brand) + "Channel: " + StudioRules.ChannelGuidance(channel) +
                     " Answer with one JSON object only, with these keys: headline, body, shortBody, hashtags (array of " +
                     "strings), cta, targetKeyword, pageTitle, metaDescription, headings (array of strings), " +
                     "internalLinks (array of strings). Use null for keys that don't apply to this channel.";
        var result = await ai.CompleteAsync(new AiRequest(AiPurposes.MarketingStudio, system,
            [new AiMessage("user", BriefFacts(p) + extraBrief + linkBrief)], MaxTokens: 3000), ct);
        if (!result.Ok) return (null, result);
        var copy = ParseCopy(result.Text, p.Name);
        if (linkBrief.Length > 0) copy = copy with { InternalLinks = InternalLinkRules.Format(links!) };
        return (copy with { Body = StudioRules.WithDisclaimer(copy.Body, channel, settings) }, null);
    }

    private static AiCopy ParseCopy(string text, string fallbackHeadline)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try
            {
                using var doc = JsonDocument.Parse(text[start..(end + 1)]);
                var root = doc.RootElement;
                string? Str(string name)
                {
                    if (!root.TryGetProperty(name, out var v)) return null;
                    return v.ValueKind switch
                    {
                        JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetString()) ? null : v.GetString()!.Trim(),
                        JsonValueKind.Array => string.Join("\n", v.EnumerateArray()
                            .Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim())) is { Length: > 0 } s ? s : null,
                        _ => null,
                    };
                }
                return new AiCopy(Cut(Str("headline"), 300), Cut(Str("body"), 90000), Cut(Str("shortBody"), 1000),
                    Cut(StudioRules.TidyHashtags(Str("hashtags")), 1000), Cut(Str("cta"), 200),
                    Cut(Str("targetKeyword"), 200), Cut(Str("pageTitle"), 300), Cut(Str("metaDescription"), 1000),
                    Cut(Str("headings"), 4000), Cut(Str("internalLinks"), 4000));
            }
            catch (JsonException) { }
        }
        return new AiCopy(Cut(fallbackHeadline, 300), Cut(text.Trim(), 90000), null, null, null, null, null, null, null, null);
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    internal static void ApplyCopy(StudioItem item, AiCopy c)
    {
        item.Headline = c.Headline;
        item.Body = c.Body;
        item.ShortBody = c.ShortBody;
        item.Hashtags = c.Hashtags;
        item.Cta = c.Cta;
        item.TargetKeyword = c.TargetKeyword;
        item.PageTitle = c.PageTitle;
        item.MetaDescription = c.MetaDescription;
        item.Headings = c.Headings;
        item.InternalLinks = c.InternalLinks;
    }

    private static async Task<string?> SuggestAsync(IAiClient ai, MarketingProgram p, StudioItem item, BrandProfile? brand,
        CancellationToken ct)
    {
        var system = StudioSystem(brand) + "Channel: " + StudioRules.ChannelGuidance(item.Channel) +
                     " The staff member wrote the copy below themselves. Don't rewrite it. Give up to five short, " +
                     "specific suggestions as a plain bulleted list (starting each with '- ').";
        var result = await ai.CompleteAsync(new AiRequest(AiPurposes.MarketingStudio, system,
            [new AiMessage("user", BriefFacts(p) + $"\n\nHeadline: {item.Headline}\nText:\n{item.Body ?? item.ShortBody}")],
            MaxTokens: 800), ct);
        return result.Ok ? Cut(result.Text.Trim(), 4000) : null;
    }

    /// <summary>User copy is stored verbatim (only checked against storage limits).</summary>
    private static string? ApplyUserFields(StudioItem item, StudioItemRequest r)
    {
        string? error = null;
        string? V(string? v, int max, string label)
        {
            if (string.IsNullOrWhiteSpace(v)) return null;
            if (v.Length > max) error ??= $"The {label} is too long (over {max} characters).";
            return v;
        }
        var landing = Clean(r.LandingUrl, 501);
        if (landing is not null && (landing.Length > 500 || !StudioRules.IsWebUrl(landing)))
            return "The landing link must be a full web address starting with http:// or https://.";
        var headline = V(r.Headline, 300, "headline");
        var body = V(r.Body, 90000, "text");
        var shortBody = V(r.ShortBody, 1000, "short text");
        var hashtags = StudioRules.TidyHashtags(V(r.Hashtags, 1000, "hashtag list"));
        var cta = V(r.Cta, 200, "call to action");
        var keyword = V(r.TargetKeyword, 200, "target keyword");
        var title = V(r.PageTitle, 300, "page title");
        var meta = V(r.MetaDescription, 1000, "meta description");
        var headings = V(r.Headings, 4000, "headings list");
        var links = V(r.InternalLinks, 4000, "internal links list");
        if (error is not null) return error;
        item.Headline = headline;
        item.Body = body;
        item.ShortBody = shortBody;
        item.Hashtags = hashtags is { Length: > 1000 } ? hashtags[..1000] : hashtags;
        item.Cta = cta;
        item.LandingUrl = landing;
        item.TargetKeyword = keyword;
        item.PageTitle = title;
        item.MetaDescription = meta;
        item.Headings = headings;
        item.InternalLinks = links;
        if (r.Paid is { } paid) item.Paid = paid;
        return null;
    }

    internal static void AddStudioVersion(BackOfficeDbContext db, StudioItem item, string kind, string by, DateTime now) =>
        db.Set<StudioItemVersion>().Add(new StudioItemVersion
        {
            ItemId = item.Id, Version = item.Version, Kind = kind, Snapshot = StudioRules.SnapshotJson(item),
            CreatedBy = by, CreatedUtc = now,
        });

    private static string ImageSourceFor(string mediaSource) => mediaSource switch
    {
        MediaSources.Ai => ImageSources.Ai,
        MediaSources.Default => ImageSources.Default,
        _ => ImageSources.User,
    };

    /// <summary>
    /// One brief, one package: a draft per channel. Needs an approved, un-paused campaign. With AI copy or an AI
    /// graphic, everything is generated before anything is saved, so a failure creates nothing.
    /// </summary>
    private static async Task<IResult> CreatePackage(Guid id, PackageRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, ICampaignGate gate, IAiClient ai, IImageGenerator images, AuditLog audit,
        IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        var verdict = await gate.CheckAsync(id, null, ct);
        if (!verdict.Allowed) return ProgramCampaignGate.Refusal(verdict);
        var p = await db.Set<MarketingProgram>().FirstAsync(x => x.Id == id, ct);
        if (request is null) return Bad("Choose how you want to make the content.");
        // The campaign's content mode decides who writes and who designs; without one, the request chooses.
        var (copySource, imageSource, modeProblem) = ContentModes.Resolve(p.ContentMode, Clean(request.CopySource, 10),
            Clean(request.ImageSource, 10), request.ImageId is not null);
        if (modeProblem is not null) return Bad(modeProblem);
        if (!CopySources.All.Contains(copySource)) return Bad("Choose who writes the copy: you or AI.");
        if (!ImageSources.All.Contains(imageSource)) return Bad("Choose where the graphic comes from.");

        var userItems = (request.Items ?? []).Where(i => i is not null).ToList();
        var channels = copySource == CopySources.User && userItems.Count > 0
            ? userItems.Select(i => (i.Channel ?? "").Trim().ToLowerInvariant()).ToList()
            : (request.Channels is { Length: > 0 } chosen ? chosen.Select(c => (c ?? "").Trim().ToLowerInvariant()).ToList() : p.ChannelList().ToList());
        if (channels.Count == 0) return Bad("Choose at least one channel.");
        if (channels.Distinct().Count() != channels.Count) return Bad("Each channel can only appear once in a package.");
        foreach (var channel in channels)
        {
            var check = ProgramCampaignGate.Evaluate(p, channel);
            if (!check.Allowed) return ProgramCampaignGate.Refusal(check);
        }
        var existing = await db.Set<StudioItem>().AsNoTracking()
            .Where(i => i.ProgramId == id && i.Status != StudioItemStatuses.Cancelled && channels.Contains(i.Channel))
            .Select(i => i.Channel).ToListAsync(ct);
        if (existing.Count > 0)
            return Problem(StatusCodes.Status409Conflict,
                $"This campaign already has content for {string.Join(", ", existing.Select(StudioChannels.Label))}. Edit or regenerate it instead.");

        var settings = await StudioSettingsAsync(db, ct);
        var now = Now(clock);
        var me = StaffName(user);

        // Image first (checked before anything is generated or saved).
        Guid? imageId = null;
        var effectiveImageSource = imageSource;
        string? prompt = null;
        switch (imageSource)
        {
            case ImageSources.User:
                if (request.ImageId is not { } chosenImage) return Bad("Choose or upload the graphic.");
                var source = await db.Set<MarketingImage>().Where(i => i.Id == chosenImage).Select(i => i.Source).FirstOrDefaultAsync(ct);
                if (source is null) return Bad("That image isn't in the library.");
                imageId = chosenImage;
                effectiveImageSource = ImageSourceFor(source) == ImageSources.Ai ? ImageSources.Ai : ImageSources.User;
                break;
            case ImageSources.Ai:
                prompt = Clean(request.ImagePrompt, 1000) ?? p.ImagePrompt ?? Clean($"{p.Name}. {p.Offer}. {p.Objective}", 1000);
                if (!images.IsConfigured) return ImageGeneratorUnavailable(images);
                break;
        }

        // Copy.
        var copies = new Dictionary<string, AiCopy>();
        var userRequests = new Dictionary<string, StudioItemRequest>();
        if (copySource == CopySources.Ai)
        {
            if (!ai.IsConfigured)
                return AiUnavailable(AiResult.Failed(
                    "AI isn't set up on this server, so it can't write the copy. Choose an approach where you write the copy yourself."));
            foreach (var channel in channels)
            {
                var links = channel == StudioChannels.SeoArticle
                    ? await InternalLinkRules.PickAsync(db, WebsiteSettings.From(config), $"{p.Name} {p.Offer} {p.Objective}", null, null, ct)
                    : null;
                var (copy, failure) = await WriteCopyAsync(ai, p, channel, settings, ct, links: links);
                if (failure is not null) return AiUnavailable(failure);
                copies[channel] = copy!;
            }
        }
        else
        {
            foreach (var r in userItems) userRequests[(r.Channel ?? "").Trim().ToLowerInvariant()] = r;
            foreach (var channel in channels)
                if (!userRequests.ContainsKey(channel)) userRequests[channel] = new StudioItemRequest(channel, null, null,
                    null, null, null, null, null, null, null, null, null, null);
        }

        if (imageSource == ImageSources.Ai)
        {
            try { imageId = (await StoreGeneratedAsync(db, images, prompt!, Clean(request.ImageAltText, MediaRules.MaxAltText), me, now, ct)).Id; }
            catch (ImageGenerationException ex) { return ImageGenerationFailed(ex); }
        }
        else if (imageSource == ImageSources.Default) imageId = await DefaultImageIdAsync(db, me, now, ct);

        var created = new List<StudioItem>();
        foreach (var channel in channels)
        {
            var item = new StudioItem
            {
                ProgramId = p.Id, Channel = channel, CopySource = copySource,
                ImageSource = imageId is null ? ImageSources.None : effectiveImageSource, ImageId = imageId,
                AiSuggest = copySource == CopySources.User && request.AiSuggest, CreatedById = StaffId(user),
                CreatedBy = me, CreatedUtc = now, UpdatedUtc = now,
            };
            if (copySource == CopySources.Ai) ApplyCopy(item, copies[channel]);
            else if (ApplyUserFields(item, userRequests[channel]) is { } error) return Bad($"{StudioChannels.Label(channel)}: {error}");
            created.Add(item);
        }

        string? note = null;
        if (copySource == CopySources.User && request.AiSuggest)
        {
            if (!ai.IsConfigured) note = "AI isn't set up on this server, so there are no suggestions. Your copy is saved as you wrote it.";
            else
                foreach (var item in created.Where(i => i.Body is not null || i.ShortBody is not null))
                    item.AiSuggestion = await SuggestAsync(ai, p, item, settings.Brand, ct);
        }

        p.ImageId = imageId;
        p.UpdatedUtc = now;
        foreach (var item in created)
        {
            db.Set<StudioItem>().Add(item);
            AddStudioVersion(db, item, copySource == CopySources.Ai ? "generated" : "created", me, now);
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Studio, $"campaign {p.Id}", AuditStatus.Success,
            $"package: {created.Count} items ({string.Join(",", channels)}), mode {StudioModes.For(copySource, effectiveImageSource)}");
        var detail = await ProgramDetailAsync(db, p, user, ct);
        return Results.Ok(new { detail, note });
    }

    private static async Task<IResult> SetProgramImage(Guid id, ImageChoiceRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var p = await db.Set<MarketingProgram>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null || p.Status == ProgramStatuses.Archived) return NotFound("campaign");
        string? source = null;
        if (request?.ImageId is { } imageId)
        {
            source = await db.Set<MarketingImage>().Where(i => i.Id == imageId).Select(i => i.Source).FirstOrDefaultAsync(ct);
            if (source is null) return Bad("That image isn't in the library.");
        }
        var now = Now(clock);
        p.ImageId = request?.ImageId;
        p.UpdatedUtc = now;
        var items = await db.Set<StudioItem>()
            .Where(i => i.ProgramId == id && i.Status != StudioItemStatuses.Queued && i.Status != StudioItemStatuses.Cancelled)
            .ToListAsync(ct);
        var changed = 0;
        foreach (var item in items.Where(i => i.ImageId != p.ImageId))
        {
            item.ImageId = p.ImageId;
            item.ImageSource = source is null ? ImageSources.None : ImageSourceFor(source);
            TouchForChange(item, user, now);
            AddStudioVersion(db, item, "image", StaffName(user), now);
            changed++;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Studio, $"campaign {p.Id}", AuditStatus.Success,
            $"package image {(p.ImageId?.ToString() ?? "removed")}, {changed} items changed");
        return Results.Ok(await ProgramDetailAsync(db, p, user, ct));
    }

    private static async Task<IResult> PackageAction(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, string action, Func<MarketingProgram, List<StudioItem>, List<StudioItem>, DateTime, Task<IResult?>> apply,
        CancellationToken ct)
    {
        var p = await db.Set<MarketingProgram>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null || p.Status == ProgramStatuses.Archived) return NotFound("campaign");
        var all = await db.Set<StudioItem>().Where(i => i.ProgramId == id).ToListAsync(ct);
        var now = Now(clock);
        if (await apply(p, all, all, now) is { } refusal)
        {
            await audit.WriteStaffAsync(user, StudioAuditActions.Studio, $"campaign {p.Id}", AuditStatus.Failure, $"package {action}");
            return refusal;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Studio, $"campaign {p.Id}", AuditStatus.Success, $"package {action}");
        return Results.Ok(await ProgramDetailAsync(db, p, user, ct));
    }

    private static Task<IResult> SubmitPackage(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct) =>
        PackageAction(id, user, db, audit, clock, "submit", (_, all, _, now) =>
        {
            var ready = all.Where(i => i.Status is StudioItemStatuses.Draft or StudioItemStatuses.Rejected).ToList();
            if (ready.Count == 0) return Task.FromResult<IResult?>(Problem(StatusCodes.Status409Conflict, "There's nothing in draft to send for review."));
            foreach (var item in ready) Submit(db, item, user, now);
            return Task.FromResult<IResult?>(null);
        }, ct);

    private static async Task<IResult> ApprovePackage(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var settings = await StudioSettingsAsync(db, ct);
        return await PackageAction(id, user, db, audit, clock, "approve", async (p, all, siblings, now) =>
        {
            var pending = all.Where(i => i.Status == StudioItemStatuses.InReview).ToList();
            if (pending.Count == 0) return Problem(StatusCodes.Status409Conflict, "Nothing in this package is waiting for approval.");
            var facts = await ImageFactsAsync(db, pending.Select(i => i.ImageId), ct);
            var blocked = new List<object>();
            foreach (var item in pending)
            {
                var reason = CannotApproveItem(item, StaffId(user), IsAdminLike(user));
                var errors = StudioRules.Check(item, p, settings, Facts(facts, item), siblings).Where(c => c.Level == StudioCheck.Error).ToList();
                if (reason is not null || errors.Count > 0)
                    blocked.Add(new { item.Id, item.Channel, reason, errors });
            }
            if (blocked.Count > 0)
                return Results.Problem(title: "Nothing was approved: some content still has problems or needs someone else to approve it.",
                    statusCode: StatusCodes.Status409Conflict,
                    extensions: new Dictionary<string, object?> { ["code"] = "checks_failed", ["blocked"] = blocked });
            foreach (var item in pending) Approve(db, item, user, now);
            return null;
        }, ct);
    }

    private static Task<IResult> RejectPackage(Guid id, ReasonRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        PackageAction(id, user, db, audit, clock, "reject", (_, all, _, now) =>
        {
            var pending = all.Where(i => i.Status is StudioItemStatuses.InReview or StudioItemStatuses.Approved).ToList();
            if (pending.Count == 0) return Task.FromResult<IResult?>(Problem(StatusCodes.Status409Conflict, "Nothing in this package is waiting for approval."));
            foreach (var item in pending) Reject(item, Clean(request?.Reason, 1000), now);
            return Task.FromResult<IResult?>(null);
        }, ct);

    // ================= Content items =================

    private static async Task<Dictionary<Guid, StudioImageFacts>> ImageFactsAsync(BackOfficeDbContext db,
        IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.OfType<Guid>().Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.Set<MarketingImage>().AsNoTracking().Where(i => list.Contains(i.Id))
            .Select(i => new StudioImageFacts(i.Id, i.AltText)).ToDictionaryAsync(i => i.Id, ct);
    }

    private static StudioImageFacts? Facts(Dictionary<Guid, StudioImageFacts> facts, StudioItem item) =>
        item.ImageId is { } id ? facts.GetValueOrDefault(id) : null;

    private static async Task<List<StudioItemSummaryDto>> StudioSummariesAsync(BackOfficeDbContext db,
        IQueryable<StudioItem> query, CancellationToken ct)
    {
        var items = await query.AsNoTracking().OrderByDescending(i => i.UpdatedUtc).Take(300).ToListAsync(ct);
        if (items.Count == 0) return [];
        var programIds = items.Select(i => i.ProgramId).Distinct().ToList();
        var programs = await db.Set<MarketingProgram>().AsNoTracking().Where(p => programIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var siblings = (await db.Set<StudioItem>().AsNoTracking().Where(i => programIds.Contains(i.ProgramId)).ToListAsync(ct))
            .GroupBy(i => i.ProgramId).ToDictionary(g => g.Key, g => g.ToList());
        var facts = await ImageFactsAsync(db, items.Select(i => i.ImageId), ct);
        var settings = await StudioSettingsAsync(db, ct);
        return items.Select(i =>
        {
            var p = programs[i.ProgramId];
            var checks = StudioRules.Check(i, p, settings, Facts(facts, i), siblings[i.ProgramId]);
            var text = StudioRules.PrimaryText(i);
            var image = Facts(facts, i);
            return new StudioItemSummaryDto(i.Id, i.ProgramId, p.Name, i.Channel, StudioModes.For(i.CopySource, i.ImageSource),
                i.CopySource, i.ImageSource, i.Headline, text is null ? null : text.Length > 160 ? text[..160] + "…" : text,
                i.Status, i.Version, i.ImageId, i.ImageId is { } img ? MediaUrl(img) : null, image?.AltText,
                checks.Count(c => c.Level == StudioCheck.Error), checks.Count(c => c.Level == StudioCheck.Warning),
                i.ScheduledUtc, i.QueuedUtc, i.UpdatedUtc);
        }).ToList();
    }

    private static async Task<IResult> StudioItems(Guid? programId, string? status, string? channel,
        BackOfficeDbContext db, CancellationToken ct)
    {
        var q = db.Set<StudioItem>().AsQueryable();
        if (programId is { } pid) q = q.Where(i => i.ProgramId == pid);
        if (Clean(status, 20) is { } s) q = q.Where(i => i.Status == s);
        else q = q.Where(i => i.Status != StudioItemStatuses.Cancelled);
        if (Clean(channel, 20) is { } c) q = q.Where(i => i.Channel == c);
        return Results.Ok(new { items = await StudioSummariesAsync(db, q, ct) });
    }

    internal static string? CannotApproveItem(StudioItem item, Guid approverId, bool adminLike)
    {
        if (item.Status != StudioItemStatuses.InReview) return "Only content in review can be approved.";
        if (item.SubmittedById == approverId && !adminLike)
            return "Someone other than the person who sent it for review (or last changed it) must approve it.";
        return null;
    }

    private static async Task<object> StudioItemDetailAsync(BackOfficeDbContext db, StudioItem item, ClaimsPrincipal user,
        CancellationToken ct)
    {
        var p = await db.Set<MarketingProgram>().AsNoTracking().FirstAsync(x => x.Id == item.ProgramId, ct);
        var siblings = await db.Set<StudioItem>().AsNoTracking().Where(i => i.ProgramId == p.Id).ToListAsync(ct);
        var facts = await ImageFactsAsync(db, [item.ImageId], ct);
        var settings = await StudioSettingsAsync(db, ct);
        var checks = StudioRules.Check(item, p, settings, Facts(facts, item), siblings);
        var versions = await db.Set<StudioItemVersion>().AsNoTracking().Where(v => v.ItemId == item.Id)
            .OrderByDescending(v => v.CreatedUtc).ThenByDescending(v => v.Version).Take(50).ToListAsync(ct);
        var blocked = CannotApproveItem(item, StaffId(user), IsAdminLike(user));
        var image = Facts(facts, item);
        var gate = ProgramCampaignGate.Evaluate(p, item.Channel);
        return new
        {
            item = new
            {
                item.Id, item.ProgramId, item.Channel, Mode = StudioModes.For(item.CopySource, item.ImageSource),
                item.CopySource, item.ImageSource, item.AiSuggest, item.AiSuggestion, item.Headline, item.Body,
                item.ShortBody, item.Hashtags, item.Cta, item.LandingUrl, item.Paid, item.TargetKeyword, item.PageTitle,
                item.MetaDescription, item.Headings, item.InternalLinks, item.ImageId,
                ImageUrl = item.ImageId is { } img ? MediaUrl(img) : null, ImageAlt = image?.AltText, item.Status,
                item.Version, item.SubmittedByName, item.SubmittedUtc, item.ApprovedByName, item.ApprovedUtc,
                item.RejectedReason, item.ScheduledUtc, item.QueuedUtc, item.QueuedBy, item.CreatedBy, item.CreatedUtc,
                item.UpdatedUtc, item.PublishedUrl, item.PublishedChangeUrl, item.PublishedUtc, item.PublishError,
                PublishesToWebsite = WebsitePublishing.IsWebsiteChannel(item.Channel),
            },
            campaign = new
            {
                p.Id, p.Name, p.Status, p.Paused, DisplayStatus = DisplayStatus(p), p.LandingUrl, p.CallToAction,
                Channels = p.ChannelList(),
            },
            checks,
            hasErrors = StudioRules.HasErrors(checks),
            trackedLink = StudioRules.TrackedLink(item, p),
            utm = new
            {
                source = item.Channel, medium = StudioRules.UtmMedium(item), campaign = StudioRules.CampaignSlug(p),
                content = StudioRules.UtmContent(item),
            },
            serp = StudioRules.Serp(item, p),
            limits = StudioRules.Limits(item.Channel),
            versions = versions.Select(v => new
            {
                v.Version, v.Kind, v.CreatedBy, v.CreatedUtc,
                Snapshot = JsonSerializer.Deserialize<StudioSnapshot>(v.Snapshot, JsonSerializerOptions.Web),
            }),
            canApprove = CanManageArea(user, "content") && blocked is null && !StudioRules.HasErrors(checks),
            approveBlockedReason = item.Status == StudioItemStatuses.InReview
                ? blocked ?? (StudioRules.HasErrors(checks) ? "Fix the errors in the checks first." : null)
                : null,
            canQueue = item.Status == StudioItemStatuses.Approved && gate.Allowed,
            queueBlockedReason = item.Status == StudioItemStatuses.Approved && !gate.Allowed ? gate.Reason : null,
        };
    }

    /// <summary>The structured data (JSON-LD) a website article or page would publish with, and any problems with it. Read-only.</summary>
    private static async Task<IResult> StudioItemSchema(Guid id, BackOfficeDbContext db, IConfiguration config,
        TimeProvider clock, CancellationToken ct)
    {
        var item = await db.Set<StudioItem>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return NotFound("content");
        if (!WebsitePublishing.IsWebsiteChannel(item.Channel)) return Results.Ok(new { applies = false });
        var program = await db.Set<MarketingProgram>().AsNoTracking().FirstAsync(p => p.Id == item.ProgramId, ct);
        var doc = await WebsitePublishing.StudioDocumentAsync(db, item, program, clock.GetUtcNow().UtcDateTime, ct);
        var result = WebsiteSchema.Generate(doc, WebsiteSettings.From(config));
        return Results.Ok(new
        {
            applies = true, enabled = result.Enabled, valid = result.Enabled && result.Problems.Count == 0,
            problems = result.Problems,
            json = result.Json is null ? null : System.Text.Json.JsonSerializer.Serialize(
                System.Text.Json.Nodes.JsonNode.Parse(result.Json), new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
        });
    }

    private static async Task<IResult> StudioItemDetail(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, CancellationToken ct)
    {
        var item = await db.Set<StudioItem>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        return item is null ? NotFound("content") : Results.Ok(await StudioItemDetailAsync(db, item, user, ct));
    }

    /// <summary>
    /// Any change to approved content sends it back to review (and the person who changed it can't approve it);
    /// rejected content goes back to draft.
    /// </summary>
    private static void TouchForChange(StudioItem item, ClaimsPrincipal user, DateTime now)
    {
        item.Version++;
        item.UpdatedUtc = now;
        if (item.Status is StudioItemStatuses.Approved or StudioItemStatuses.InReview)
        {
            item.Status = StudioItemStatuses.InReview;
            item.SubmittedById = StaffId(user);
            item.SubmittedByName = StaffName(user);
            item.SubmittedUtc = now;
            item.ApprovedById = null;
            item.ApprovedByName = null;
            item.ApprovedUtc = null;
        }
        else if (item.Status == StudioItemStatuses.Rejected) item.Status = StudioItemStatuses.Draft;
    }

    private static void Submit(BackOfficeDbContext db, StudioItem item, ClaimsPrincipal user, DateTime now)
    {
        item.Status = StudioItemStatuses.InReview;
        item.SubmittedById = StaffId(user);
        item.SubmittedByName = StaffName(user);
        item.SubmittedUtc = now;
        item.RejectedReason = null;
        item.UpdatedUtc = now;
        AddStudioVersion(db, item, "submitted", StaffName(user), now);
    }

    private static void Approve(BackOfficeDbContext db, StudioItem item, ClaimsPrincipal user, DateTime now)
    {
        item.Status = StudioItemStatuses.Approved;
        item.ApprovedById = StaffId(user);
        item.ApprovedByName = StaffName(user);
        item.ApprovedUtc = now;
        item.UpdatedUtc = now;
        AddStudioVersion(db, item, "approved", StaffName(user), now);
    }

    private static void Reject(StudioItem item, string? reason, DateTime now)
    {
        item.Status = StudioItemStatuses.Rejected;
        item.RejectedReason = reason;
        item.ApprovedById = null;
        item.ApprovedByName = null;
        item.ApprovedUtc = null;
        item.UpdatedUtc = now;
    }

    /// <summary>Loads an item that can still change (not queued or cancelled, campaign not archived).</summary>
    private static async Task<(StudioItem? Item, MarketingProgram? Program, IResult? Problem)> EditableItemAsync(
        BackOfficeDbContext db, Guid id, CancellationToken ct)
    {
        var item = await db.Set<StudioItem>().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return (null, null, NotFound("content"));
        var p = await db.Set<MarketingProgram>().FirstAsync(x => x.Id == item.ProgramId, ct);
        if (p.Status == ProgramStatuses.Archived)
            return (null, null, Problem(StatusCodes.Status409Conflict, "This campaign is archived, so its content can't change."));
        if (item.Status == StudioItemStatuses.Queued)
            return (null, null, Problem(StatusCodes.Status409Conflict, "This content is already queued, so it can't change."));
        if (item.Status == StudioItemStatuses.Cancelled)
            return (null, null, Problem(StatusCodes.Status409Conflict, "This content was cancelled."));
        return (item, p, null);
    }

    private static async Task<IResult> UpdateStudioItem(Guid id, StudioItemRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var (item, _, problem) = await EditableItemAsync(db, id, ct);
        if (problem is not null) return problem;
        if (request is null) return Bad("Enter the content.");
        var before = StudioRules.SnapshotJson(item!);
        if (ApplyUserFields(item!, request) is { } error) return Bad(error);
        if (StudioRules.SnapshotJson(item!) == before) return Results.Ok(await StudioItemDetailAsync(db, item!, user, ct));
        var wasApproved = item!.Status == StudioItemStatuses.Approved;
        var now = Now(clock);
        TouchForChange(item, user, now);
        AddStudioVersion(db, item, "edited", StaffName(user), now);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Studio, $"content {item.Id}", AuditStatus.Success,
            $"edit v{item.Version}{(wasApproved ? ", back to review" : "")}");
        return Results.Ok(await StudioItemDetailAsync(db, item, user, ct));
    }

    private static async Task<IResult> SetStudioItemImage(Guid id, ImageChoiceRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var (item, _, problem) = await EditableItemAsync(db, id, ct);
        if (problem is not null) return problem;
        string? source = null;
        if (request?.ImageId is { } imageId)
        {
            source = await db.Set<MarketingImage>().Where(i => i.Id == imageId).Select(i => i.Source).FirstOrDefaultAsync(ct);
            if (source is null) return Bad("That image isn't in the library.");
        }
        if (item!.ImageId == request?.ImageId) return Results.Ok(await StudioItemDetailAsync(db, item, user, ct));
        var now = Now(clock);
        item.ImageId = request?.ImageId;
        item.ImageSource = source is null ? ImageSources.None : ImageSourceFor(source);
        TouchForChange(item, user, now);
        AddStudioVersion(db, item, "image", StaffName(user), now);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Studio, $"content {item.Id}", AuditStatus.Success,
            $"image {(item.ImageId?.ToString() ?? "removed")}");
        return Results.Ok(await StudioItemDetailAsync(db, item, user, ct));
    }

    /// <summary>A new AI version keeping the image, landing link and tracking. Refused for copy people wrote themselves.</summary>
    private static async Task<IResult> RegenerateStudioItem(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        ICampaignGate gate, IAiClient ai, IConfiguration config, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var (item, p, problem) = await EditableItemAsync(db, id, ct);
        if (problem is not null) return problem;
        if (item!.CopySource == CopySources.User)
            return Problem(StatusCodes.Status409Conflict, "You wrote this copy yourself, so AI won't replace it. Ask for suggestions instead.");
        var verdict = await gate.CheckAsync(p!.Id, item.Channel, ct);
        if (!verdict.Allowed) return ProgramCampaignGate.Refusal(verdict);
        if (!ai.IsConfigured) return AiUnavailable(AiResult.Failed("AI isn't set up on this server, so it can't write a new version. You can edit the copy yourself."));
        // A scheduled blog post is written again from its topic, at most a few times (the blog schedule's cost limit).
        var blogBrief = await BlogRules.BriefForItemAsync(db, item.Id, ct);
        if (blogBrief is not null &&
            await db.Set<StudioItemVersion>().CountAsync(v => v.ItemId == item.Id && v.Kind == "regenerated", ct) >= BlogRules.MaxRewrites)
            return Problem(StatusCodes.Status409Conflict,
                $"This blog post has been written again {BlogRules.MaxRewrites} times already. Edit it yourself, or reject it.");
        var settings = await StudioSettingsAsync(db, ct);
        var links = item.Channel == StudioChannels.SeoArticle
            ? await InternalLinkRules.PickAsync(db, WebsiteSettings.From(config),
                $"{item.TargetKeyword} {item.Headline} {BlogTopicLine(blogBrief)}", item.TargetKeyword, item.PublishedUrl, ct)
            : null;
        var (copy, failure) = await WriteCopyAsync(ai, p, item.Channel, settings, ct, blogBrief, links);
        if (failure is not null) return AiUnavailable(failure);
        ApplyCopy(item, copy!);
        var now = Now(clock);
        TouchForChange(item, user, now);
        AddStudioVersion(db, item, "regenerated", StaffName(user), now);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Studio, $"content {item.Id}", AuditStatus.Success, $"regenerate v{item.Version}");
        return Results.Ok(await StudioItemDetailAsync(db, item, user, ct));
    }

    private static string? BlogTopicLine(string? brief) =>
        (brief ?? "").Split((char)10).FirstOrDefault(l => l.StartsWith("Topic: "));

    /// <summary>AI suggestions for copy people wrote themselves. The copy itself never changes.</summary>
    private static async Task<IResult> SuggestStudioItem(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        ICampaignGate gate, IAiClient ai, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var (item, p, problem) = await EditableItemAsync(db, id, ct);
        if (problem is not null) return problem;
        var verdict = await gate.CheckAsync(p!.Id, item!.Channel, ct);
        if (!verdict.Allowed) return ProgramCampaignGate.Refusal(verdict);
        if (!ai.IsConfigured) return AiUnavailable(AiResult.Failed("AI isn't set up on this server, so there are no suggestions."));
        var suggestion = await SuggestAsync(ai, p, item, await BrandRules.LoadAsync(db, ct), ct);
        if (suggestion is null) return AiUnavailable(AiResult.Failed("The AI service didn't answer. Try again later."));
        item.AiSuggest = true;
        item.AiSuggestion = suggestion;
        item.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Studio, $"content {item.Id}", AuditStatus.Success, "ai suggestions");
        return Results.Ok(await StudioItemDetailAsync(db, item, user, ct));
    }

    private static async Task<IResult> ItemTransition(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, string action,
        Func<StudioItem, MarketingProgram, DateTime, Task<IResult?>> apply, CancellationToken ct)
    {
        var (item, p, problem) = await EditableItemAsync(db, id, ct);
        if (problem is not null) return problem;
        var now = Now(clock);
        if (await apply(item!, p!, now) is { } refusal)
        {
            await audit.WriteStaffAsync(user, StudioAuditActions.Studio, $"content {item!.Id}", AuditStatus.Failure, action);
            return refusal;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Studio, $"content {item!.Id}", AuditStatus.Success, action);
        return Results.Ok(await StudioItemDetailAsync(db, item, user, ct));
    }

    private static Task<IResult> SubmitStudioItem(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct) =>
        ItemTransition(id, user, db, audit, clock, "submit", (item, _, now) =>
        {
            if (item.Status is not (StudioItemStatuses.Draft or StudioItemStatuses.Rejected))
                return Task.FromResult<IResult?>(Problem(StatusCodes.Status409Conflict, "Only draft or rejected content can be sent for review."));
            Submit(db, item, user, now);
            return Task.FromResult<IResult?>(null);
        }, ct);

    private static Task<IResult> ApproveStudioItem(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, WebsiteSettings website, WebsitePublisher publisher, CancellationToken ct) =>
        ItemTransition(id, user, db, audit, clock, "approve", async (item, p, now) =>
        {
            if (CannotApproveItem(item, StaffId(user), IsAdminLike(user)) is { } reason)
                return Problem(StatusCodes.Status409Conflict, reason);
            var settings = await StudioSettingsAsync(db, ct);
            var siblings = await db.Set<StudioItem>().AsNoTracking().Where(i => i.ProgramId == p.Id).ToListAsync(ct);
            var facts = await ImageFactsAsync(db, [item.ImageId], ct);
            var checks = StudioRules.Check(item, p, settings, Facts(facts, item), siblings);
            if (StudioRules.HasErrors(checks))
                return Results.Problem(title: "Fix these before approving: " +
                                              string.Join(" ", checks.Where(c => c.Level == StudioCheck.Error).Select(c => c.Message)),
                    statusCode: StatusCodes.Status409Conflict,
                    extensions: new Dictionary<string, object?> { ["code"] = "checks_failed", ["checks"] = checks });
            Approve(db, item, user, now);
            // Auto-publish (Website:AutoPublish): approved blog posts and landing pages go to the website, now or at their
            // scheduled time (the 15-minute loop). A failure is kept on the item; the approval still stands.
            if (website.AutoPublish && website.Configured && WebsitePublishing.IsWebsiteChannel(item.Channel) &&
                ProgramCampaignGate.Evaluate(p, item.Channel).Allowed &&
                await Automation.ModeAsync(db, AutomationActivities.WebsitePublishing, ct) != AutomationModes.Advisory)
            {
                item.Status = StudioItemStatuses.Queued;
                item.QueuedUtc = now;
                item.QueuedBy = WebsitePublishing.AutoPublisher;
                if (item.ScheduledUtc is null || item.ScheduledUtc <= now)
                {
                    try
                    {
                        var result = await WebsitePublishing.PublishStudioItemAsync(db, publisher, website, item, p, now, ct);
                        await audit.WriteStaffAsync(user, StudioAuditActions.Queue, $"content {item.Id}", AuditStatus.Success,
                            $"auto-published to website: {result.ChangeUrl}");
                    }
                    catch (WebsitePublishException ex)
                    {
                        await audit.WriteStaffAsync(user, StudioAuditActions.Queue, $"content {item.Id}", AuditStatus.Failure,
                            "auto-publish failed: " + ex.Message);
                    }
                }
            }
            return null;
        }, ct);

    private static Task<IResult> RejectStudioItem(Guid id, ReasonRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        ItemTransition(id, user, db, audit, clock, "reject", (item, _, now) =>
        {
            if (item.Status is not (StudioItemStatuses.InReview or StudioItemStatuses.Approved))
                return Task.FromResult<IResult?>(Problem(StatusCodes.Status409Conflict, "Only content in review or approved can be rejected."));
            Reject(item, Clean(request?.Reason, 1000), now);
            return Task.FromResult<IResult?>(null);
        }, ct);

    /// <summary>Sets (or clears) when it should go out. Times in the past are refused.</summary>
    private static Task<IResult> ScheduleStudioItem(Guid id, ScheduleRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        ItemTransition(id, user, db, audit, clock, "schedule", async (item, p, now) =>
        {
            var verdict = await gate.CheckAsync(p.Id, item.Channel, ct);
            if (!verdict.Allowed) return ProgramCampaignGate.Refusal(verdict);
            if (request?.ScheduledUtc is { } when)
            {
                var utc = when.Kind == DateTimeKind.Local ? when.ToUniversalTime() : DateTime.SpecifyKind(when, DateTimeKind.Utc);
                if (utc <= now) return Bad("Choose a time in the future.");
                item.ScheduledUtc = utc;
            }
            else item.ScheduledUtc = null;
            item.UpdatedUtc = now;
            return null;
        }, ct);

    /// <summary>
    /// Simulated: records an outbound event in the audit log (schedule, mode, image, tracked link). Nothing is posted or
    /// sent anywhere. Approved content only, under an approved, un-paused campaign that includes the channel.
    /// </summary>
    private static async Task<IResult> QueueStudioItem(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        ICampaignGate gate, AuditLog audit, TimeProvider clock, WebsiteSettings website, WebsitePublisher publisher,
        SocialSettings social, SocialPublisher socialPublisher, CancellationToken ct)
    {
        var (item, p, problem) = await EditableItemAsync(db, id, ct);
        if (problem is not null) return problem;
        if (item!.Status != StudioItemStatuses.Approved)
            return Problem(StatusCodes.Status409Conflict, "Only approved content can be queued.");
        var verdict = await gate.CheckAsync(p!.Id, item.Channel, ct);
        if (!verdict.Allowed)
        {
            await audit.WriteStaffAsync(user, StudioAuditActions.Queue, $"content {item.Id}", AuditStatus.Failure, verdict.Reason);
            return ProgramCampaignGate.Refusal(verdict);
        }
        var now = Now(clock);
        if (item.ScheduledUtc is { } when && when <= now)
            return Problem(StatusCodes.Status409Conflict, "The scheduled time has passed. Choose a new time or clear it.");
        var settings = await StudioSettingsAsync(db, ct);
        var siblings = await db.Set<StudioItem>().AsNoTracking().Where(i => i.ProgramId == p.Id).ToListAsync(ct);
        var facts = await ImageFactsAsync(db, [item.ImageId], ct);
        if (StudioRules.HasErrors(StudioRules.Check(item, p, settings, Facts(facts, item), siblings)))
            return Problem(StatusCodes.Status409Conflict, "This content has errors in its checks (the rules may have changed). Fix them first.");
        var link = StudioRules.TrackedLink(item, p);
        item.Status = StudioItemStatuses.Queued;
        item.QueuedUtc = now;
        item.QueuedBy = StaffName(user);
        item.UpdatedUtc = now;

        // Blog posts and landing pages really go to the website when it's connected (now, or at the scheduled time).
        if (WebsitePublishing.IsWebsiteChannel(item.Channel) && website.Configured)
        {
            string message;
            if (item.ScheduledUtc is { } at)
                message = $"Queued. It goes to the website at {at:yyyy-MM-dd HH:mm} UTC.";
            else
            {
                try
                {
                    var result = await WebsitePublishing.PublishStudioItemAsync(db, publisher, website, item, p, now, ct);
                    message = result.PullRequest
                        ? $"Sent to the website as a pull request. It goes live when it's merged: {result.ChangeUrl}"
                        : $"Published to the website{(result.Url is null ? "" : $" at {result.Url}")}. It's live after the site's next deploy.";
                }
                catch (WebsitePublishException ex)
                {
                    message = "Queued, but publishing failed: " + ex.Message + " Fix it, then press Publish again.";
                }
            }
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, StudioAuditActions.Queue, $"content {item.Id}",
                item.PublishError is null ? AuditStatus.Success : AuditStatus.Failure,
                item.PublishedChangeUrl is { } change ? $"published to website: {change}" : item.PublishError ?? "queued for website");
            return Results.Ok(new { detail = await StudioItemDetailAsync(db, item, user, ct), message });
        }
        // LinkedIn, Facebook and Instagram really post when connected (now, or at the scheduled time).
        if (SocialPublishing.IsSocialChannel(item.Channel) && social.Configured(item.Channel))
        {
            var socialMessage = await QueueSocialAsync(db, socialPublisher, social, item, p, now, ct);
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, StudioAuditActions.Queue, $"content {item.Id}",
                item.PublishError is null ? AuditStatus.Success : AuditStatus.Failure,
                item.PublishedUtc is not null ? $"posted to {item.Channel}: {item.PublishedUrl}" : item.PublishError ?? $"queued for {item.Channel}");
            return Results.Ok(new { detail = await StudioItemDetailAsync(db, item, user, ct), message = socialMessage });
        }
        if (SocialPublishing.IsSocialChannel(item.Channel)) item.PublishError = SocialPublishing.NotConnectedNote(item.Channel);
        // Not connected: simulated as before, and marked so it isn't published by surprise once the site is connected.
        if (WebsitePublishing.IsWebsiteChannel(item.Channel))
            item.PublishError = "Not sent: the website wasn't connected when this was queued. Connect it in Admin → Settings, then press Publish again.";
        await db.SaveChangesAsync(ct);
        var detail = new StringBuilder("simulated outbound, nothing sent; ")
            .Append($"channel {item.Channel}; ")
            .Append($"schedule {(item.ScheduledUtc is { } s ? s.ToString("yyyy-MM-dd HH:mm 'UTC'") : "as soon as possible")}; ")
            .Append($"mode {StudioModes.For(item.CopySource, item.ImageSource)}; ")
            .Append($"image {item.ImageSource}{(item.ImageId is { } img ? " " + img : "")}; ")
            .Append($"link {link ?? "none"}");
        await audit.WriteStaffAsync(user, StudioAuditActions.Queue, $"content {item.Id}", AuditStatus.Success, detail.ToString());
        return Results.Ok(new
        {
            detail = await StudioItemDetailAsync(db, item, user, ct),
            message = "Queued. This is a simulation: the outbound event was recorded in the audit log and nothing was posted or sent.",
        });
    }

    /// <summary>Retries a queued blog post or landing page that failed to publish (or re-sends one after a site change).</summary>
    private static async Task<IResult> PublishStudioItemAgain(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        ICampaignGate gate, AuditLog audit, TimeProvider clock, WebsiteSettings website, WebsitePublisher publisher,
        SocialSettings social, SocialPublisher socialPublisher, CancellationToken ct)
    {
        var item = await db.Set<StudioItem>().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return NotFound("content");
        if (item.Status == StudioItemStatuses.Queued && SocialPublishing.IsSocialChannel(item.Channel))
            return await PublishSocialAgain(item, user, db, gate, audit, clock, socialPublisher, social, ct);
        if (item.Status != StudioItemStatuses.Queued || !WebsitePublishing.IsWebsiteChannel(item.Channel))
            return Problem(StatusCodes.Status409Conflict, "Only queued blog posts and landing pages can be published to the website.");
        if (!website.Configured)
            return Problem(StatusCodes.Status503ServiceUnavailable, "The website isn't connected. Add " + string.Join(" and ", website.Missing()) + " in Admin → Settings.");
        var verdict = await gate.CheckAsync(item.ProgramId, item.Channel, ct);
        if (!verdict.Allowed) return ProgramCampaignGate.Refusal(verdict);
        var p = await db.Set<MarketingProgram>().AsNoTracking().FirstAsync(x => x.Id == item.ProgramId, ct);
        var now = Now(clock);
        string message;
        try
        {
            var result = await WebsitePublishing.PublishStudioItemAsync(db, publisher, website, item, p, now, ct);
            message = result.PullRequest ? $"Pull request opened: {result.ChangeUrl}" : "Published to the website.";
        }
        catch (WebsitePublishException ex)
        {
            message = "Publishing failed: " + ex.Message;
        }
        item.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Queue, $"content {item.Id}",
            item.PublishError is null ? AuditStatus.Success : AuditStatus.Failure, "publish again: " + (item.PublishError ?? item.PublishedChangeUrl));
        return Results.Ok(new { detail = await StudioItemDetailAsync(db, item, user, ct), message });
    }

    /// <summary>Runs the checks on unsaved content (the studio's live preview). Saves nothing.</summary>
    private static async Task<IResult> CheckStudioDraft(StudioCheckRequest? request, BackOfficeDbContext db, CancellationToken ct)
    {
        if (request?.Item is null) return Bad("Send the content to check.");
        var p = await db.Set<MarketingProgram>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.ProgramId, ct);
        if (p is null) return NotFound("campaign");
        var channel = (request.Item.Channel ?? "").Trim().ToLowerInvariant();
        if (!StudioChannels.All.Contains(channel)) return Bad("Choose a channel.");
        var item = new StudioItem { Id = request.ItemId ?? Guid.NewGuid(), ProgramId = p.Id, Channel = channel, ImageId = request.ImageId };
        if (ApplyUserFields(item, request.Item) is { } error) return Bad(error);
        var siblings = await db.Set<StudioItem>().AsNoTracking().Where(i => i.ProgramId == p.Id).ToListAsync(ct);
        var facts = await ImageFactsAsync(db, [request.ImageId], ct);
        var settings = await StudioSettingsAsync(db, ct);
        var checks = StudioRules.Check(item, p, settings, Facts(facts, item), siblings);
        return Results.Ok(new
        {
            checks, hasErrors = StudioRules.HasErrors(checks), trackedLink = StudioRules.TrackedLink(item, p),
            serp = StudioRules.Serp(item, p), limits = StudioRules.Limits(channel),
        });
    }

    // ================= Governance settings =================

    private static async Task<IResult> GetStudioSettings(BackOfficeDbContext db, IImageGenerator images, IAiClient ai,
        CancellationToken ct)
    {
        var s = await StudioSettingsAsync(db, ct);
        return Results.Ok(new
        {
            s.Disclaimer, s.ForbiddenTerms, s.MaxHashtags, s.DefaultImageId, s.UpdatedBy, s.UpdatedUtc,
            claimWords = new[] { "best", "leading", "guaranteed", "#1", "number one", "cheapest", "world-class", "unbeatable", "100%", "most trusted", "market leader" },
            limits = StudioChannels.All.ToDictionary(c => c, StudioRules.Limits),
            aiConfigured = ai.IsConfigured,
            imageGenerator = new { configured = images.IsConfigured, sample = images is SampleImageGenerator, message = images.Message, images.MissingSettings },
        });
    }

    private static async Task<IResult> UpdateStudioSettings(StudioSettingsRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IImageGenerator images, IAiClient ai, AuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        if (request is null) return Bad("Enter the settings.");
        var disclaimer = Clean(request.Disclaimer, 501);
        if (disclaimer is { Length: > 500 }) return Bad("Keep the disclaimer to 500 characters.");
        var forbidden = Clean(request.ForbiddenTerms, 4001);
        if (forbidden is { Length: > 4000 }) return Bad("Keep the forbidden terms list to 4000 characters.");
        var max = request.MaxHashtags ?? 5;
        if (max is < 0 or > StudioRules.InstagramHashtagMax) return Bad($"The hashtag limit must be between 0 and {StudioRules.InstagramHashtagMax}.");
        var s = await StudioSettingsAsync(db, ct, track: true);
        s.Disclaimer = disclaimer;
        s.ForbiddenTerms = forbidden is null ? null : string.Join("\n", forbidden.Split(['\n', '\r'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase));
        s.MaxHashtags = max;
        s.UpdatedBy = StaffName(user);
        s.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Settings, null, AuditStatus.Success,
            $"governance updated: disclaimer {(disclaimer is null ? "off" : "on")}, {s.ForbiddenList().Count} forbidden terms, max hashtags {max}");
        return await GetStudioSettings(db, images, ai, ct);
    }
}
