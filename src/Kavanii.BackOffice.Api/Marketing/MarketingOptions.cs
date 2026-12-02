namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Settings for the Marketing module. Keys and secrets are only ever read from configuration (environment variables
/// or a secret store) and are never logged, audited or returned by the API.
/// </summary>
public sealed class MarketingSettings
{
    // ---------- Google (Places, Search Console, GA4) ----------

    /// <summary>Google:PlacesApiKey. Places API (New).</summary>
    public string? PlacesApiKey { get; init; }

    /// <summary>Google:ServiceAccountJson. The whole service account key file (JSON). Used for Search Console and GA4.</summary>
    public string? ServiceAccountJson { get; init; }

    /// <summary>Google:OAuthClientId / OAuthClientSecret / OAuthRefreshToken. Alternative to the service account.</summary>
    public string? OAuthClientId { get; init; }
    public string? OAuthClientSecret { get; init; }
    public string? OAuthRefreshToken { get; init; }

    /// <summary>Google:SearchConsoleSite. Default "sc-domain:kavanii.com.au".</summary>
    public string SearchConsoleSite { get; init; } = "sc-domain:kavanii.com.au";

    /// <summary>Google:Ga4PropertyId, the numeric GA4 property id.</summary>
    public string? Ga4PropertyId { get; init; }

    /// <summary>Google:Ga4TrialEvent. The GA4 event recorded on a trial sign-up. Default "trial_signup".</summary>
    public string Ga4TrialEvent { get; init; } = "trial_signup";

    // ---------- Google Ads ----------
    public string? AdsDeveloperToken { get; init; }
    public string? AdsCustomerId { get; init; }
    public string? AdsLoginCustomerId { get; init; }
    public string? AdsClientId { get; init; }
    public string? AdsClientSecret { get; init; }
    public string? AdsRefreshToken { get; init; }

    /// <summary>GoogleAds:ApiVersion. Google retires versions about a year after release; keep this current. Default v26.</summary>
    public string AdsApiVersion { get; init; } = "v26";

    // ---------- Marketing messages (Spam Act 2003) ----------

    /// <summary>Marketing:SenderName, for example "Kavanii Pty Ltd". Sender identification.</summary>
    public string? SenderName { get; init; }

    /// <summary>Marketing:SenderContact: how to contact the sender (address, ABN, phone or email).</summary>
    public string? SenderContact { get; init; }

    /// <summary>Marketing:PublicBaseUrl: the Back Office's public address, for working unsubscribe links.</summary>
    public string? PublicBaseUrl { get; init; }

    public static MarketingSettings From(IConfiguration c) => new()
    {
        PlacesApiKey = Value(c, "Google:PlacesApiKey"),
        ServiceAccountJson = Value(c, "Google:ServiceAccountJson"),
        OAuthClientId = Value(c, "Google:OAuthClientId"),
        OAuthClientSecret = Value(c, "Google:OAuthClientSecret"),
        OAuthRefreshToken = Value(c, "Google:OAuthRefreshToken"),
        SearchConsoleSite = Value(c, "Google:SearchConsoleSite") ?? "sc-domain:kavanii.com.au",
        Ga4PropertyId = Value(c, "Google:Ga4PropertyId"),
        Ga4TrialEvent = Value(c, "Google:Ga4TrialEvent") ?? "trial_signup",
        AdsDeveloperToken = Value(c, "GoogleAds:DeveloperToken"),
        AdsCustomerId = Digits(Value(c, "GoogleAds:CustomerId")),
        AdsLoginCustomerId = Digits(Value(c, "GoogleAds:LoginCustomerId")),
        AdsClientId = Value(c, "GoogleAds:ClientId") ?? Value(c, "Google:OAuthClientId"),
        AdsClientSecret = Value(c, "GoogleAds:ClientSecret") ?? Value(c, "Google:OAuthClientSecret"),
        AdsRefreshToken = Value(c, "GoogleAds:RefreshToken"),
        AdsApiVersion = Value(c, "GoogleAds:ApiVersion") ?? "v26",
        SenderName = Value(c, "Marketing:SenderName"),
        SenderContact = Value(c, "Marketing:SenderContact"),
        PublicBaseUrl = Value(c, "Marketing:PublicBaseUrl")?.TrimEnd('/'),
    };

    private static string? Value(IConfiguration c, string key) => string.IsNullOrWhiteSpace(c[key]) ? null : c[key]!.Trim();

    /// <summary>Ads customer ids are sent without dashes (123-456-7890 is 1234567890).</summary>
    private static string? Digits(string? value) =>
        value is null ? null : new string(value.Where(char.IsAsciiDigit).ToArray()) is { Length: > 0 } d ? d : null;

    public bool HasGoogleCredentials =>
        ServiceAccountJson is not null || (OAuthClientId is not null && OAuthClientSecret is not null && OAuthRefreshToken is not null);

    private static readonly string[] GoogleCredentialSettings =
        ["Google:ServiceAccountJson", "or Google:OAuthClientId + Google:OAuthClientSecret + Google:OAuthRefreshToken"];

    public ConnectionStatus Places => PlacesApiKey is null
        ? ConnectionStatus.Missing("Google Places", ["Google:PlacesApiKey"])
        : ConnectionStatus.Ok("Google Places");

    public ConnectionStatus SearchConsole => HasGoogleCredentials
        ? ConnectionStatus.Ok("Search Console", $"Site {SearchConsoleSite}")
        : ConnectionStatus.Missing("Search Console", [.. GoogleCredentialSettings, "optional Google:SearchConsoleSite (default sc-domain:kavanii.com.au)"]);

    public ConnectionStatus Analytics
    {
        get
        {
            var missing = new List<string>();
            if (!HasGoogleCredentials) missing.AddRange(GoogleCredentialSettings);
            if (Ga4PropertyId is null) missing.Add("Google:Ga4PropertyId");
            return missing.Count == 0
                ? ConnectionStatus.Ok("Google Analytics 4", $"Property {Ga4PropertyId}, trial event {Ga4TrialEvent}")
                : ConnectionStatus.Missing("Google Analytics 4", [.. missing, "optional Google:Ga4TrialEvent (default trial_signup)"]);
        }
    }

    public ConnectionStatus Ads
    {
        get
        {
            var missing = new List<string>();
            if (AdsDeveloperToken is null) missing.Add("GoogleAds:DeveloperToken");
            if (AdsCustomerId is null) missing.Add("GoogleAds:CustomerId");
            if (AdsClientId is null) missing.Add("GoogleAds:ClientId");
            if (AdsClientSecret is null) missing.Add("GoogleAds:ClientSecret");
            if (AdsRefreshToken is null) missing.Add("GoogleAds:RefreshToken");
            return missing.Count == 0
                ? ConnectionStatus.Ok("Google Ads", $"Customer {AdsCustomerId}, API {AdsApiVersion}")
                : ConnectionStatus.Missing("Google Ads",
                    [.. missing, "GoogleAds:LoginCustomerId (when using a manager account)", "optional GoogleAds:ApiVersion"]);
        }
    }

    public ConnectionStatus Sender
    {
        get
        {
            var missing = new List<string>();
            if (SenderName is null) missing.Add("Marketing:SenderName");
            if (SenderContact is null) missing.Add("Marketing:SenderContact");
            if (PublicBaseUrl is null) missing.Add("Marketing:PublicBaseUrl");
            return missing.Count == 0
                ? ConnectionStatus.Ok("Message identification", "No email or SMS sender is connected yet: sends are recorded, not sent.")
                : ConnectionStatus.Missing("Message identification", missing);
        }
    }
}

public sealed record ConnectionStatus(string Name, bool Connected, IReadOnlyList<string> MissingSettings, string Message)
{
    public static ConnectionStatus Ok(string name, string? detail = null) =>
        new(name, true, [], detail ?? "Connected.");

    public static ConnectionStatus Missing(string name, IReadOnlyList<string> settings) =>
        new(name, false, settings, $"Not connected. Add these settings: {string.Join(", ", settings)}.");
}

/// <summary>Thrown by the Google clients when an integration isn't configured (endpoints answer 503 with the settings).</summary>
public sealed class NotConnectedException(ConnectionStatus status) : Exception(status.Message)
{
    public ConnectionStatus Status { get; } = status;
}

/// <summary>A Google call that failed. The message is safe to show (no keys or tokens).</summary>
public sealed class GoogleApiException(string message) : Exception(message);
