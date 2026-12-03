using Kavanii.BackOffice.Api.Ai;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record MediaDto(Guid Id, string FileName, string ContentType, long SizeBytes, int? Width, int? Height,
    string AltText, string Source, bool IsSample, string? Prompt, bool IsDefault, bool IsBuiltIn, int UsedBy,
    string Url, string CreatedBy, DateTime CreatedUtc);

public sealed record MediaUsageDto(string Kind, Guid Id, Guid ProgramId, string ProgramName, string? Channel,
    string? Status, string Label);

public sealed record MediaAltRequest(string? AltText);

public sealed record MediaDefaultRequest(Guid? ImageId);

public sealed record MediaGenerateRequest(string? Prompt, string? AltText);

/// <summary>
/// The marketing media library under /api/marketing/media. Images live in the database (bytea on Postgres), are
/// type-checked from their bytes, need alt text, are stored once per identical file, and are served only to signed-in
/// marketing staff with nosniff and a locked-down Content-Security-Policy.
/// </summary>
public static partial class MarketingEndpoints
{
    /// <summary>Served with every image: nothing inside can run, load or frame anything.</summary>
    public const string MediaCsp = "default-src 'none'; img-src 'self'; style-src 'unsafe-inline'; sandbox";

    private static void MapMediaEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/media", MediaList);
        view.MapGet("/media/default", MediaDefault);
        view.MapGet("/media/{id:guid}", MediaDetail);
        view.MapGet("/media/{id:guid}/file", MediaFile);
        manage.MapPost("/media", UploadMedia);
        manage.MapPut("/media/{id:guid}", UpdateMediaAlt);
        manage.MapDelete("/media/{id:guid}", DeleteMedia);
        manage.MapPost("/media/default", SetMediaDefault);
        manage.MapPost("/media/default/reset", ResetMediaDefault);
        manage.MapPost("/media/generate", GenerateMedia);
    }

    internal static async Task<StudioSettings> StudioSettingsAsync(BackOfficeDbContext db, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<StudioSettings>() : db.Set<StudioSettings>().AsNoTracking();
        var s = await q.FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (!track)
        {
            s ??= new StudioSettings();
            s.Brand = await BrandRules.LoadAsync(db, ct);
            return s;
        }
        if (s is not null) return s;
        s = new StudioSettings();
        db.Set<StudioSettings>().Add(s);
        return s;
    }

    private static string BuiltInHash => MediaRules.Hash(MediaRules.DefaultImage);

    /// <summary>The default campaign image's id, storing the built-in placeholder the first time it's needed.</summary>
    internal static async Task<Guid> DefaultImageIdAsync(BackOfficeDbContext db, string by, DateTime now, CancellationToken ct)
    {
        var s = await StudioSettingsAsync(db, ct);
        if (s.DefaultImageId is { } chosen && await db.Set<MarketingImage>().AnyAsync(i => i.Id == chosen, ct)) return chosen;
        return await BuiltInImageIdAsync(db, by, now, ct);
    }

    private static async Task<Guid> BuiltInImageIdAsync(BackOfficeDbContext db, string by, DateTime now, CancellationToken ct)
    {
        var hash = BuiltInHash;
        var existing = await db.Set<MarketingImage>().Where(i => i.Sha256 == hash).Select(i => (Guid?)i.Id).FirstOrDefaultAsync(ct);
        if (existing is { } id) return id;
        var data = MediaRules.DefaultImage;
        var image = new MarketingImage
        {
            FileName = "kavanii-campaign-placeholder.png", ContentType = "image/png", Data = data, Sha256 = hash,
            SizeBytes = data.Length, Width = 1200, Height = 630, AltText = MediaRules.DefaultAltText,
            Source = MediaSources.Default, CreatedBy = by, CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<MarketingImage>().Add(image);
        await db.SaveChangesAsync(ct);
        return image.Id;
    }

    internal static string MediaUrl(Guid id) => $"/api/marketing/media/{id}/file";

    private sealed record MediaRow(Guid Id, string FileName, string ContentType, long SizeBytes, int? Width, int? Height,
        string AltText, string Source, bool IsSample, string? Prompt, string Sha256, string CreatedBy, DateTime CreatedUtc);

    private static IQueryable<MediaRow> MediaRows(BackOfficeDbContext db, System.Linq.Expressions.Expression<Func<MarketingImage, bool>>? where = null) =>
        (where is null ? db.Set<MarketingImage>().AsNoTracking() : db.Set<MarketingImage>().AsNoTracking().Where(where))
        .OrderByDescending(i => i.CreatedUtc)
        .Select(i => new MediaRow(i.Id, i.FileName, i.ContentType, i.SizeBytes, i.Width, i.Height, i.AltText, i.Source,
            i.IsSample, i.Prompt, i.Sha256, i.CreatedBy, i.CreatedUtc));

    private static async Task<List<MediaDto>> MediaDtosAsync(BackOfficeDbContext db, List<MediaRow> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var itemUse = await db.Set<StudioItem>().AsNoTracking().Where(i => i.ImageId != null && ids.Contains(i.ImageId.Value))
            .GroupBy(i => i.ImageId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var programUse = await db.Set<MarketingProgram>().AsNoTracking().Where(p => p.ImageId != null && ids.Contains(p.ImageId.Value))
            .GroupBy(p => p.ImageId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var settings = await StudioSettingsAsync(db, ct);
        var builtIn = BuiltInHash;
        Guid? defaultId = settings.DefaultImageId;
        if (defaultId is null || !ids.Contains(defaultId.Value) && !await db.Set<MarketingImage>().AnyAsync(i => i.Id == defaultId, ct))
            defaultId = rows.FirstOrDefault(r => r.Sha256 == builtIn)?.Id;
        return rows.Select(r => new MediaDto(r.Id, r.FileName, r.ContentType, r.SizeBytes, r.Width, r.Height, r.AltText,
            r.Source, r.IsSample, r.Prompt, r.Id == defaultId, r.Sha256 == builtIn,
            itemUse.GetValueOrDefault(r.Id) + programUse.GetValueOrDefault(r.Id), MediaUrl(r.Id), r.CreatedBy,
            r.CreatedUtc)).ToList();
    }

    private static async Task<List<MediaUsageDto>> MediaUsageAsync(BackOfficeDbContext db, Guid id, CancellationToken ct)
    {
        var items = await db.Set<StudioItem>().AsNoTracking().Where(i => i.ImageId == id)
            .Join(db.Set<MarketingProgram>(), i => i.ProgramId, p => p.Id, (i, p) => new { i.Id, i.Channel, i.Status, i.ProgramId, p.Name })
            .ToListAsync(ct);
        var programs = await db.Set<MarketingProgram>().AsNoTracking().Where(p => p.ImageId == id)
            .Select(p => new { p.Id, p.Name, p.Status }).ToListAsync(ct);
        return programs.Select(p => new MediaUsageDto("campaign", p.Id, p.Id, p.Name, null, p.Status, $"Campaign graphic for {p.Name}"))
            .Concat(items.Select(i => new MediaUsageDto("content", i.Id, i.ProgramId, i.Name, i.Channel, i.Status,
                $"{StudioChannels.Label(i.Channel)} content in {i.Name}")))
            .ToList();
    }

    private static async Task<IResult> MediaList(string? source, BackOfficeDbContext db, CancellationToken ct)
    {
        var s = Clean(source, 10);
        var rows = await MediaRows(db, s is null ? null : i => i.Source == s).Take(500).ToListAsync(ct);
        return Results.Ok(new { items = await MediaDtosAsync(db, rows, ct) });
    }

    private static async Task<IResult> MediaDetail(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        var row = await MediaRows(db, i => i.Id == id).FirstOrDefaultAsync(ct);
        if (row is null) return NotFound("image");
        return Results.Ok(new { image = (await MediaDtosAsync(db, [row], ct))[0], usage = await MediaUsageAsync(db, id, ct) });
    }

    /// <summary>The image bytes, to signed-in staff only, with the type we sniffed (never the uploader's).</summary>
    private static async Task<IResult> MediaFile(Guid id, HttpContext http, BackOfficeDbContext db, CancellationToken ct)
    {
        var image = await db.Set<MarketingImage>().AsNoTracking().Where(i => i.Id == id)
            .Select(i => new { i.Data, i.ContentType, i.FileName, i.Sha256 }).FirstOrDefaultAsync(ct);
        if (image is null) return NotFound("image");
        var headers = http.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = MediaCsp;
        headers.CacheControl = "private, max-age=3600";
        headers.ContentDisposition = $"inline; filename=\"{image.FileName}\"";
        return Results.File(image.Data, image.ContentType, entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{image.Sha256[..16]}\""));
    }

    private static async Task<IResult> MediaDefault(BackOfficeDbContext db, ClaimsPrincipal user, TimeProvider clock,
        CancellationToken ct)
    {
        var id = await DefaultImageIdAsync(db, StaffName(user), Now(clock), ct);
        var row = await MediaRows(db, i => i.Id == id).FirstAsync(ct);
        return Results.Ok(new { image = (await MediaDtosAsync(db, [row], ct))[0] });
    }

    /// <summary>The raw file is the request body; alt text and the original name come in the query string.</summary>
    private static async Task<IResult> UploadMedia(HttpRequest request, string? alt, string? name, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var altText = Clean(alt, MediaRules.MaxAltText + 1);
        if (altText is null) return Bad("Add alt text: a short description of the image for people using screen readers.");
        if (altText.Length > MediaRules.MaxAltText) return Bad($"Keep the alt text to {MediaRules.MaxAltText} characters.");
        if (request.ContentLength > MediaRules.MaxBytes) return Problem(StatusCodes.Status413PayloadTooLarge, MediaRules.TooBig);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MediaRules.MaxBytes) return Problem(StatusCodes.Status413PayloadTooLarge, MediaRules.TooBig);
        }
        var data = buffer.ToArray();
        var sniff = MediaRules.Sniff(data);
        if (!sniff.Ok)
        {
            await audit.WriteStaffAsync(user, StudioAuditActions.Media, null, AuditStatus.Failure, "upload refused: not an allowed image type");
            return Problem(StatusCodes.Status415UnsupportedMediaType, sniff.Error!);
        }
        var hash = MediaRules.Hash(data);
        var existing = await MediaRows(db, i => i.Sha256 == hash).FirstOrDefaultAsync(ct);
        if (existing is not null)
            return Results.Ok(new
            {
                image = (await MediaDtosAsync(db, [existing], ct))[0], duplicate = true,
                message = "This image is already in the library, so the existing copy is used.",
            });
        var now = Now(clock);
        var image = new MarketingImage
        {
            FileName = MediaRules.SafeName(name, sniff.Extension!), ContentType = sniff.ContentType!, Data = data,
            Sha256 = hash, SizeBytes = data.Length, Width = sniff.Width, Height = sniff.Height, AltText = altText,
            Source = MediaSources.Upload, CreatedBy = StaffName(user), CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<MarketingImage>().Add(image);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Media, $"image {image.Id}", AuditStatus.Success,
            $"upload {image.ContentType} {image.SizeBytes} bytes");
        var row = await MediaRows(db, i => i.Id == image.Id).FirstAsync(ct);
        return Results.Ok(new { image = (await MediaDtosAsync(db, [row], ct))[0], duplicate = false, message = (string?)null });
    }

    private static async Task<IResult> UpdateMediaAlt(Guid id, MediaAltRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var image = await db.Set<MarketingImage>().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (image is null) return NotFound("image");
        var altText = Clean(request?.AltText, MediaRules.MaxAltText + 1);
        if (altText is null) return Bad("Alt text can't be empty.");
        if (altText.Length > MediaRules.MaxAltText) return Bad($"Keep the alt text to {MediaRules.MaxAltText} characters.");
        image.AltText = altText;
        image.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Media, $"image {id}", AuditStatus.Success, "alt text");
        return await MediaDetail(id, db, ct);
    }

    /// <summary>The default image and images in use can't be deleted (409 with the reason and where it's used).</summary>
    private static async Task<IResult> DeleteMedia(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        CancellationToken ct)
    {
        var image = await db.Set<MarketingImage>().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (image is null) return NotFound("image");
        var settings = await StudioSettingsAsync(db, ct);
        var isDefault = settings.DefaultImageId == id ||
                        (image.Sha256 == BuiltInHash &&
                         (settings.DefaultImageId is null || !await db.Set<MarketingImage>().AnyAsync(i => i.Id == settings.DefaultImageId, ct)));
        if (isDefault)
            return Results.Problem(title: "This is the default campaign image, so it can't be deleted. Choose another default first.",
                statusCode: StatusCodes.Status409Conflict, extensions: new Dictionary<string, object?> { ["code"] = "is_default" });
        var usage = await MediaUsageAsync(db, id, ct);
        if (usage.Count > 0)
            return Results.Problem(title: $"This image is in use ({usage.Count} {(usage.Count == 1 ? "place" : "places")}), so it can't be deleted. " +
                                          "Replace it where it's used first.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["code"] = "in_use", ["usage"] = usage });
        db.Set<MarketingImage>().Remove(image);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Media, $"image {id}", AuditStatus.Success, "delete");
        return Results.NoContent();
    }

    private static async Task<IResult> SetMediaDefault(MediaDefaultRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request?.ImageId is not { } id || !await db.Set<MarketingImage>().AnyAsync(i => i.Id == id, ct))
            return Bad("Choose an image from the library.");
        var s = await StudioSettingsAsync(db, ct, track: true);
        s.DefaultImageId = id;
        s.UpdatedBy = StaffName(user);
        s.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Media, $"image {id}", AuditStatus.Success, "set default");
        return await MediaDefault(db, user, clock, ct);
    }

    private static async Task<IResult> ResetMediaDefault(ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var builtIn = await BuiltInImageIdAsync(db, StaffName(user), now, ct);
        var s = await StudioSettingsAsync(db, ct, track: true);
        s.DefaultImageId = builtIn;
        s.UpdatedBy = StaffName(user);
        s.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, StudioAuditActions.Media, $"image {builtIn}", AuditStatus.Success, "reset default to built-in");
        return await MediaDefault(db, user, clock, ct);
    }

    /// <summary>An AI graphic into the library. With no generator set up, says which setting is missing and makes nothing.</summary>
    private static async Task<IResult> GenerateMedia(MediaGenerateRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IImageGenerator generator, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var prompt = Clean(request?.Prompt, 1000);
        if (prompt is null) return Bad("Describe the graphic you want.");
        if (!generator.IsConfigured) return ImageGeneratorUnavailable(generator);
        Guid image;
        try
        {
            (image, _) = await StoreGeneratedAsync(db, generator, prompt, Clean(request!.AltText, MediaRules.MaxAltText),
                StaffName(user), Now(clock), ct);
        }
        catch (ImageGenerationException ex)
        {
            return ImageGenerationFailed(ex);
        }
        await audit.WriteStaffAsync(user, StudioAuditActions.Media, $"image {image}", AuditStatus.Success,
            generator is SampleImageGenerator ? "generate (sample mode)" : "generate (ai, openai)");
        return await MediaDetail(image, db, ct);
    }

    internal static IResult ImageGeneratorUnavailable(IImageGenerator generator) => Results.Problem(
        title: generator.Message, statusCode: StatusCodes.Status503ServiceUnavailable,
        extensions: new Dictionary<string, object?>
        {
            ["code"] = "image_generator_not_configured", ["missingSettings"] = generator.MissingSettings,
        });

    internal static IResult ImageGenerationFailed(ImageGenerationException ex) => Results.Problem(
        title: "The graphic couldn't be made: " + ex.Message, statusCode: StatusCodes.Status502BadGateway,
        extensions: new Dictionary<string, object?> { ["code"] = "image_generation_failed" });

    /// <summary>Generates and stores an image (once per identical file). Returns its id and whether it's a sample.</summary>
    internal static async Task<(Guid Id, bool Sample)> StoreGeneratedAsync(BackOfficeDbContext db, IImageGenerator generator,
        string prompt, string? altText, string by, DateTime now, CancellationToken ct)
    {
        var generated = await generator.GenerateAsync(prompt, ct);
        var sniff = MediaRules.Sniff(generated.Data);
        if (!sniff.Ok || generated.Data.Length > MediaRules.MaxBytes)
            throw new InvalidOperationException("The image generator returned something that isn't an allowed image.");
        var hash = MediaRules.Hash(generated.Data);
        var existing = await db.Set<MarketingImage>().Where(i => i.Sha256 == hash).Select(i => (Guid?)i.Id).FirstOrDefaultAsync(ct);
        if (existing is { } id) return (id, generated.IsSample);
        var alt = altText ?? (generated.IsSample ? "Sample placeholder (demo mode) for: " : "AI-generated image: ") + prompt;
        if (alt.Length > MediaRules.MaxAltText) alt = alt[..MediaRules.MaxAltText];
        var image = new MarketingImage
        {
            FileName = MediaRules.SafeName(generated.IsSample ? "sample-graphic" : "ai-graphic", sniff.Extension!),
            ContentType = sniff.ContentType!, Data = generated.Data, Sha256 = hash, SizeBytes = generated.Data.Length,
            Width = sniff.Width, Height = sniff.Height, AltText = alt, Source = MediaSources.Ai, Prompt = prompt,
            IsSample = generated.IsSample, CreatedBy = by, CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<MarketingImage>().Add(image);
        await db.SaveChangesAsync(ct);
        return (image.Id, generated.IsSample);
    }
}
