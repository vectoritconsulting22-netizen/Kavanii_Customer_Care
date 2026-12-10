using System.Text;
using System.Text.Json.Nodes;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>Reading a file and writing several in one change (the website chat's loader and layout).</summary>
public sealed partial class WebsitePublisher
{
    /// <summary>A text file on the branch, or null when it isn't there.</summary>
    public async Task<string?> ReadFileAsync(WebsiteSettings s, string path, CancellationToken ct)
    {
        if (!s.Configured) throw new WebsitePublishException("The website isn't connected.");
        using var client = Client(s);
        var encodedPath = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        var file = await SendAsync(client, HttpMethod.Get,
            $"repos/{s.Repository}/contents/{encodedPath}?ref={Uri.EscapeDataString(s.Branch)}", null, ct, allowNotFound: true);
        if (file?["content"]?.GetValue<string>() is not { } content) return null;
        return Encoding.UTF8.GetString(Convert.FromBase64String(content.Replace("\n", "")));
    }

    /// <summary>Writes several files in one go: straight to the branch, or on one new branch with one pull request.</summary>
    public async Task<WebsitePublishResult> PublishFilesAsync(WebsiteSettings s, IReadOnlyList<(string Path, byte[] Data)> files,
        string message, string branchHint, CancellationToken ct)
    {
        if (!s.Configured) throw new WebsitePublishException("The website isn't connected. Add " + string.Join(" and ", s.Missing()) + " in Admin → Settings.");
        using var client = Client(s);
        var branch = s.Branch;
        if (s.Mode == WebsiteModes.PullRequest)
        {
            var baseSha = (await SendAsync(client, HttpMethod.Get, $"repos/{s.Repository}/git/ref/heads/{Uri.EscapeDataString(s.Branch)}", null, ct))!
                ["object"]!["sha"]!.GetValue<string>();
            branch = $"backoffice/{Slug(branchHint)}-{DateTime.UtcNow:yyyyMMddHHmmss}";
            await SendAsync(client, HttpMethod.Post, $"repos/{s.Repository}/git/refs",
                new JsonObject { ["ref"] = $"refs/heads/{branch}", ["sha"] = baseSha }, ct);
        }
        string? commit = null;
        foreach (var (path, data) in files) commit = await PutFileAsync(client, s, branch, path, data, message, ct);
        var first = files[0].Path;
        if (s.Mode != WebsiteModes.PullRequest)
            return new WebsitePublishResult(first, s.SiteUrl, commit ?? $"https://github.com/{s.Repository}/commits/{s.Branch}", false);
        var pr = await SendAsync(client, HttpMethod.Post, $"repos/{s.Repository}/pulls", new JsonObject
        {
            ["title"] = message, ["head"] = branch, ["base"] = s.Branch,
            ["body"] = "Adds the Kavanii website chat. Set up in the Kavanii Back Office (Support > Website chat). Merge to publish.",
        }, ct);
        return new WebsitePublishResult(first, s.SiteUrl, pr!["html_url"]!.GetValue<string>(), true);
    }
}
