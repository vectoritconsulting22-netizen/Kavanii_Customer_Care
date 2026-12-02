using System.Security.Claims;
using System.Text.Json;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Knowledge;

/// <summary>An import of Ask Kavanii's catalogue. Without a catalogue, the copy bundled with this build is used.</summary>
public sealed record AskKavaniiImportRequest(bool? Publish, JsonElement? Catalogue);

public sealed record AskKavaniiImportResult(
    string? CatalogueVersion,
    string? AppVersion,
    string? Reviewed,
    bool DryRun,
    bool Publish,
    int Total,
    int Created,
    int Updated,
    int Unchanged,
    int KeptEdits,
    int SkippedArchived,
    int Archived,
    List<string> KeptEditTitles);

/// <summary>
/// Saves Ask Kavanii's guides as knowledge base articles (customers audience, usable by the AI support agent). Imported
/// versions are written by <see cref="AskKavanii.AuthorName"/> and, when publishing, approved by the Admin who runs the
/// import, because Ask Kavanii's guides are checked against Kavanii's screens before each release.
/// <para>Running it again is safe: an article whose latest version a person wrote is left alone (their edits win, as in
/// Ask Kavanii's own help admin), an archived article stays archived, and an article that's no longer in the catalogue is
/// archived unless someone has edited it.</para>
/// </summary>
public static class AskKavaniiImporter
{
    public const int MaxListedTitles = 20;

    public static async Task<AskKavaniiImportResult> RunAsync(BackOfficeDbContext db, AskKavaniiCatalogue catalogue,
        bool publish, bool dryRun, (Guid Id, string Name) by, DateTime now, CancellationToken ct)
    {
        var incoming = AskKavanii.Articles(catalogue);
        var existing = await db.Set<KbArticle>().Where(a => a.Slug.StartsWith(AskKavanii.SlugPrefix)).ToListAsync(ct);
        var ids = existing.Select(a => a.Id).ToList();
        var currents = (await db.Set<KbArticleVersion>().Where(v => ids.Contains(v.ArticleId)).ToListAsync(ct))
            .Where(v => existing.Any(a => a.Id == v.ArticleId && a.CurrentVersion == v.Version))
            .ToDictionary(v => v.ArticleId);
        var bySlug = existing.ToDictionary(a => a.Slug, StringComparer.Ordinal);

        var note = $"Imported from Ask Kavanii (catalogue {catalogue.Version ?? "unknown"}, Kavanii {catalogue.AppVersion ?? "unknown"}, " +
                   $"reviewed {catalogue.Reviewed ?? "unknown"}).";
        note = AskKavanii.Cut(note, KbLimits.ChangeNote);
        const string approvalComment =
            "Imported from Ask Kavanii. Its guides are checked against Kavanii's screens before each release.";

        int created = 0, updated = 0, unchanged = 0, kept = 0, skippedArchived = 0, archived = 0;
        var keptTitles = new List<string>();

        foreach (var item in incoming)
        {
            if (!bySlug.TryGetValue(item.Slug, out var a))
            {
                created++;
                if (dryRun) continue;
                a = new KbArticle
                {
                    Slug = item.Slug, Title = item.Title, Kind = item.Kind, Audience = KbAudiences.Customers, Module = item.Module,
                    OwnerId = by.Id, Status = KbStatuses.Draft, CurrentVersion = 1, Tags = item.Tags, UsableByAi = true,
                    CreatedUtc = now, UpdatedUtc = now,
                };
                db.Set<KbArticle>().Add(a);
                AddVersion(db, a, 1, item, note, now);
                if (publish) Publish(db, a, item.Title, by, approvalComment, now);
                continue;
            }

            if (a.Status == KbStatuses.Archived)
            {
                skippedArchived++;
                continue;
            }

            var current = currents.GetValueOrDefault(a.Id);
            if (current is not null && current.AuthorId != AskKavanii.AuthorId)
            {
                kept++;
                if (keptTitles.Count < MaxListedTitles) keptTitles.Add(a.Title);
                continue;
            }

            var same = current is not null && current.Title == item.Title && current.Body == item.Body &&
                       current.Summary == item.Summary;
            var needsPublish = publish && a.PublishedVersion != a.CurrentVersion;
            var detailsSame = a.Kind == item.Kind && a.Module == item.Module && a.Tags == item.Tags && a.UsableByAi &&
                              a.Audience == KbAudiences.Customers;
            if (same && !needsPublish && detailsSame)
            {
                unchanged++;
                continue;
            }

            updated++;
            if (dryRun) continue;
            if (!same)
            {
                a.CurrentVersion++;
                AddVersion(db, a, a.CurrentVersion, item, note, now);
                a.Title = item.Title;
                a.Status = KbStatuses.Draft;
                a.ReviewRequestedBy = null;
            }
            a.Kind = item.Kind;
            a.Module = item.Module;
            a.Tags = item.Tags;
            a.Audience = KbAudiences.Customers;
            a.UsableByAi = true;
            a.UpdatedUtc = now;
            if (publish && a.PublishedVersion != a.CurrentVersion) Publish(db, a, item.Title, by, approvalComment, now);
        }

        var incomingSlugs = incoming.Select(i => i.Slug).ToHashSet(StringComparer.Ordinal);
        foreach (var a in existing.Where(a => !incomingSlugs.Contains(a.Slug) && a.Status != KbStatuses.Archived))
        {
            if (currents.GetValueOrDefault(a.Id) is { } v && v.AuthorId != AskKavanii.AuthorId) continue;
            archived++;
            if (dryRun) continue;
            a.Status = KbStatuses.Archived;
            a.ReviewRequestedBy = null;
            a.UpdatedUtc = now;
        }

        if (!dryRun) await db.SaveChangesAsync(ct);
        return new AskKavaniiImportResult(catalogue.Version, catalogue.AppVersion, catalogue.Reviewed, dryRun, publish,
            incoming.Count, created, updated, unchanged, kept, skippedArchived, archived, keptTitles);
    }

    private static void AddVersion(BackOfficeDbContext db, KbArticle a, int version, AskKavaniiArticle item, string note,
        DateTime now) =>
        db.Set<KbArticleVersion>().Add(new KbArticleVersion
        {
            ArticleId = a.Id, Version = version, Title = item.Title, Body = item.Body, Summary = item.Summary,
            ChangeNote = note, AuthorId = AskKavanii.AuthorId, AuthorName = AskKavanii.AuthorName, CreatedUtc = now,
        });

    private static void Publish(BackOfficeDbContext db, KbArticle a, string title, (Guid Id, string Name) by, string comment,
        DateTime now)
    {
        db.Set<KbApproval>().Add(new KbApproval
        {
            ArticleId = a.Id, Version = a.CurrentVersion, RequestedBy = "Ask Kavanii import", ApprovedById = by.Id,
            ApprovedBy = by.Name, Decision = KbDecisions.Approved, Comment = comment, Utc = now,
        });
        a.Status = KbStatuses.Published;
        a.PublishedVersion = a.CurrentVersion;
        a.PublishedTitle = title;
        a.ReviewRequestedBy = null;
        a.ReviewDueUtc ??= now.AddMonths(KnowledgeEndpoints.DefaultReviewMonths);
    }
}

public static partial class KnowledgeEndpoints
{
    public const string ImportAuditAction = "knowledge.import-ask-kavanii";

    /// <summary>Admins (knowledge oversight) import Ask Kavanii's guides: GET previews, POST saves.</summary>
    private static void MapAskKavaniiImport(IEndpointRouteBuilder app)
    {
        var import = app.MapGroup("/api/knowledge/import/ask-kavanii").WithTags("Knowledge base")
            .RequireAuthorization(Perms.Policy(Perms.KnowledgeOversight));
        import.MapGet("/", PreviewAskKavanii);
        import.MapPost("/", ImportAskKavanii);
    }

    private static async Task<IResult> PreviewAskKavanii(BackOfficeDbContext db, ClaimsPrincipal user, TimeProvider clock,
        bool? publish, CancellationToken ct) =>
        Results.Ok(await AskKavaniiImporter.RunAsync(db, AskKavanii.Bundled(), publish ?? true, dryRun: true, Me(user),
            Now(clock), ct));

    private static async Task<IResult> ImportAskKavanii(AskKavaniiImportRequest? request, BackOfficeDbContext db,
        ClaimsPrincipal user, AuditLog audit, TimeProvider clock, bool? dryRun, CancellationToken ct)
    {
        AskKavaniiCatalogue catalogue;
        try
        {
            catalogue = request?.Catalogue is { ValueKind: JsonValueKind.Object } json
                ? AskKavanii.Parse(json)
                : AskKavanii.Bundled();
        }
        catch (Exception e) when (e is JsonException or FormatException or NotSupportedException)
        {
            return Bad("That file isn't an Ask Kavanii help catalogue (help-articles.json).");
        }

        var publish = request?.Publish ?? true;
        var preview = dryRun ?? false;
        var result = await AskKavaniiImporter.RunAsync(db, catalogue, publish, preview, Me(user), Now(clock), ct);
        if (!preview)
            await audit.WriteStaffAsync(user, ImportAuditAction, $"Ask Kavanii catalogue {result.CatalogueVersion}",
                AuditStatus.Success,
                $"{result.Created} new, {result.Updated} updated, {result.Unchanged} unchanged, {result.KeptEdits} kept staff " +
                $"edits, {result.Archived} archived{(publish ? ", published" : ", as drafts")}.");
        return Results.Ok(result);
    }
}
