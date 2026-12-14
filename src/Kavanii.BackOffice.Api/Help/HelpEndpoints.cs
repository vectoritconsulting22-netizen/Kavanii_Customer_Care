using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Knowledge;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Help;

public sealed record HelpScreenDto(string Route, string Label, string Area, string Purpose, bool CanOpen, string[] Needs,
    string[] Guides);

public sealed record HelpGuideDto(string Key, string Title, string Area, string Screen, bool CanOpen, bool CanDo,
    string[] Needs, bool Starter, string Summary, string[] Steps, string[] Tips, HelpFaq[] Faqs, string[] Questions,
    string[] Keywords, string[] Related);

public sealed record HelpCatalogueDto(bool AskAvailable, string? AskOffReason, bool SeesGaps, bool SeesKnowledge,
    IReadOnlyList<HelpScreenDto> Screens, IReadOnlyList<HelpGuideDto> Guides, IReadOnlyList<HelpTerm> Terms);

public sealed record HelpAskRequest(string? Question, string? Route);

public sealed record HelpLinkDto(string Label, string Href);

public sealed record HelpAskResponse(Guid? Id, string Outcome, string? Answer, string[] Steps, string? Note,
    IReadOnlyList<string> Sources, IReadOnlyList<HelpLinkDto> Links, IReadOnlyList<HelpLinkDto> Elsewhere, string? Error);

public sealed record HelpFeedbackRequest(bool Helpful, string? Note);

public sealed record HelpGapDto(Guid Id, DateTime CreatedUtc, string? Screen, string? ScreenLabel, string Question,
    string Outcome, int? Rating, string? FeedbackNote, string? Answer);

public sealed record HelpGapGroupDto(string? Screen, string Label, int Count, IReadOnlyList<HelpGapDto> Items);

public sealed record HelpGapsDto(int Asked, int Answered, int NotCovered, int Helpful, int NotHelpful,
    IReadOnlyList<HelpGapGroupDto> Groups);

/// <summary>Back Office Help: the guide to using the Back Office, with search and AI answers from it (D1–D7).</summary>
public static class HelpEndpoints
{
    public static IServiceCollection AddBackOfficeHelp(this IServiceCollection services) =>
        services.AddSingleton(_ => HelpCatalogue.LoadEmbedded());

    public static void MapHelpEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/help").WithTags("Help").RequireAuthorization(Policies.Staff);
        group.MapGet("/catalogue", Catalogue);
        group.MapPost("/ask", Ask);
        group.MapPost("/answers/{id:guid}/feedback", Feedback);
        group.MapGet("/gaps", Gaps).RequireAuthorization(Perms.Policy(Perms.AiAdminView));
    }

    private static Guid StaffId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(StaffClaims.Subject)?.Value, out var id) ? id : Guid.Empty;

    private static bool Allowed(ClaimsPrincipal user, string[] permissions) =>
        permissions.Length == 0 || Perms.Can(user, permissions);

    /// <summary>The permissions as people read them ("Approve money requests"), for "you need … access" (D4).</summary>
    private static string[] Needs(string[] permissions) => permissions.Select(Perms.Label).Distinct().ToArray();

    private static string? AskOff(IAiFeatures features, IAiClient ai) =>
        features.IsAvailable(AiPurposes.BackofficeHelp, customerSensitive: true) ? null
        : ai.IsConfigured ? AiResult.NotConnectedInAustralia.Error : AiResult.NotConnected.Error;

    private static HelpGuideDto ToDto(HelpGuide g, HelpCatalogue catalogue, ClaimsPrincipal user)
    {
        var screen = catalogue.Screen(g.Screen);
        return new HelpGuideDto(g.Key, g.Title, g.Area, g.Screen, screen is null || Allowed(user, screen.Permissions),
            Allowed(user, g.Permissions), Needs(g.Permissions), g.Starter, g.Summary, g.Steps, g.Tips, g.Faqs, g.Questions,
            g.Keywords, g.Related);
    }

    private static IResult Catalogue(ClaimsPrincipal user, HelpCatalogue catalogue, IAiFeatures features, IAiClient ai)
    {
        var off = AskOff(features, ai);
        return Results.Ok(new HelpCatalogueDto(off is null, off, Perms.Can(user, Perms.AiAdminView),
            Perms.Can(user, Perms.KnowledgePublishedView),
            catalogue.Screens.Select(s => new HelpScreenDto(s.Route, s.Label, s.Area, s.Purpose, Allowed(user, s.Permissions),
                Needs(s.Permissions), s.Guides)).ToList(),
            catalogue.Guides.Select(g => ToDto(g, catalogue, user)).ToList(),
            catalogue.Terms));
    }

    /// <summary>Links to the screens the guides are on, only where this person can open them (D4).</summary>
    private static List<HelpLinkDto> LinksFor(IEnumerable<HelpGuide> guides, HelpCatalogue catalogue, ClaimsPrincipal user) =>
        guides.Select(g => catalogue.Screen(g.Screen))
            .OfType<HelpScreen>()
            .Where(s => Allowed(user, s.Permissions))
            .DistinctBy(s => s.Route)
            .Select(s => new HelpLinkDto(s.Label, "#/" + s.Route))
            .Take(4)
            .ToList();

    /// <summary>
    /// Where else to look (D1): Ask &amp; insights for figures, the customer knowledge base for the practice app. Only
    /// places this person can open.
    /// </summary>
    private static async Task<List<HelpLinkDto>> ElsewhereAsync(string question, ClaimsPrincipal user,
        BackOfficeDbContext db, CancellationToken ct)
    {
        var links = new List<HelpLinkDto>();
        var words = HelpCatalogue.Words(question);
        string[] figures = ["mrr", "arr", "revenue", "churn", "how many", "how much", "total", "number of", "figure"];
        var lower = question.ToLowerInvariant();
        if (Perms.Can(user, Perms.InsightsView) && figures.Any(f => lower.Contains(f, StringComparison.Ordinal)))
            links.Add(new HelpLinkDto("Ask & insights (live figures)", "#/insights"));

        if (Perms.Can(user, Perms.KnowledgePublishedView) && words.Count > 0)
        {
            var published = await db.Set<KbArticle>().AsNoTracking()
                .Where(a => a.Status == KbStatuses.Published)
                .Select(a => new { a.Id, Title = a.PublishedTitle ?? a.Title, a.Tags })
                .Take(2000)
                .ToListAsync(ct);
            links.AddRange(published
                .Select(a => (a, Hits: HelpCatalogue.Words(a.Title + " " + a.Tags).Count(words.Contains)))
                .Where(x => x.Hits >= Math.Min(2, words.Count))
                .OrderByDescending(x => x.Hits)
                .Take(3)
                .Select(x => new HelpLinkDto("Knowledge base: " + x.a.Title, $"#/knowledge/{x.a.Id}")));
        }
        return links;
    }

    private static async Task<IResult> Ask(HelpAskRequest body, ClaimsPrincipal user, HelpCatalogue catalogue,
        BackOfficeDbContext db, IAiClient ai, IAiFeatures features, TimeProvider clock, CancellationToken ct)
    {
        var question = body.Question?.Trim() ?? "";
        if (question.Length is 0 or > HelpQuestions.MaxQuestion)
            return Results.ValidationProblem(new Dictionary<string, string[]>
                { ["question"] = [$"Ask a question of up to {HelpQuestions.MaxQuestion} characters."] });

        var now = clock.GetUtcNow().UtcDateTime;
        var staffId = StaffId(user);
        var recent = await db.Set<HelpQuestion>().CountAsync(q => q.StaffId == staffId && q.CreatedUtc > now.AddHours(-1), ct);
        if (recent >= HelpQuestions.PerHour)
            return Results.Problem("That's a lot of questions in an hour. Try search, or ask again a little later.",
                statusCode: StatusCodes.Status429TooManyRequests);

        var route = AiJson.Cut(body.Route?.Replace("#", "").Trim('/'), 200);
        var screen = catalogue.ScreenFor(route);
        var redacted = AiJson.Cut(AiRedactor.Redact(question), 600);
        var elsewhere = await ElsewhereAsync(question, user, db, ct);

        // The guides to answer from: this screen's first, then the best matches for the question.
        var matches = catalogue.Search(question, 6);
        var candidates = (screen?.Guides.Take(3).Select(catalogue.Guide).OfType<HelpGuide>() ?? [])
            .Concat(matches).DistinctBy(g => g.Key).Take(8).ToList();

        var record = new HelpQuestion
        {
            StaffId = staffId, Route = route, Screen = screen?.Route, Question = redacted, CreatedUtc = now,
        };

        HelpAskResponse response;
        if (catalogue.NotAvailableFor(question) is { } fixedReply)
        {
            record.Outcome = HelpOutcomes.NotAvailable;
            record.Answer = fixedReply.Reply;
            response = new HelpAskResponse(record.Id, record.Outcome, fixedReply.Reply, [], null, [], [], elsewhere, null);
        }
        else if (AskOff(features, ai) is { } off)
        {
            record.Outcome = matches.Count > 0 ? HelpOutcomes.SearchOnly : HelpOutcomes.NotCovered;
            response = new HelpAskResponse(record.Id, record.Outcome, null, [], null, matches.Select(g => g.Key).ToList(),
                LinksFor(matches, catalogue, user), elsewhere, off);
        }
        else
        {
            response = await AnswerAsync(question, screen, candidates, catalogue, user, ai, ct) with
            {
                Id = record.Id, Elsewhere = elsewhere,
            };
            record.Outcome = response.Outcome;
            record.Answer = response.Answer is null ? null
                : AiJson.Cut(response.Answer + (response.Steps.Length > 0 ? "\n" + string.Join("\n", response.Steps) : ""), 4000);
            record.Sources = AiJson.Cut(string.Join(',', response.Sources), 500);
        }

        db.Add(record);
        await db.SaveChangesAsync(ct);
        return Results.Ok(response);
    }

    private sealed record ModelAnswer(bool Answered, string? Answer, string[]? Steps, string? Note, string[]? Sources);

    private static readonly string Schema = JsonSerializer.Serialize(new
    {
        type = "object",
        properties = new
        {
            answered = new { type = "boolean" },
            answer = new { type = new[] { "string", "null" } },
            steps = new { type = "array", items = new { type = "string" } },
            note = new { type = new[] { "string", "null" } },
            sources = new { type = "array", items = new { type = "string" } },
        },
        required = new[] { "answered", "answer", "steps", "note", "sources" },
        additionalProperties = false,
    });

    private static async Task<HelpAskResponse> AnswerAsync(string question, HelpScreen? screen,
        IReadOnlyList<HelpGuide> guides, HelpCatalogue catalogue, ClaimsPrincipal user, IAiClient ai, CancellationToken ct)
    {
        if (guides.Count == 0)
            return new HelpAskResponse(null, HelpOutcomes.NotCovered, null, [], null, [], [], [], null);

        var system = new StringBuilder();
        system.AppendLine(
            "You are the help assistant inside Kavanii's Back Office, the internal web app Kavanii staff use to run the " +
            "business (customers, billing, support, marketing). You explain how to use the Back Office. Rules:");
        system.AppendLine("- Answer ONLY from the guides below. Never invent screens, buttons, steps, limits or rules.");
        system.AppendLine("- If the guides don't answer the question, set answered to false and leave answer null. Don't guess.");
        system.AppendLine("- answer: one or two short sentences. steps: the numbered steps without numbers, naming buttons " +
                          "in **bold** exactly as the guide does. note: one tip or rule that matters, or null.");
        system.AppendLine("- sources: the keys of the guides you used.");
        system.AppendLine("- When a guide says the person lacks the access needed (can_do=\"no\"), still explain, then say which " +
                          "access they need (from needs) and that an Admin or Platform owner can give it.");
        system.AppendLine("- Questions about live figures (MRR, how many customers) belong in Ask & insights; questions about " +
                          "the Kavanii practice app belong in the knowledge base. Say so briefly if that's what they ask.");
        system.AppendLine("- Plain Australian English. Never repeat names, emails or patient details from the question.");
        system.AppendLine();
        if (screen is not null) system.AppendLine($"The person is on: {screen.Label} ({screen.Area}). {screen.Purpose}");
        system.AppendLine();
        system.AppendLine("GUIDES:");
        foreach (var g in guides)
        {
            var canDo = Allowed(user, g.Permissions);
            system.Append($"<guide key=\"{g.Key}\" title=\"{g.Title}\" screen=\"{catalogue.Screen(g.Screen)?.Label ?? g.Screen}\"");
            system.AppendLine($" can_do=\"{(canDo ? "yes" : "no")}\" needs=\"{string.Join("; ", Needs(g.Permissions))}\">");
            system.AppendLine(g.Summary);
            for (var i = 0; i < g.Steps.Length; i++) system.AppendLine($"{i + 1}. {g.Steps[i]}");
            foreach (var t in g.Tips) system.AppendLine("Tip: " + t);
            foreach (var f in g.Faqs) system.AppendLine($"Q: {f.Q}\nA: {f.A}");
            system.AppendLine("</guide>");
        }

        var result = await ai.CompleteAsync(new AiRequest(AiPurposes.BackofficeHelp, system.ToString(),
            [new AiMessage("user", AiJson.Cut(question, HelpQuestions.MaxQuestion))], MaxTokens: 1500,
            CustomerSensitive: true, JsonSchema: Schema), ct);
        var parsed = AiJson.Read<ModelAnswer>(result);
        var fallbackLinks = LinksFor(guides.Take(3), catalogue, user);
        if (parsed is null)
            return new HelpAskResponse(null, HelpOutcomes.SearchOnly, null, [], null, guides.Select(g => g.Key).Take(3).ToList(),
                fallbackLinks, [], result.Error ?? "The answer couldn't be read. The closest guides are below.");

        // Only guides we sent count as sources; links come from them, never from the model's text.
        var used = (parsed.Sources ?? []).Select(catalogue.Guide).OfType<HelpGuide>()
            .Where(g => guides.Any(c => c.Key == g.Key)).DistinctBy(g => g.Key).ToList();
        if (!parsed.Answered || string.IsNullOrWhiteSpace(parsed.Answer) || used.Count == 0)
            return new HelpAskResponse(null, HelpOutcomes.NotCovered, null, [], null, guides.Select(g => g.Key).Take(3).ToList(),
                fallbackLinks, [], null);

        return new HelpAskResponse(null, HelpOutcomes.Answered, AiJson.Cut(parsed.Answer.Trim(), 1200),
            (parsed.Steps ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Take(12).Select(s => AiJson.Cut(s.Trim(), 400)).ToArray(),
            string.IsNullOrWhiteSpace(parsed.Note) ? null : AiJson.Cut(parsed.Note.Trim(), 400),
            used.Select(g => g.Key).ToList(), LinksFor(used, catalogue, user), [], null);
    }

    private static async Task<IResult> Feedback(Guid id, HelpFeedbackRequest body, ClaimsPrincipal user,
        BackOfficeDbContext db, CancellationToken ct)
    {
        var q = await db.Set<HelpQuestion>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null || q.StaffId != StaffId(user)) return Results.NotFound();
        q.Rating = body.Helpful ? 1 : -1;
        q.FeedbackNote = string.IsNullOrWhiteSpace(body.Note) ? null : AiJson.Cut(AiRedactor.Redact(body.Note.Trim()), 500);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Unanswered and unhelpful questions from the last 90 days, grouped by screen (D6).</summary>
    private static async Task<IResult> Gaps(HelpCatalogue catalogue, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        var from = clock.GetUtcNow().UtcDateTime.AddDays(-HelpQuestions.KeepDays);
        var all = await db.Set<HelpQuestion>().AsNoTracking().Where(q => q.CreatedUtc >= from).ToListAsync(ct);
        var gaps = all.Where(q => q.Outcome == HelpOutcomes.NotCovered || q.Rating < 0)
            .OrderByDescending(q => q.CreatedUtc)
            .Select(q => new HelpGapDto(q.Id, q.CreatedUtc, q.Screen, catalogue.Screen(q.Screen)?.Label, q.Question,
                q.Outcome, q.Rating, q.FeedbackNote, q.Answer))
            .ToList();
        var groups = gaps.GroupBy(g => g.Screen)
            .Select(g => new HelpGapGroupDto(g.Key, g.First().ScreenLabel ?? (g.Key is null ? "No screen" : g.Key), g.Count(),
                g.Take(50).ToList()))
            .OrderByDescending(g => g.Count)
            .ToList();
        return Results.Ok(new HelpGapsDto(all.Count, all.Count(q => q.Outcome == HelpOutcomes.Answered),
            all.Count(q => q.Outcome == HelpOutcomes.NotCovered), all.Count(q => q.Rating > 0), all.Count(q => q.Rating < 0),
            groups));
    }

    /// <summary>Deletes questions older than <see cref="HelpQuestions.KeepDays"/> days (nightly).</summary>
    public static Task<int> PurgeAsync(BackOfficeDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        var cutoff = nowUtc.AddDays(-HelpQuestions.KeepDays);
        return db.Set<HelpQuestion>().Where(q => q.CreatedUtc < cutoff).ExecuteDeleteAsync(ct);
    }
}
