using System.Net;
using MaxMind.Db;

namespace Kavanii.BackOffice.Api.Visitors;

/// <summary>The name of the network an IP address belongs to (its ASN owner), or null when it isn't known.</summary>
public interface INetworkLookup
{
    string? Find(IPAddress? ip);
}

/// <summary>
/// Looks IP addresses up in a local IP-to-ASN database file (DB-IP "IP to ASN Lite", CC BY 4.0, or MaxMind GeoLite2-ASN):
/// nothing is sent anywhere and the IP address is never stored. <c>Web:AsnDatabase</c> is the file's path (default
/// <c>data/dbip-asn-lite.mmdb</c> next to the app). Without the file every lookup returns null.
/// </summary>
public sealed class MmdbNetworkLookup : INetworkLookup, IDisposable
{
    public const string PathKey = "Web:AsnDatabase";
    public const string DefaultPath = "data/dbip-asn-lite.mmdb";

    private readonly Reader? reader;

    /// <summary>The database file was found and opened.</summary>
    public bool Loaded => reader is not null;

    public MmdbNetworkLookup(IConfiguration configuration, ILogger<MmdbNetworkLookup> logger)
    {
        var path = configuration[PathKey] is { Length: > 0 } p ? p : DefaultPath;
        if (!Path.IsPathRooted(path)) path = Path.Combine(AppContext.BaseDirectory, path);
        if (!File.Exists(path))
        {
            logger.LogInformation("No IP-to-network database at {Path}: website visits are recorded without a network name.", path);
            return;
        }
        try
        {
            reader = new Reader(path, FileAccessMode.Memory);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The IP-to-network database at {Path} couldn't be read.", path);
        }
    }

    public string? Find(IPAddress? ip)
    {
        if (reader is null || ip is null || !Public(ip)) return null;
        try
        {
            var row = reader.Find<Dictionary<string, object>>(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip);
            return row is not null && row.TryGetValue("autonomous_system_organization", out var name)
                ? NetworkNames.Tidy(name as string)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Private, loopback and link-local addresses have no public network.</summary>
    internal static bool Public(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal) return false;
        if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return true;
        var b = ip.GetAddressBytes();
        return !(b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) ||
                 (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127) || b[0] == 0);
    }

    public void Dispose() => reader?.Dispose();
}

/// <summary>Network owner names as people know them ("TPG Telecom Limited" → "TPG Telecom").</summary>
public static class NetworkNames
{
    private static readonly string[] Endings =
        [" Pty Ltd", " Pty. Ltd.", " Pty Limited", " Limited", " Ltd", " Ltd.", " Inc.", " Inc", " LLC", " Corporation", " Corp."];

    public static string? Tidy(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = name.Trim().TrimEnd(',');
        foreach (var end in Endings)
            if (n.EndsWith(end, StringComparison.OrdinalIgnoreCase) && n.Length > end.Length + 2)
            {
                n = n[..^end.Length].TrimEnd(',', ' ');
                break;
            }
        return n.Length <= 120 ? n : n[..120];
    }
}
