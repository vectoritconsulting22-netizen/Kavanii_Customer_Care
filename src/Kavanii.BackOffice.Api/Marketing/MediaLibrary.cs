using Kavanii.BackOffice.Api.Ai;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>What an uploaded file really is, from its first bytes.</summary>
public sealed record SniffResult(bool Ok, string? ContentType, string? Extension, int? Width, int? Height, string? Error);

/// <summary>
/// Media library rules: PNG, JPEG, GIF and WebP only, at most <see cref="MaxBytes"/>, type decided from the bytes (magic
/// numbers), never from the file name or the Content-Type the browser sent. SVG is refused (it can carry scripts).
/// </summary>
public static class MediaRules
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxAltText = 300;

    public const string TooBig = "That file is over 5 MB. Make it smaller and try again.";

    public static SniffResult Sniff(ReadOnlySpan<byte> b)
    {
        if (b.Length == 0) return Fail("That file is empty.");
        if (b.Length >= 8 && b[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
        {
            int? w = null, h = null;
            if (b.Length >= 24 && Encoding.ASCII.GetString(b[12..16]) == "IHDR")
            {
                w = (int)BinaryPrimitives.ReadUInt32BigEndian(b[16..20]);
                h = (int)BinaryPrimitives.ReadUInt32BigEndian(b[20..24]);
            }
            return new SniffResult(true, "image/png", "png", w, h, null);
        }
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        {
            var (w, h) = JpegSize(b);
            return new SniffResult(true, "image/jpeg", "jpg", w, h, null);
        }
        if (b.Length >= 6 && (b[..6].SequenceEqual("GIF87a"u8) || b[..6].SequenceEqual("GIF89a"u8)))
        {
            int? w = null, h = null;
            if (b.Length >= 10)
            {
                w = BinaryPrimitives.ReadUInt16LittleEndian(b[6..8]);
                h = BinaryPrimitives.ReadUInt16LittleEndian(b[8..10]);
            }
            return new SniffResult(true, "image/gif", "gif", w, h, null);
        }
        if (b.Length >= 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8))
        {
            var (w, h) = WebpSize(b);
            return new SniffResult(true, "image/webp", "webp", w, h, null);
        }
        if (LooksLikeSvg(b))
            return Fail("SVG files aren't accepted because they can contain scripts. Save it as PNG, JPEG, GIF or WebP.");
        return Fail("That file isn't a PNG, JPEG, GIF or WebP image. Only those types are accepted.");
    }

    private static SniffResult Fail(string message) => new(false, null, null, null, null, message);

    private static bool LooksLikeSvg(ReadOnlySpan<byte> b)
    {
        var head = Encoding.UTF8.GetString(b[..Math.Min(b.Length, 1024)]).TrimStart('﻿', ' ', '\t', '\r', '\n');
        return head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
               (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) && head.Contains("<svg", StringComparison.OrdinalIgnoreCase)) ||
               head.Contains("<svg", StringComparison.OrdinalIgnoreCase);
    }

    private static (int?, int?) JpegSize(ReadOnlySpan<byte> b)
    {
        var i = 2;
        while (i + 9 < b.Length)
        {
            if (b[i] != 0xFF) { i++; continue; }
            var marker = b[i + 1];
            if (marker is 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7) { i += 2; continue; }
            if (marker == 0xFF) { i++; continue; }
            var len = BinaryPrimitives.ReadUInt16BigEndian(b[(i + 2)..(i + 4)]);
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                return (BinaryPrimitives.ReadUInt16BigEndian(b[(i + 7)..(i + 9)]),
                    BinaryPrimitives.ReadUInt16BigEndian(b[(i + 5)..(i + 7)]));
            if (len < 2) break;
            i += 2 + len;
        }
        return (null, null);
    }

    private static (int?, int?) WebpSize(ReadOnlySpan<byte> b)
    {
        if (b.Length < 30) return (null, null);
        var chunk = Encoding.ASCII.GetString(b[12..16]);
        switch (chunk)
        {
            case "VP8 ":
                return (BinaryPrimitives.ReadUInt16LittleEndian(b[26..28]) & 0x3FFF,
                    BinaryPrimitives.ReadUInt16LittleEndian(b[28..30]) & 0x3FFF);
            case "VP8L":
            {
                var bits = BinaryPrimitives.ReadUInt32LittleEndian(b[21..25]);
                return ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
            }
            case "VP8X":
                return ((b[24] | b[25] << 8 | b[26] << 16) + 1, (b[27] | b[28] << 8 | b[29] << 16) + 1);
            default:
                return (null, null);
        }
    }

    public static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>A safe file name to show (never used to decide the type).</summary>
    public static string SafeName(string? name, string extension)
    {
        var stem = Path.GetFileNameWithoutExtension(name ?? "");
        var clean = new string(stem.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ').ToArray()).Trim();
        if (clean.Length == 0) clean = "image";
        if (clean.Length > 120) clean = clean[..120];
        return $"{clean}.{extension}";
    }

    // ---------- Built-in images ----------

    public const string DefaultAltText = "Kavanii campaign placeholder image";

    private static readonly Lazy<byte[]> BuiltIn = new(() => Placeholder(1200, 630,
        background: (0xF1, 0xF4, 0xF8), frame: (0xD5, 0xDC, 0xE6), icon: (0xA9, 0xB6, 0xC8), stripes: false));

    /// <summary>The neutral 1200×630 placeholder used as the default campaign image until one is chosen.</summary>
    public static byte[] DefaultImage => BuiltIn.Value;

    /// <summary>A sample picture for demos (striped so nobody mistakes it for real artwork).</summary>
    public static byte[] SampleImage(string prompt)
    {
        var h = SHA256.HashData(Encoding.UTF8.GetBytes(prompt));
        (byte, byte, byte) tint = ((byte)(0xE0 + h[0] % 0x1F), (byte)(0xE0 + h[1] % 0x1F), (byte)(0xC8 + h[2] % 0x30));
        return Placeholder(1200, 630, tint, (0xC9, 0xA2, 0x4D), (0xB0, 0x86, 0x30), stripes: true);
    }

    /// <summary>Draws a simple "picture" placeholder (frame, sun and hills) as a PNG.</summary>
    public static byte[] Placeholder(int width, int height, (byte R, byte G, byte B) background,
        (byte R, byte G, byte B) frame, (byte R, byte G, byte B) icon, bool stripes)
    {
        var cx = width / 2;
        var cy = height / 2;
        var iconW = height / 3;
        var iconH = height / 4;
        var left = cx - iconW / 2;
        var top = cy - iconH / 2;
        return Png(width, height, (x, y) =>
        {
            const int border = 6;
            const int inset = 24;
            if (x >= inset && x < width - inset && y >= inset && y < height - inset &&
                (x < inset + border || x >= width - inset - border || y < inset + border || y >= height - inset - border))
                return frame;
            if (x >= left && x < left + iconW && y >= top && y < top + iconH)
            {
                var lx = x - left;
                var ly = y - top;
                // Outline of the picture.
                if (lx < 4 || lx >= iconW - 4 || ly < 4 || ly >= iconH - 4) return icon;
                // Sun.
                var sx = lx - iconW * 3 / 4;
                var sy = ly - iconH / 3;
                if (sx * sx + sy * sy <= iconH * iconH / 64) return icon;
                // Hill.
                var peak = iconW / 3;
                if (ly >= iconH - 4 - (iconH * 2 / 3 - Math.Abs(lx - peak) * iconH * 2 / 3 / Math.Max(1, peak))) return icon;
            }
            if (stripes && (x + y) / 40 % 2 == 0)
                return ((byte)Math.Max(0, background.R - 14), (byte)Math.Max(0, background.G - 14), (byte)Math.Max(0, background.B - 14));
            return background;
        });
    }

    /// <summary>Encodes RGB pixels as a PNG (8-bit truecolour, no filtering, zlib-compressed).</summary>
    public static byte[] Png(int width, int height, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        var raw = new byte[(width * 3 + 1) * height];
        var p = 0;
        for (var y = 0; y < height; y++)
        {
            raw[p++] = 0;
            for (var x = 0; x < width; x++)
            {
                var (r, g, b) = pixel(x, y);
                raw[p++] = r;
                raw[p++] = g;
                raw[p++] = b;
            }
        }
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true)) z.Write(raw);
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 2; // truecolour
        Chunk(png, "IHDR", ihdr);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        s.Write(len);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = Crc32(typeBytes, data);
        BinaryPrimitives.WriteUInt32BigEndian(len, crc);
        s.Write(len);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc32(byte[] a, byte[] b)
    {
        var c = 0xFFFFFFFFu;
        foreach (var x in a) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        foreach (var x in b) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}

// ---------- AI graphics ----------

public sealed record GeneratedImage(byte[] Data, bool IsSample, string Provider);

/// <summary>
/// Makes campaign graphics. Pluggable: set <c>Marketing:ImageGenerator:Provider</c>. With nothing set, nothing is made
/// and the studio says which setting is missing. "sample" is a clearly-labelled demo mode that draws a striped placeholder
/// (it is not AI and is labelled "Sample" everywhere).
/// </summary>
public interface IImageGenerator
{
    bool IsConfigured { get; }

    /// <summary>The settings to add when not configured.</summary>
    IReadOnlyList<string> MissingSettings { get; }

    string Message { get; }

    Task<GeneratedImage> GenerateAsync(string prompt, CancellationToken ct);
}

public static class ImageGenerators
{
    public const string ProviderSetting = "Marketing:ImageGenerator:Provider";

    /// <summary>
    /// "openai" (also the default when <c>Ai:OpenAI:ApiKey</c> is set and nothing is chosen), "sample", or nothing.
    /// </summary>
    public static IImageGenerator From(IConfiguration config, OpenAiProvider? openAi = null, AiOptions? options = null,
        AiUsageLog? usage = null)
    {
        var chosen = (config[ProviderSetting] ?? "").Trim().ToLowerInvariant();
        if (chosen == "" && openAi is { IsConfigured: true }) chosen = AiOptions.OpenAi;
        return chosen switch
        {
            "sample" => new SampleImageGenerator(),
            AiOptions.OpenAi when openAi is { IsConfigured: true } && options is not null =>
                new OpenAiImageGenerator(openAi, options, usage),
            AiOptions.OpenAi => new NotConfiguredImageGenerator(
                "AI graphics use OpenAI, which isn't set up on this server. Add the Ai:OpenAI:ApiKey setting. You can still upload your own images.",
                ["Ai:OpenAI:ApiKey"]),
            "" => new NotConfiguredImageGenerator(
                $"AI graphics aren't set up on this server. Add the Ai:OpenAI:ApiKey setting (or {ProviderSetting}). You can still upload your own images."),
            var other => new NotConfiguredImageGenerator(
                $"The image provider \"{other}\" in {ProviderSetting} isn't supported. Use openai. Nothing was created."),
        };
    }
}

/// <summary>
/// Campaign graphics from OpenAI's Images API. Only campaign facts go in the prompt (never people or patient details);
/// the prompt is wrapped in Kavanii's style and safety rules. Honours <c>Ai:Features:marketing-image</c> and its token
/// budget, and logs each call (tokens, never the prompt) under that feature.
/// </summary>
public sealed class OpenAiImageGenerator(OpenAiProvider openAi, AiOptions options, AiUsageLog? usage) : IImageGenerator
{
    public const string StylePrefix =
        "A clean, modern marketing graphic for Kavanii, Australian practice-management software for allied health and " +
        "medical clinics. Warm, professional, uncluttered, plenty of space for a headline to be overlaid later. " +
        "Do not draw any words, letters, logos or brand marks. Do not show identifiable real people, patients, " +
        "medical procedures, injuries or health records. Subject: ";

    public bool IsConfigured => openAi.IsConfigured && options.FeatureOn(AiPurposes.MarketingImage) &&
                                options.OffshoreAllowed(AiPurposes.MarketingImage);
    public IReadOnlyList<string> MissingSettings => openAi.IsConfigured ? [] : ["Ai:OpenAI:ApiKey"];
    public string Message => !openAi.IsConfigured
        ? "AI graphics use OpenAI, which isn't set up on this server. Add the Ai:OpenAI:ApiKey setting."
        : !options.FeatureOn(AiPurposes.MarketingImage)
            ? "AI graphics are switched off on this server (Ai:Features:marketing-image)."
            : !options.OffshoreAllowed(AiPurposes.MarketingImage)
            ? "AI graphics use OpenAI, outside Australia, which is switched off on this server (Ai:Offshore)."
            : $"AI graphics by OpenAI ({options.OpenAiImageModel}).";

    public async Task<GeneratedImage> GenerateAsync(string prompt, CancellationToken ct)
    {
        if (!IsConfigured) throw new ImageGenerationException(Message);
        var budget = options.MonthlyTokenBudget(AiPurposes.MarketingImage);
        if (budget > 0 && usage is not null && await usage.UsedThisMonthAsync(AiPurposes.MarketingImage, ct) >= budget)
            throw new ImageGenerationException(AiRouter.OverBudget);
        var full = StylePrefix + AiRedactor.Redact(prompt);
        try
        {
            var (data, model, input, output) = await openAi.GenerateImageAsync(full.Length <= 4000 ? full : full[..4000], ct);
            if (usage is not null)
                await usage.WriteAsync(AiPurposes.MarketingImage, AiOptions.OpenAi, model, input, output, true, null, null, ct);
            return new GeneratedImage(data, IsSample: false, Provider: AiOptions.OpenAi);
        }
        catch (ImageGenerationException ex)
        {
            if (usage is not null)
                await usage.WriteAsync(AiPurposes.MarketingImage, AiOptions.OpenAi, options.OpenAiImageModel, 0, 0, false,
                    ex.Message, null, ct);
            throw;
        }
    }
}

public sealed class NotConfiguredImageGenerator(string message, IReadOnlyList<string>? missing = null) : IImageGenerator
{
    public bool IsConfigured => false;
    public IReadOnlyList<string> MissingSettings { get; } = missing ?? [ImageGenerators.ProviderSetting];
    public string Message => message;

    public Task<GeneratedImage> GenerateAsync(string prompt, CancellationToken ct) =>
        throw new InvalidOperationException(message);
}

public sealed class SampleImageGenerator : IImageGenerator
{
    public bool IsConfigured => true;
    public IReadOnlyList<string> MissingSettings { get; } = [];
    public string Message => "Sample mode: graphics are striped placeholders for demos, not AI artwork.";

    public Task<GeneratedImage> GenerateAsync(string prompt, CancellationToken ct) =>
        Task.FromResult(new GeneratedImage(MediaRules.SampleImage(prompt), IsSample: true, Provider: "sample"));
}
