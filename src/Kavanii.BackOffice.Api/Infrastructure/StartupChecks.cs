using System.Net;
using System.Security.Cryptography.X509Certificates;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.HttpOverrides;

namespace Kavanii.BackOffice.Api.Infrastructure;

/// <summary>
/// Which proxies may set X-Forwarded-For/-Proto: <c>ForwardedHeaders:KnownNetworks</c> (CIDRs) and
/// <c>ForwardedHeaders:KnownProxies</c> (IPs), comma separated. They're added to the defaults (loopback only); the lists
/// are never cleared, so an unknown caller can't choose its own IP.
/// </summary>
public static class ForwardedHeadersSetup
{
    public static void Configure(ForwardedHeadersOptions options, IConfiguration configuration)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        foreach (var network in ParseNetworks(configuration[ConfigKeys.ForwardedKnownNetworks]))
            options.KnownIPNetworks.Add(network);
        foreach (var proxy in ParseProxies(configuration[ConfigKeys.ForwardedKnownProxies]))
            options.KnownProxies.Add(proxy);
    }

    /// <summary>"10.0.0.0/8, 172.16.0.0/12" to networks. A bad entry stops the app starting (rather than trusting less than meant).</summary>
    public static List<System.Net.IPNetwork> ParseNetworks(string? value) =>
        Split(value).Select(v => System.Net.IPNetwork.TryParse(v, out var n)
            ? n
            : throw new InvalidOperationException(
                $"{ConfigKeys.ForwardedKnownNetworks} has an entry that isn't a network in CIDR form (for example 10.0.0.0/8): \"{v}\".")).ToList();

    /// <summary>"10.0.0.5, 10.0.0.6" to addresses. A bad entry stops the app starting.</summary>
    public static List<IPAddress> ParseProxies(string? value) =>
        Split(value).Select(v => IPAddress.TryParse(v, out var ip)
            ? ip
            : throw new InvalidOperationException(
                $"{ConfigKeys.ForwardedKnownProxies} has an entry that isn't an IP address: \"{v}\".")).ToList();

    private static IEnumerable<string> Split(string? value) =>
        (value ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// <c>ForwardedHeaders:TrustVercel</c> (set in Dockerfile.vercel): the app is reachable only through Vercel's edge, whose
/// proxy addresses aren't published, so the known-proxy list can't name them. Vercel overwrites
/// <c>x-vercel-forwarded-for</c> / <c>x-real-ip</c> itself (a visitor can't set them), so with this on the caller's IP comes
/// from there. Per-IP rate limits then see visitors rather than Vercel. Never turn it on for a host reachable directly.
/// </summary>
public sealed class VercelClientIpMiddleware(RequestDelegate next)
{
    public const string TrustKey = "ForwardedHeaders:TrustVercel";

    public static bool Trusted(IConfiguration configuration) => configuration.GetValue(TrustKey, false);

    public Task InvokeAsync(HttpContext context, IConfiguration configuration)
    {
        if (Trusted(configuration) && ClientIp(context.Request.Headers) is { } ip)
            context.Connection.RemoteIpAddress = ip;
        return next(context);
    }

    /// <summary>The first address in x-vercel-forwarded-for, else x-real-ip. Null when neither parses.</summary>
    public static IPAddress? ClientIp(IHeaderDictionary headers)
    {
        foreach (var name in new[] { "x-vercel-forwarded-for", "x-real-ip" })
        {
            var first = headers[name].ToString().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();
            if (first is not null && IPAddress.TryParse(first, out var ip)) return ip;
        }
        return null;
    }
}

/// <summary>
/// Data Protection keys encrypted at rest with a certificate: a .pfx file (<c>DataProtection:CertificatePath</c>) or, on
/// hosts with no files of their own such as Vercel, the .pfx as base64 (<c>DataProtection:CertificateBase64</c>).
/// </summary>
public static class DataProtectionCertificate
{
    /// <summary>The certificate (with its private key), or null when neither setting is given.</summary>
    public static X509Certificate2? Load(IConfiguration configuration, IHostEnvironment env)
    {
        var base64 = configuration[ConfigKeys.DataProtectionCertificateBase64];
        if (!string.IsNullOrWhiteSpace(base64))
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(base64.Trim()); }
            catch (FormatException)
            {
                throw new InvalidOperationException($"{ConfigKeys.DataProtectionCertificateBase64} isn't valid base64.");
            }
            var fromSetting = X509CertificateLoader.LoadPkcs12(bytes,
                configuration[ConfigKeys.DataProtectionCertificatePassword], X509KeyStorageFlags.EphemeralKeySet);
            if (!fromSetting.HasPrivateKey)
                throw new InvalidOperationException($"The {ConfigKeys.DataProtectionCertificateBase64} certificate has no private key.");
            return fromSetting;
        }

        var path = configuration[ConfigKeys.DataProtectionCertificatePath];
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!Path.IsPathRooted(path)) path = Path.Combine(env.ContentRootPath, path);
        if (!File.Exists(path))
            throw new InvalidOperationException($"{ConfigKeys.DataProtectionCertificatePath} points to a file that doesn't exist.");

        var certificate = X509CertificateLoader.LoadPkcs12FromFile(path,
            configuration[ConfigKeys.DataProtectionCertificatePassword], X509KeyStorageFlags.EphemeralKeySet);
        if (!certificate.HasPrivateKey)
            throw new InvalidOperationException($"The {ConfigKeys.DataProtectionCertificatePath} certificate has no private key.");
        return certificate;
    }
}

/// <summary>Settings that are fine on a developer's machine but not on a real server. Logged at startup; never fatal.</summary>
public static class StartupWarnings
{
    public static List<string> For(IConfiguration configuration, IHostEnvironment env)
    {
        var warnings = new List<string>();
        // D15: say so when the AI region list names regions outside Australia (they're ignored) or Bedrock is set to one.
        var ai = new Ai.AiOptions(configuration);
        if (ai.IgnoredRegions.Count > 0)
            warnings.Add($"{Ai.AiOptions.AllowedRegionsKey} lists {string.Join(", ", ai.IgnoredRegions)}, which is outside " +
                         "Australia, so it is ignored. Customer, financial and support data only goes to Australian regions.");
        if (ai.BedrockEnabled && !ai.RegionAllowed(ai.BedrockRegion))
            warnings.Add($"Ai:Bedrock:Region is {ai.BedrockRegion}, which isn't an allowed Australian region, so features " +
                         "that use customer, financial or support information won't use AI.");
        if (env.IsDevelopment()) return warnings;

        if (string.IsNullOrWhiteSpace(configuration[ConfigKeys.ForwardedKnownNetworks]) &&
            string.IsNullOrWhiteSpace(configuration[ConfigKeys.ForwardedKnownProxies]))
            warnings.Add($"Neither {ConfigKeys.ForwardedKnownNetworks} nor {ConfigKeys.ForwardedKnownProxies} is set. " +
                         "Behind a load balancer, forwarded headers are ignored, so rate limits and the audit log see the " +
                         "proxy's IP for every caller.");

        if (string.IsNullOrWhiteSpace(configuration[ConfigKeys.DataProtectionCertificatePath]) &&
            string.IsNullOrWhiteSpace(configuration[ConfigKeys.DataProtectionCertificateBase64]))
            warnings.Add($"Neither {ConfigKeys.DataProtectionCertificatePath} nor {ConfigKeys.DataProtectionCertificateBase64} " +
                         "is set, so Data Protection keys (MFA tokens and stored MFA secrets) are kept unencrypted " +
                         (DataProtectionStore.UsesDatabase(configuration) ? "in the database." : "on disk."));

        if (!env.IsEnvironment("Testing") && string.IsNullOrWhiteSpace(configuration[ConfigKeys.SmtpHost]))
            warnings.Add($"{ConfigKeys.SmtpHost} is not set, so support replies are only logged and never emailed.");

        return warnings;
    }
}

/// <summary>Where Data Protection keys live: a folder (the default) or, with DataProtection:Store = "Database", the database.</summary>
public static class DataProtectionStore
{
    public static bool UsesDatabase(IConfiguration configuration)
    {
        var store = configuration[ConfigKeys.DataProtectionStore];
        if (string.IsNullOrWhiteSpace(store) || store.Equals("Folder", StringComparison.OrdinalIgnoreCase)) return false;
        if (store.Equals("Database", StringComparison.OrdinalIgnoreCase)) return true;
        throw new InvalidOperationException($"{ConfigKeys.DataProtectionStore} must be Folder or Database.");
    }
}
