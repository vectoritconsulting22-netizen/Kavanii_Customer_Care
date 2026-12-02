namespace Kavanii.BackOffice.Api.ContactCentre;

/// <summary>
/// Twilio settings (section <c>Twilio</c>). Nothing here is ever logged or sent to the browser except the phone numbers.
/// Until the account, keys, TwiML App, support number and public address are all set, the contact centre says "Twilio
/// isn't connected": webhooks answer 503 and no token is issued.
/// </summary>
public sealed class TwilioOptions
{
    public const string Section = "Twilio";

    /// <summary>AC... The Twilio account.</summary>
    public string? AccountSid { get; set; }

    /// <summary>The account's auth token. Used only to check X-Twilio-Signature on webhooks.</summary>
    public string? AuthToken { get; set; }

    /// <summary>SK... An API key (REST calls and Voice access tokens).</summary>
    public string? ApiKeySid { get; set; }

    public string? ApiKeySecret { get; set; }

    /// <summary>AP... The TwiML App whose Voice URL is https://&lt;back office&gt;/webhooks/twilio/client.</summary>
    public string? TwimlAppSid { get; set; }

    /// <summary>The support line, E.164 (+61...). Its Voice URL is /webhooks/twilio/voice.</summary>
    public string? SupportNumber { get; set; }

    /// <summary>Caller ID for Sales click-to-call, E.164. Falls back to the support number.</summary>
    public string? SalesNumber { get; set; }

    /// <summary>The Back Office's public https address as Twilio calls it (signatures are checked against it).</summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>Record answered calls (with an announcement). Default false.</summary>
    public bool RecordCalls { get; set; }

    /// <summary>Ask Twilio for transcripts (voicemail and recordings). Default false.</summary>
    public bool Transcribe { get; set; }

    /// <summary>Optional: Twilio's REST address (tests and regional edges). Default https://api.twilio.com.</summary>
    public string? ApiBaseUrl { get; set; }

    /// <summary>The settings still missing, by name, for the "Not connected" screen.</summary>
    public IReadOnlyList<string> Missing()
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(AccountSid)) missing.Add("Twilio:AccountSid");
        if (string.IsNullOrWhiteSpace(AuthToken)) missing.Add("Twilio:AuthToken");
        if (string.IsNullOrWhiteSpace(ApiKeySid)) missing.Add("Twilio:ApiKeySid");
        if (string.IsNullOrWhiteSpace(ApiKeySecret)) missing.Add("Twilio:ApiKeySecret");
        if (string.IsNullOrWhiteSpace(TwimlAppSid)) missing.Add("Twilio:TwimlAppSid");
        if (string.IsNullOrWhiteSpace(SupportNumber)) missing.Add("Twilio:SupportNumber");
        if (string.IsNullOrWhiteSpace(PublicBaseUrl)) missing.Add("Twilio:PublicBaseUrl");
        return missing;
    }

    public bool IsConfigured => Missing().Count == 0;

    public string CallerIdForSales => string.IsNullOrWhiteSpace(SalesNumber) ? SupportNumber ?? "" : SalesNumber;
}

/// <summary>Contact centre behaviour (section <c>ContactCentre</c>).</summary>
public sealed class ContactCentreOptions
{
    public const string Section = "ContactCentre";

    /// <summary>The AI phone agent answers support calls first (needs AI configured). Default false.</summary>
    public bool AiFirst { get; set; }

    /// <summary>Outbound AI sales calls. Default false, and still gated by consent, Do Not Call and calling hours.</summary>
    public bool AiOutboundEnabled { get; set; }

    /// <summary>When people answer the phone, written like Support:Hours. Empty = Support:Hours.</summary>
    public string? Hours { get; set; }

    /// <summary>How long a caller waits in the queue before being offered voicemail or a call-back. Default 300.</summary>
    public int QueueMaxWaitSeconds { get; set; } = 300;

    /// <summary>Turns the AI agent takes without resolving before it passes the call to a person. Default 3.</summary>
    public int AiMaxTurns { get; set; } = 3;

    /// <summary>National public holidays (yyyy-MM-dd, comma separated): no outbound telemarketing calls on these.</summary>
    public string? PublicHolidays { get; set; }
}

public static class CallQueues
{
    public const string Support = "support";
    public const string Sales = "sales";

    public static readonly string[] All = [Support, Sales];

    /// <summary>A call put on hold waits in its own queue until the agent takes it back.</summary>
    public static string HoldQueue(Guid callId) => "hold_" + callId.ToString("N");

    public static bool IsValid(string? q) => q is Support or Sales;
}
