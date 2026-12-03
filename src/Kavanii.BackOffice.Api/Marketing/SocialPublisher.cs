using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// LinkedIn (organization page) and Meta (Facebook Page, Instagram Business) settings. Read on every use, so values saved
/// in Admin → Settings apply straight away. Without them, studio posting for that channel stays simulated.
/// </summary>
public sealed class SocialSettings
{
    public string? LinkedInToken { get; init; }

    /// <summary>The organization's numeric id (from its admin page address), or a full urn:li:organization:… value.</summary>
    public string? LinkedInOrganizationId { get; init; }

    /// <summary>The LinkedIn-Version header (yyyyMM). LinkedIn retires versions about a year after release.</summary>
    public string LinkedInVersion { get; init; } = DefaultLinkedInVersion;

    public string? MetaPageToken { get; init; }
    public string? FacebookPageId { get; init; }
    public string? InstagramAccountId { get; init; }
    public string GraphVersion { get; init; } = DefaultGraphVersion;

    /// <summary>The Back Office's public address. Instagram fetches post images from a signed link here.</summary>
    public string? PublicBaseUrl { get; init; }

    public const string DefaultLinkedInVersion = "202411";
    public const string DefaultGraphVersion = "v21.0";
    public const string LinkedInApi = "https://api.linkedin.com/rest/";
    public const string GraphApi = "https://graph.facebook.com/";

    public bool LinkedIn => LinkedInToken is not null && LinkedInOrganizationId is not null;
    public bool Facebook => MetaPageToken is not null && FacebookPageId is not null;
    public bool Instagram => MetaPageToken is not null && InstagramAccountId is not null;

    public string OrganizationUrn => LinkedInOrganizationId!.StartsWith("urn:li:", StringComparison.Ordinal)
        ? LinkedInOrganizationId
        : "urn:li:organization:" + LinkedInOrganizationId;

    public string Graph => GraphApi + GraphVersion + "/";

    public bool Configured(string channel) => channel switch
    {
        StudioChannels.LinkedIn => LinkedIn,
        StudioChannels.Facebook => Facebook,
        StudioChannels.Instagram => Instagram,
        _ => false,
    };

    public IReadOnlyList<string> Missing(string channel)
    {
        var missing = new List<string>();
        switch (channel)
        {
            case StudioChannels.LinkedIn:
                if (LinkedInToken is null) missing.Add("LinkedIn:AccessToken");
                if (LinkedInOrganizationId is null) missing.Add("LinkedIn:OrganizationId");
                break;
            case StudioChannels.Facebook:
                if (MetaPageToken is null) missing.Add("Meta:PageAccessToken");
                if (FacebookPageId is null) missing.Add("Meta:PageId");
                break;
            case StudioChannels.Instagram:
                if (MetaPageToken is null) missing.Add("Meta:PageAccessToken");
                if (InstagramAccountId is null) missing.Add("Meta:InstagramAccountId");
                break;
        }
        return missing;
    }

    public static SocialSettings From(IConfiguration c) => new()
    {
        LinkedInToken = V(c, "LinkedIn:AccessToken"),
        LinkedInOrganizationId = V(c, "LinkedIn:OrganizationId"),
        LinkedInVersion = V(c, "LinkedIn:ApiVersion") is { } v && Regex.IsMatch(v, @"^\d{6}$") ? v : DefaultLinkedInVersion,
        MetaPageToken = V(c, "Meta:PageAccessToken"),
        FacebookPageId = V(c, "Meta:PageId"),
        InstagramAccountId = V(c, "Meta:InstagramAccountId"),
        GraphVersion = V(c, "Meta:GraphVersion") is { } g && Regex.IsMatch(g, @"^v\d+\.\d+$") ? g : DefaultGraphVersion,
        PublicBaseUrl = V(c, "Marketing:PublicBaseUrl")?.TrimEnd('/'),
    };

    private static string? V(IConfiguration c, string key) => string.IsNullOrWhiteSpace(c[key]) ? null : c[key]!.Trim();
}

/// <summary>What goes out: the text, an optional link (shown as a link card when there's no image) and an optional image.</summary>
public sealed record SocialPostContent(string Text, string? Link, string? Title, SocialImage? Image);

public sealed record SocialImage(Guid Id, byte[] Data, string ContentType, string? AltText);

/// <summary>The platform's id for the post and its public address (when the platform gives one).</summary>
public sealed record SocialPostResult(string PostId, string? Url);

/// <summary>A comment on one of our posts, as the platform gave it.</summary>
public sealed record SocialCommentData(string Id, string? Author, string Text, DateTime? CreatedUtc, bool FromUs);

/// <summary>A platform problem, in words fit to show staff (never the token).</summary>
public sealed class SocialPublishException(string message) : Exception(message);

/// <summary>
/// Posts to a LinkedIn organization page (Posts API, with image upload), a Facebook Page (Graph feed and photos) and an
/// Instagram Business account (media container, then media_publish); reads comments on those posts and sends replies a
/// person wrote. Tokens go in the Authorization header, never in addresses.
/// </summary>
public sealed partial class SocialPublisher(IHttpClientFactory http, IDataProtectionProvider protection,
    ILogger<SocialPublisher> logger)
{
    public const string HttpClientName = "marketing-social";

    /// <summary>The public, signed address Instagram fetches post images from.</summary>
    public const string MediaPath = "/m/social-media";

    private static readonly TimeSpan MediaLinkLifetime = TimeSpan.FromDays(2);

    private ITimeLimitedDataProtector Media => protection.CreateProtector("Kavanii.Marketing.SocialMedia.v1").ToTimeLimitedDataProtector();

    public string MediaToken(Guid imageId) => Media.Protect(imageId.ToString("N"), MediaLinkLifetime);

    public Guid? ReadMediaToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        try { return Guid.TryParseExact(Media.Unprotect(token), "N", out var id) ? id : null; }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    public async Task<SocialPostResult> PublishAsync(SocialSettings s, string channel, SocialPostContent content, CancellationToken ct)
    {
        if (!s.Configured(channel))
            throw new SocialPublishException($"{StudioChannels.Label(channel)} isn't connected. Add {string.Join(" and ", s.Missing(channel))} in Admin → Settings.");
        return channel switch
        {
            StudioChannels.LinkedIn => await LinkedInAsync(s, content, ct),
            StudioChannels.Facebook => await FacebookAsync(s, content, ct),
            StudioChannels.Instagram => await InstagramAsync(s, content, ct),
            _ => throw new SocialPublishException("That channel isn't a social network."),
        };
    }

    // ---------- LinkedIn ----------

    private async Task<SocialPostResult> LinkedInAsync(SocialSettings s, SocialPostContent c, CancellationToken ct)
    {
        var post = new JsonObject
        {
            ["author"] = s.OrganizationUrn,
            ["commentary"] = LinkedInText(c.Text),
            ["visibility"] = "PUBLIC",
            ["distribution"] = new JsonObject
            {
                ["feedDistribution"] = "MAIN_FEED", ["targetEntities"] = new JsonArray(), ["thirdPartyDistributionChannels"] = new JsonArray(),
            },
            ["lifecycleState"] = "PUBLISHED",
            ["isReshareDisabledByAuthor"] = false,
        };
        if (c.Image is { } image)
        {
            var urn = await LinkedInUploadAsync(s, image, ct);
            var media = new JsonObject { ["id"] = urn };
            if (!string.IsNullOrWhiteSpace(image.AltText)) media["altText"] = Cut(image.AltText, 4086);
            post["content"] = new JsonObject { ["media"] = media };
        }
        else if (c.Link is not null)
        {
            var article = new JsonObject { ["source"] = c.Link };
            if (c.Title is not null) article["title"] = Cut(c.Title, 400);
            post["content"] = new JsonObject { ["article"] = article };
        }
        var (_, headers) = await SendAsync(LinkedInRequest(s, HttpMethod.Post, "posts", post), "LinkedIn", ct);
        var id = headers.TryGetValues("x-restli-id", out var ids) ? ids.FirstOrDefault()
            : headers.TryGetValues("x-linkedin-id", out var other) ? other.FirstOrDefault() : null;
        if (string.IsNullOrWhiteSpace(id)) throw new SocialPublishException("LinkedIn accepted the post but didn't say its id. Check the page before posting again.");
        return new SocialPostResult(id, $"https://www.linkedin.com/feed/update/{id}/");
    }

    /// <summary>initializeUpload for the organization, then PUT the bytes to the upload address. Returns the image URN.</summary>
    private async Task<string> LinkedInUploadAsync(SocialSettings s, SocialImage image, CancellationToken ct)
    {
        var init = new JsonObject { ["initializeUploadRequest"] = new JsonObject { ["owner"] = s.OrganizationUrn } };
        var (body, _) = await SendAsync(LinkedInRequest(s, HttpMethod.Post, "images?action=initializeUpload", init), "LinkedIn", ct);
        var uploadUrl = body?["value"]?["uploadUrl"]?.GetValue<string>();
        var urn = body?["value"]?["image"]?.GetValue<string>();
        if (uploadUrl is null || urn is null || !Uri.TryCreate(uploadUrl, UriKind.Absolute, out var upload) || upload.Scheme != Uri.UriSchemeHttps)
            throw new SocialPublishException("LinkedIn didn't give an image upload address.");
        using var put = new HttpRequestMessage(HttpMethod.Put, upload) { Content = new ByteArrayContent(image.Data) };
        put.Content.Headers.ContentType = new MediaTypeHeaderValue(image.ContentType);
        put.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.LinkedInToken);
        await SendAsync(put, "LinkedIn", ct);
        return urn;
    }

    private static HttpRequestMessage LinkedInRequest(SocialSettings s, HttpMethod method, string path, JsonObject? body)
    {
        var request = new HttpRequestMessage(method, SocialSettings.LinkedInApi + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.LinkedInToken);
        request.Headers.Add("LinkedIn-Version", s.LinkedInVersion);
        request.Headers.Add("X-Restli-Protocol-Version", "2.0.0");
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return request;
    }

    /// <summary>
    /// LinkedIn's "little text" format: reserved characters are escaped, and #words become hashtag templates so they
    /// still link. Anything else is sent as typed.
    /// </summary>
    public static string LinkedInText(string text)
    {
        var b = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var m = HashtagAt().Match(text, i);
            if (m.Success && m.Index == i && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))
            {
                b.Append("{hashtag|\\#|").Append(m.Groups[1].Value).Append('}');
                i += m.Length;
                continue;
            }
            var ch = text[i];
            if (@"\|{}@[]()<>#*_~".Contains(ch)) b.Append('\\');
            b.Append(ch);
            i++;
        }
        return b.ToString();
    }

    [GeneratedRegex(@"\G#([\p{L}\p{N}_]+)")]
    private static partial Regex HashtagAt();

    // ---------- Facebook ----------

    private async Task<SocialPostResult> FacebookAsync(SocialSettings s, SocialPostContent c, CancellationToken ct)
    {
        JsonNode? body;
        if (c.Image is { } image)
        {
            // A photo post: the link goes in the caption (photo posts have no link card).
            var caption = c.Link is null || c.Text.Contains(c.Link, StringComparison.Ordinal) ? c.Text : c.Text + "\n\n" + c.Link;
            var form = new MultipartFormDataContent
            {
                { new StringContent(caption), "caption" },
                { new StringContent("true"), "published" },
            };
            var file = new ByteArrayContent(image.Data);
            file.Headers.ContentType = new MediaTypeHeaderValue(image.ContentType);
            form.Add(file, "source", "image" + Extension(image.ContentType));
            (body, _) = await SendAsync(GraphRequest(s, HttpMethod.Post, $"{Seg(s.FacebookPageId!)}/photos", form), "Facebook", ct);
        }
        else
        {
            var fields = new Dictionary<string, string> { ["message"] = c.Text };
            if (c.Link is not null) fields["link"] = c.Link;
            (body, _) = await SendAsync(GraphRequest(s, HttpMethod.Post, $"{Seg(s.FacebookPageId!)}/feed", new FormUrlEncodedContent(fields)), "Facebook", ct);
        }
        // Photos answer {id (photo), post_id}; feed posts answer {id: "pageid_postid"}.
        var id = Str(body, "post_id") ?? Str(body, "id");
        if (id is null) throw new SocialPublishException("Facebook accepted the post but didn't say its id. Check the Page before posting again.");
        return new SocialPostResult(id, $"https://www.facebook.com/{id}");
    }

    // ---------- Instagram ----------

    private async Task<SocialPostResult> InstagramAsync(SocialSettings s, SocialPostContent c, CancellationToken ct)
    {
        if (c.Image is not { } image) throw new SocialPublishException("Instagram posts need an image.");
        if (s.PublicBaseUrl is null || !s.PublicBaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new SocialPublishException("Instagram fetches the image from the Back Office, so it needs Marketing:PublicBaseUrl (an https address) in Admin → Settings.");
        if (image.ContentType != "image/jpeg")
            logger.LogInformation("Instagram image is {Type}; Instagram documents JPEG for feed images", image.ContentType);
        var imageUrl = $"{s.PublicBaseUrl}{MediaPath}/{Uri.EscapeDataString(MediaToken(image.Id))}";
        var ig = Seg(s.InstagramAccountId!);
        var (container, _) = await SendAsync(GraphRequest(s, HttpMethod.Post, $"{ig}/media",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["image_url"] = imageUrl, ["caption"] = c.Text })), "Instagram", ct);
        var creation = Str(container, "id") ?? throw new SocialPublishException("Instagram didn't create the post container.");
        var (published, _) = await SendAsync(GraphRequest(s, HttpMethod.Post, $"{ig}/media_publish",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["creation_id"] = creation })), "Instagram", ct);
        var mediaId = Str(published, "id") ?? throw new SocialPublishException("Instagram didn't publish the post. Check the account before trying again.");
        string? permalink = null;
        try
        {
            var (info, _) = await SendAsync(GraphRequest(s, HttpMethod.Get, $"{Seg(mediaId)}?fields=permalink", null), "Instagram", ct);
            permalink = Str(info, "permalink");
        }
        catch (SocialPublishException) { /* posted; the address is a nicety */ }
        return new SocialPostResult(mediaId, permalink);
    }

    private static HttpRequestMessage GraphRequest(SocialSettings s, HttpMethod method, string path, HttpContent? content)
    {
        var request = new HttpRequestMessage(method, s.Graph + path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.MetaPageToken);
        return request;
    }

    // ---------- Comments and replies ----------

    /// <summary>Recent comments on one of our posts (newest platforms' first page only; this is an inbox, not an archive).</summary>
    public async Task<IReadOnlyList<SocialCommentData>> CommentsAsync(SocialSettings s, string channel, string postId, CancellationToken ct)
    {
        var list = new List<SocialCommentData>();
        switch (channel)
        {
            case StudioChannels.LinkedIn:
            {
                var (body, _) = await SendAsync(LinkedInRequest(s, HttpMethod.Get,
                    $"socialActions/{Uri.EscapeDataString(postId)}/comments?count=50", null), "LinkedIn", ct);
                foreach (var e in Items(body, "elements"))
                {
                    var id = Str(e, "$URN") ?? Str(e, "commentUrn") ?? Str(e, "id");
                    var text = e?["message"]?["text"]?.GetValue<string>();
                    if (id is null || text is null) continue;
                    var actor = Str(e, "actor");
                    var created = e?["created"]?["time"] is JsonValue t && t.TryGetValue<long>(out var ms)
                        ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime : (DateTime?)null;
                    // LinkedIn gives a member URN, not a name; we don't look people up.
                    list.Add(new SocialCommentData(id, actor == s.OrganizationUrn ? "Our page" : "LinkedIn member", text, created,
                        actor == s.OrganizationUrn));
                }
                break;
            }
            case StudioChannels.Facebook:
            {
                var (body, _) = await SendAsync(GraphRequest(s, HttpMethod.Get,
                    $"{Seg(postId)}/comments?fields=id,message,from,created_time&order=reverse_chronological&limit=50", null), "Facebook", ct);
                foreach (var e in Items(body, "data"))
                {
                    var id = Str(e, "id");
                    var text = Str(e, "message");
                    if (id is null || text is null) continue;
                    var fromId = e?["from"]?["id"]?.GetValue<string>();
                    list.Add(new SocialCommentData(id, e?["from"]?["name"]?.GetValue<string>() ?? "Facebook user", text,
                        Date(Str(e, "created_time")), fromId is not null && fromId == s.FacebookPageId));
                }
                break;
            }
            case StudioChannels.Instagram:
            {
                var (body, _) = await SendAsync(GraphRequest(s, HttpMethod.Get,
                    $"{Seg(postId)}/comments?fields=id,text,username,timestamp&limit=50", null), "Instagram", ct);
                foreach (var e in Items(body, "data"))
                {
                    var id = Str(e, "id");
                    var text = Str(e, "text");
                    if (id is null || text is null) continue;
                    list.Add(new SocialCommentData(id, Str(e, "username") ?? "Instagram user", text, Date(Str(e, "timestamp")), false));
                }
                break;
            }
        }
        return list;
    }

    /// <summary>Sends a reply a person wrote and approved. Returns the reply's id when the platform gives one.</summary>
    public async Task<string?> ReplyAsync(SocialSettings s, string channel, string postId, string commentId, string text, CancellationToken ct)
    {
        if (!s.Configured(channel)) throw new SocialPublishException($"{StudioChannels.Label(channel)} isn't connected.");
        switch (channel)
        {
            case StudioChannels.LinkedIn:
            {
                var body = new JsonObject
                {
                    ["actor"] = s.OrganizationUrn, ["object"] = postId, ["parentComment"] = commentId,
                    ["message"] = new JsonObject { ["text"] = text },
                };
                var (result, headers) = await SendAsync(LinkedInRequest(s, HttpMethod.Post,
                    $"socialActions/{Uri.EscapeDataString(commentId)}/comments", body), "LinkedIn", ct);
                return Str(result, "$URN") ?? (headers.TryGetValues("x-restli-id", out var ids) ? ids.FirstOrDefault() : null);
            }
            case StudioChannels.Facebook:
            {
                var (result, _) = await SendAsync(GraphRequest(s, HttpMethod.Post, $"{Seg(commentId)}/comments",
                    new FormUrlEncodedContent(new Dictionary<string, string> { ["message"] = text })), "Facebook", ct);
                return Str(result, "id");
            }
            case StudioChannels.Instagram:
            {
                var (result, _) = await SendAsync(GraphRequest(s, HttpMethod.Post, $"{Seg(commentId)}/replies",
                    new FormUrlEncodedContent(new Dictionary<string, string> { ["message"] = text })), "Instagram", ct);
                return Str(result, "id");
            }
            default:
                throw new SocialPublishException("That channel isn't a social network.");
        }
    }

    // ---------- Connection tests ----------

    /// <summary>Reads the page or account the settings point at. Posts nothing.</summary>
    public async Task<(bool Ok, string Message)> TestAsync(string group, SocialSettings s, CancellationToken ct)
    {
        try
        {
            if (group == "linkedin")
            {
                if (!s.LinkedIn) return (false, "Add " + string.Join(" and ", s.Missing(StudioChannels.LinkedIn)) + " first.");
                var id = s.OrganizationUrn["urn:li:organization:".Length..];
                var (org, _) = await SendAsync(LinkedInRequest(s, HttpMethod.Get, $"organizations/{Uri.EscapeDataString(id)}", null), "LinkedIn", ct);
                var name = Str(org, "localizedName") ?? "the organization";
                return (true, $"Connected to the LinkedIn page {name}. Posting needs the w_organization_social permission and a page admin token.");
            }
            if (!s.Facebook && !s.Instagram)
                return (false, "Add Meta:PageAccessToken and Meta:PageId (and Meta:InstagramAccountId for Instagram) first.");
            var parts = new List<string>();
            if (s.Facebook)
            {
                var (page, _) = await SendAsync(GraphRequest(s, HttpMethod.Get, $"{Seg(s.FacebookPageId!)}?fields=name", null), "Facebook", ct);
                parts.Add($"Facebook Page {Str(page, "name") ?? s.FacebookPageId}");
            }
            if (s.Instagram)
            {
                var (ig, _) = await SendAsync(GraphRequest(s, HttpMethod.Get, $"{Seg(s.InstagramAccountId!)}?fields=username", null), "Instagram", ct);
                parts.Add($"Instagram @{Str(ig, "username") ?? s.InstagramAccountId}");
            }
            var note = s.Instagram && s.PublicBaseUrl is null ? " Instagram posting also needs Marketing:PublicBaseUrl." : "";
            return (true, "Connected to " + string.Join(" and ", parts) + "." + note);
        }
        catch (SocialPublishException ex) { return (false, ex.Message); }
    }

    // ---------- Plumbing ----------

    private async Task<(JsonNode? Body, HttpResponseHeaders Headers)> SendAsync(HttpRequestMessage request, string service, CancellationToken ct)
    {
        using var client = http.CreateClient(HttpClientName);
        HttpResponseMessage response;
        try { response = await client.SendAsync(request, ct); }
        catch (HttpRequestException) { throw new SocialPublishException($"Couldn't reach {service}. Try again shortly."); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new SocialPublishException($"{service} took too long to answer."); }
        finally { request.Dispose(); }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode)
            {
                JsonNode? node = null;
                if (text.Length > 0)
                    try { node = JsonNode.Parse(text); }
                    catch (System.Text.Json.JsonException) { /* upload answers can be empty or not JSON */ }
                return (node, response.Headers);
            }
            logger.LogWarning("{Service} {Method} answered {Status}", service, request.Method, (int)response.StatusCode);
            var detail = PlatformError(text);
            throw new SocialPublishException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => $"{service} refused the token (it may have expired). Update it in Admin → Settings.",
                HttpStatusCode.Forbidden => $"{service} says the token isn't allowed to do that. Check its permissions.{(detail is null ? "" : " " + detail)}",
                HttpStatusCode.TooManyRequests => $"{service} is limiting requests. Try again later.",
                _ => $"{service} answered {(int)response.StatusCode}.{(detail is null ? "" : " " + detail)}",
            });
        }
    }

    /// <summary>The platform's own error sentence (Meta: error.message; LinkedIn: message), trimmed.</summary>
    internal static string? PlatformError(string text)
    {
        try
        {
            var node = JsonNode.Parse(text);
            var message = node?["error"]?["message"]?.GetValue<string>() ?? node?["message"]?.GetValue<string>();
            return message is null ? null : Cut(message.Trim(), 200);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    private static IEnumerable<JsonNode?> Items(JsonNode? body, string name) =>
        body?[name] is JsonArray a ? a : [];

    private static string? Str(JsonNode? node, string name)
    {
        try
        {
            return node?[name] is JsonValue v
                ? v.TryGetValue<string>(out var s) ? s : v.TryGetValue<long>(out var l) ? l.ToString() : null
                : null;
        }
        catch (InvalidOperationException) { return null; }
    }

    private static DateTime? Date(string? value) =>
        DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d.UtcDateTime : null;

    /// <summary>One path segment (ids are digits and underscores; anything else is escaped).</summary>
    private static string Seg(string id) => Uri.EscapeDataString(id);

    private static string Extension(string contentType) => contentType switch
    {
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "image/gif" => ".gif",
        "image/webp" => ".webp",
        _ => "",
    };

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>The Settings screen's "Test connection" for LinkedIn and Meta: reads the page or account, posts nothing.</summary>
public static class SocialConnectionTest
{
    public static Task<(bool Ok, string Message)> RunAsync(string group, IConfiguration config, IHttpClientFactory http, CancellationToken ct) =>
        new SocialPublisher(http, new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<SocialPublisher>.Instance)
            .TestAsync(group, SocialSettings.From(config), ct);
}
