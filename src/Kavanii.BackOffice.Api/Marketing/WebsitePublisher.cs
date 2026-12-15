using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Website settings (<c>Website:*</c>), read on every use so values saved in Admin → Settings apply at once. The website
/// is a GitHub repository that redeploys itself on a push (Vercel, Netlify, GitHub Pages...).
/// </summary>
public sealed partial class WebsiteSettings
{
    public string? Token { get; init; }

    /// <summary>owner/name.</summary>
    public string? Repository { get; init; }

    public string Branch { get; init; } = "main";

    /// <summary><c>commit</c> (straight to the branch, goes live on the next deploy) or <c>pull-request</c> (someone merges it).</summary>
    public string Mode { get; init; } = WebsiteModes.Commit;

    public string BlogPath { get; init; } = "content/blog";
    public string PagesPath { get; init; } = "content/pages";
    public string ImagesPath { get; init; } = "public/images/marketing";

    /// <summary>How the site serves the images folder, for example <c>/images/marketing</c>.</summary>
    public string ImagesUrl { get; init; } = "/images/marketing";

    /// <summary>The public site, for the "published at" links, for example https://kavanii.com.au.</summary>
    public string? SiteUrl { get; init; }

    public string BlogUrlPrefix { get; init; } = "/blog";
    public string PagesUrlPrefix { get; init; } = "";

    /// <summary>Publish approved blog posts and landing pages without anyone pressing Publish.</summary>
    public bool AutoPublish { get; init; }

    /// <summary>Put JSON-LD (schema.org) in the front matter of studio pages. On unless <c>Website:Schema</c> is false.</summary>
    public bool SchemaEnabled { get; init; } = true;

    /// <summary>A real monthly price in AUD for the SoftwareApplication offer. Null = no offer in the schema.</summary>
    public decimal? PriceAud { get; init; }

    public string ApiBaseUrl { get; init; } = "https://api.github.com";

    public bool Configured => Token is not null && Repository is not null && RepositoryPattern().IsMatch(Repository);

    public IReadOnlyList<string> Missing()
    {
        var missing = new List<string>();
        if (Token is null) missing.Add("Website:GitHub:Token");
        if (Repository is null || !RepositoryPattern().IsMatch(Repository)) missing.Add("Website:GitHub:Repository (owner/name)");
        return missing;
    }

    public static WebsiteSettings From(IConfiguration c) => new()
    {
        Token = V(c, "Website:GitHub:Token"),
        Repository = V(c, "Website:GitHub:Repository")?.Trim('/'),
        Branch = V(c, "Website:GitHub:Branch") ?? "main",
        Mode = V(c, "Website:GitHub:Mode")?.ToLowerInvariant() == WebsiteModes.PullRequest ? WebsiteModes.PullRequest : WebsiteModes.Commit,
        BlogPath = Folder(V(c, "Website:BlogPath")) ?? "content/blog",
        PagesPath = Folder(V(c, "Website:PagesPath")) ?? "content/pages",
        ImagesPath = Folder(V(c, "Website:ImagesPath")) ?? "public/images/marketing",
        ImagesUrl = "/" + (Folder(V(c, "Website:ImagesUrl")) ?? "images/marketing"),
        SiteUrl = V(c, "Website:SiteUrl")?.TrimEnd('/'),
        BlogUrlPrefix = UrlPrefix(V(c, "Website:BlogUrlPrefix"), "/blog"),
        PagesUrlPrefix = UrlPrefix(V(c, "Website:PagesUrlPrefix"), ""),
        AutoPublish = bool.TryParse(V(c, "Website:AutoPublish"), out var auto) && auto,
        SchemaEnabled = !(bool.TryParse(V(c, "Website:Schema"), out var schema) && !schema),
        PriceAud = decimal.TryParse(V(c, "Website:PriceAud"), NumberStyles.Number, CultureInfo.InvariantCulture, out var price) && price > 0
            ? price : null,
        ApiBaseUrl = V(c, "Website:GitHub:ApiBaseUrl")?.TrimEnd('/') ?? "https://api.github.com",
    };

    private static string? V(IConfiguration c, string key) => string.IsNullOrWhiteSpace(c[key]) ? null : c[key]!.Trim();

    /// <summary>A repository folder: no leading or trailing slash, no "..".</summary>
    internal static string? Folder(string? value)
    {
        if (value is null) return null;
        var f = value.Replace('\\', '/').Trim('/');
        return f.Length == 0 || f.Split('/').Any(p => p is "" or "." or "..") ? null : f;
    }

    private static string UrlPrefix(string? value, string fallback) =>
        value is null ? fallback : Folder(value) is { } f ? "/" + f : "";

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")]
    private static partial Regex RepositoryPattern();
}

public static class WebsiteModes
{
    public const string Commit = "commit";
    public const string PullRequest = "pull-request";
}

/// <summary>A blog post or page to put on the website.</summary>
public sealed record WebsiteDocument(string Kind, string Title, string? Description, string? Keyword, string Body,
    DateTime Date, string? Author, WebsiteImage? Image, string? SlugHint = null, WebsiteSchemaInfo? SchemaInfo = null);

public sealed record WebsiteImage(byte[] Data, string Extension, string? AltText);

/// <param name="Url">Where it will be live (site address + path), when the site address is set.</param>
/// <param name="ChangeUrl">The commit or pull request on GitHub.</param>
public sealed record WebsitePublishResult(string Path, string? Url, string ChangeUrl, bool PullRequest);

/// <summary>A GitHub problem, in words fit to show staff (never the token).</summary>
public sealed class WebsitePublishException(string message) : Exception(message);

public static class WebsiteDocumentKinds
{
    public const string Blog = "blog";
    public const string Page = "page";
}

/// <summary>
/// Puts blog posts and landing pages on the website through the GitHub contents API: a Markdown file with front matter
/// (title, description, date, keyword, image) plus its graphic, committed to the branch or opened as a pull request.
/// </summary>
public sealed partial class WebsitePublisher(IHttpClientFactory http, ILogger<WebsitePublisher> logger)
{
    public const string HttpClientName = "github";

    public static string Slug(string text)
    {
        var plain = Fold(text.ToLowerInvariant()); // é -> e
        var s = SlugChars().Replace(plain, "-").Trim('-');
        s = Regex.Replace(s, "-{2,}", "-");
        if (s.Length > 80) s = s[..80].TrimEnd('-');
        return s.Length == 0 ? "post" : s;
    }

    // The server runs without ICU, where Normalize can't split é into e + accent, so common accented letters
    // are mapped by hand.
    private const string Accented = "àáâãäåāăąçćčďđèéêëēėęěìíîïīįłñńňòóôõöøōőŕřśšşťţùúûüūůűųýÿźżž";
    private const string Plain = "aaaaaaaaacccddeeeeeeeeiiiiiilnnnoooooooorrsssttuuuuuuuuyyzzz";

    private static string Fold(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var i = Accented.IndexOf(c);
            if (i >= 0) sb.Append(Plain[i]);
            else if (c == 'ß') sb.Append("ss");
            else if (c == 'æ') sb.Append("ae");
            else if (c == 'œ') sb.Append("oe");
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>The Markdown file: YAML front matter then the body. Strings are quoted so nothing in them breaks the YAML.</summary>
    public static string Markdown(WebsiteDocument doc, string slug, string? imageUrl, string? schemaJson = null)
    {
        static string Q(string v) => "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ") + "\"";
        var b = new StringBuilder("---\n");
        b.Append("title: ").Append(Q(doc.Title)).Append('\n');
        b.Append("slug: ").Append(Q(slug)).Append('\n');
        b.Append("date: ").Append(doc.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('\n');
        if (doc.Description is { Length: > 0 } d) b.Append("description: ").Append(Q(d)).Append('\n');
        if (doc.Keyword is { Length: > 0 } k) b.Append("keyword: ").Append(Q(k)).Append('\n');
        if (doc.Author is { Length: > 0 } a) b.Append("author: ").Append(Q(a)).Append('\n');
        if (imageUrl is not null)
        {
            b.Append("image: ").Append(Q(imageUrl)).Append('\n');
            if (doc.Image?.AltText is { Length: > 0 } alt) b.Append("imageAlt: ").Append(Q(alt)).Append('\n');
        }
        // JSON-LD as a one-line JSON value (valid YAML): the site reads it as an object and prints it in a script tag.
        if (schemaJson is not null) b.Append("schema: ").Append(schemaJson).Append('\n');
        b.Append("source: \"Kavanii Back Office\"\n---\n\n");
        b.Append(doc.Body.Replace("\r\n", "\n").Trim()).Append('\n');
        return b.ToString();
    }

    public async Task<WebsitePublishResult> PublishAsync(WebsiteSettings s, WebsiteDocument doc, CancellationToken ct)
    {
        if (!s.Configured) throw new WebsitePublishException("The website isn't connected. Add " + string.Join(" and ", s.Missing()) + " in Admin → Settings.");
        var slug = Slug(doc.SlugHint ?? doc.Title);
        var folder = doc.Kind == WebsiteDocumentKinds.Page ? s.PagesPath : s.BlogPath;
        var path = $"{folder}/{slug}.md";
        string? imagePath = null, imageUrl = null;
        if (doc.Image is { } img)
        {
            imagePath = $"{s.ImagesPath}/{slug}.{img.Extension}";
            imageUrl = $"{s.ImagesUrl}/{slug}.{img.Extension}";
        }
        var markdown = Encoding.UTF8.GetBytes(Markdown(doc, slug, imageUrl, WebsiteSchema.Generate(doc, s).Json));
        var message = $"{(doc.Kind == WebsiteDocumentKinds.Page ? "Page" : "Blog")}: {doc.Title} (from Kavanii Back Office)";

        using var client = Client(s);
        var branch = s.Branch;
        if (s.Mode == WebsiteModes.PullRequest)
        {
            var baseSha = (await SendAsync(client, HttpMethod.Get, $"repos/{s.Repository}/git/ref/heads/{Uri.EscapeDataString(s.Branch)}", null, ct))!
                ["object"]!["sha"]!.GetValue<string>();
            branch = $"backoffice/{slug}-{DateTime.UtcNow:yyyyMMddHHmmss}";
            await SendAsync(client, HttpMethod.Post, $"repos/{s.Repository}/git/refs",
                new JsonObject { ["ref"] = $"refs/heads/{branch}", ["sha"] = baseSha }, ct);
        }

        if (imagePath is not null) await PutFileAsync(client, s, branch, imagePath, doc.Image!.Data, message, ct);
        var commit = await PutFileAsync(client, s, branch, path, markdown, message, ct);
        var url = s.SiteUrl is null ? null
            : $"{s.SiteUrl}{(doc.Kind == WebsiteDocumentKinds.Page ? s.PagesUrlPrefix : s.BlogUrlPrefix)}/{slug}";

        if (s.Mode != WebsiteModes.PullRequest)
            return new WebsitePublishResult(path, url, commit ?? $"https://github.com/{s.Repository}/blob/{s.Branch}/{path}", false);

        var pr = await SendAsync(client, HttpMethod.Post, $"repos/{s.Repository}/pulls", new JsonObject
        {
            ["title"] = message,
            ["head"] = branch,
            ["base"] = s.Branch,
            ["body"] = $"Approved in the Kavanii Back Office. Merge to publish{(url is null ? "" : $" at {url}")}.",
        }, ct);
        return new WebsitePublishResult(path, url, pr!["html_url"]!.GetValue<string>(), true);
    }

    /// <summary>Checks the token can see the repository and branch. Returns a sentence for the settings screen.</summary>
    public async Task<string> TestAsync(WebsiteSettings s, CancellationToken ct)
    {
        if (!s.Configured) throw new WebsitePublishException("Add " + string.Join(" and ", s.Missing()) + ".");
        using var client = Client(s);
        var repo = await SendAsync(client, HttpMethod.Get, $"repos/{s.Repository}", null, ct);
        await SendAsync(client, HttpMethod.Get, $"repos/{s.Repository}/branches/{Uri.EscapeDataString(s.Branch)}", null, ct);
        var canPush = repo?["permissions"]?["push"]?.GetValue<bool>() ?? false;
        if (!canPush) throw new WebsitePublishException($"The token can read {s.Repository} but can't write to it. Give it Contents (and Pull requests) write access.");
        return $"Connected to {s.Repository} (branch {s.Branch}). Posts go {(s.Mode == WebsiteModes.PullRequest ? "in as pull requests" : "straight to the branch")}.";
    }

    /// <summary>The file names in a repository folder on the site's branch (empty when the folder doesn't exist).</summary>
    public async Task<IReadOnlyList<string>> ListFolderAsync(WebsiteSettings s, string folder, CancellationToken ct)
    {
        if (!s.Configured) throw new WebsitePublishException("Add " + string.Join(" and ", s.Missing()) + ".");
        using var client = Client(s);
        var encoded = string.Join('/', folder.Split('/').Select(Uri.EscapeDataString));
        var list = await SendAsync(client, HttpMethod.Get,
            $"repos/{s.Repository}/contents/{encoded}?ref={Uri.EscapeDataString(s.Branch)}", null, ct, allowNotFound: true);
        return list is JsonArray array
            ? array.Where(n => n?["type"]?.GetValue<string>() == "file").Select(n => n!["name"]!.GetValue<string>()).ToList()
            : [];
    }

    /// <summary>Creates or replaces a file. Returns the commit's web address.</summary>
    private async Task<string?> PutFileAsync(HttpClient client, WebsiteSettings s, string branch, string path, byte[] data,
        string message, CancellationToken ct)
    {
        var encodedPath = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        var existing = await SendAsync(client, HttpMethod.Get,
            $"repos/{s.Repository}/contents/{encodedPath}?ref={Uri.EscapeDataString(branch)}", null, ct, allowNotFound: true);
        var sha = existing?["sha"]?.GetValue<string>();

        var body = new JsonObject { ["message"] = message, ["content"] = Convert.ToBase64String(data), ["branch"] = branch };
        if (sha is not null) body["sha"] = sha;
        var result = await SendAsync(client, HttpMethod.Put, $"repos/{s.Repository}/contents/{encodedPath}", body, ct);
        return result?["commit"]?["html_url"]?.GetValue<string>();
    }

    private HttpClient Client(WebsiteSettings s)
    {
        var client = http.CreateClient(HttpClientName);
        client.BaseAddress = new Uri(s.ApiBaseUrl + "/");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", s.Token);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Kavanii-BackOffice");
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    private async Task<JsonNode?> SendAsync(HttpClient client, HttpMethod method, string url, JsonObject? body, CancellationToken ct,
        bool allowNotFound = false)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try { response = await client.SendAsync(request, ct); }
        catch (HttpRequestException) { throw new WebsitePublishException("Couldn't reach GitHub. Try again shortly."); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new WebsitePublishException("GitHub took too long to answer."); }
        using (response)
        {
            if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound) return null;
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode) return text.Length == 0 ? null : JsonNode.Parse(text);
            logger.LogWarning("GitHub {Method} answered {Status}", method, (int)response.StatusCode);
            throw new WebsitePublishException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "GitHub refused the token. Check Website:GitHub:Token (it may have expired).",
                HttpStatusCode.Forbidden => "The GitHub token isn't allowed to do that. Give it Contents (and Pull requests) write access to the repository.",
                HttpStatusCode.NotFound => "GitHub couldn't find the repository, branch or file. Check the repository (owner/name) and branch, and that the token can see it.",
                HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity => "GitHub didn't accept the change (the branch may have moved or be protected). Try again, or use pull requests.",
                _ => $"GitHub answered {(int)response.StatusCode}. Try again shortly.",
            });
        }
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex SlugChars();
}
