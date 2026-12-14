using System.Text.Json;

namespace Kavanii.BackOffice.Api.Ai;

/// <summary>
/// A read-only tool the model may call. <see cref="InputSchema"/> is a JSON Schema object; tools are sent with
/// <c>strict: true</c>, so every property must be listed in <c>required</c> (use a nullable type for optional ones)
/// and the schema must set <c>additionalProperties: false</c>.
/// </summary>
public sealed record AiToolDefinition(string Name, string Description, JsonElement InputSchema);

/// <summary>One call the model asked for.</summary>
public sealed record AiToolCall(string Id, string Name, JsonElement Input);

/// <summary>What a tool gave back. <see cref="Content"/> goes to the model (after redaction); never patient data.</summary>
public sealed record AiToolOutput(string Content, bool IsError = false);

/// <summary>A tool call as kept for the answer's "figures used" list (no free text from the model).</summary>
public sealed record AiToolCallRecord(string Name, string InputJson, bool Ok);

/// <summary>A question answered with tools. The model runs at most <see cref="MaxTurns"/> times.</summary>
public sealed record AiToolRequest(
    string Purpose,
    string System,
    string Question,
    IReadOnlyList<AiToolDefinition> Tools,
    int MaxTokens = 4000,
    int MaxTurns = 6,
    bool CustomerSensitive = false);

public sealed record AiToolRunResult(bool Ok, string Text, string? Error, IReadOnlyList<AiToolCallRecord> Calls,
    string? Model = null, int InputTokens = 0, int OutputTokens = 0);

/// <summary>Runs the Messages API tool-use loop through the same routing, redaction, budget and usage log as <see cref="IAiClient"/>.</summary>
public interface IAiToolClient
{
    bool IsConfigured { get; }

    Task<AiToolRunResult> RunToolsAsync(AiToolRequest request,
        Func<AiToolCall, CancellationToken, Task<AiToolOutput>> execute, CancellationToken ct);
}

/// <summary>Whether a feature can use AI right now (configured, switched on, provider available for its sensitivity).</summary>
public interface IAiFeatures
{
    bool IsAvailable(string purpose, bool customerSensitive);
}

/// <summary>The feature names (<see cref="AiRequest.Purpose"/>) this module uses. Other modules choose their own.</summary>
public static class AiPurposes
{
    public const string Triage = "triage";
    public const string KnowledgeDraft = "knowledge-draft";
    public const string ChatAgent = "chat-agent";

    /// <summary>The assistant's answers in the website chat (visitors to kavanii.com.au, not signed-in customers).</summary>
    public const string WebsiteChat = "website-chat";

    /// <summary>The first look at a new ticket: answer a simple question from the knowledge base, or hand it to a person.</summary>
    public const string TicketAnswer = "ticket-answer";
    public const string InsightsAsk = "insights-ask";

    /// <summary>Back Office Help: answers staff questions about using the Back Office from the help catalogue.</summary>
    public const string BackofficeHelp = "backoffice-help";
    public const string CustomerHealth = "customer-health";
    public const string SalesFollowUp = "sales-follow-up";
    public const string MarketingStudio = "marketing-studio";

    /// <summary>SEO agent: replacement titles, meta descriptions and H1s for flagged pages (advise-only).</summary>
    public const string SeoRecommendations = "seo-recommendations";

    /// <summary>SEO agent: keyword ideas from the brand description (never search volumes).</summary>
    public const string SeoKeywords = "seo-keywords";

    /// <summary>Growth: a whole campaign brief and plan drafted from a goal (saved as a draft that still needs approval).</summary>
    public const string MarketingCampaign = "marketing-campaign";

    /// <summary>Growth: campaign graphics (OpenAI images). Logged with the image tokens.</summary>
    public const string MarketingImage = "marketing-image";

    /// <summary>
    /// The Growth (Marketing) features. They work only with Kavanii's own product and campaign facts - never customer or
    /// lead records - so they are not customer-sensitive, and they go to <c>Ai:Growth:Provider</c> (OpenAI by default)
    /// when that provider is set up. Lead scoring, lead handover and review replies hold people's details, so they are
    /// not in this list and follow the normal routing.
    /// </summary>
    public static readonly HashSet<string> Growth = new(StringComparer.OrdinalIgnoreCase)
    {
        MarketingStudio, MarketingCampaign, MarketingImage, SeoRecommendations, SeoKeywords, "content-draft",
        "competitor-brief", "visibility-suggestions",
    };

    /// <summary>
    /// D15: the only features explicitly marked as public, non-sensitive business information, so the only ones that may
    /// use AI hosted outside Australia (<see cref="AiOptions.OffshoreAllowed"/>). The same list as <see cref="Growth"/>.
    /// </summary>
    public static IReadOnlySet<string> PublicMarketing => Growth;

    /// <summary>
    /// The website chat's AI: answers, qualifying questions and end-of-chat summaries for website visitors. Kavanii chose
    /// (11 Dec 2026) to run these on OpenAI outside Australia (<see cref="AiOptions.WebsiteChatOffshore"/>), after patient
    /// and clinical text is removed and the usual redaction. The in-app chat with customers stays in Australia.
    /// </summary>
    public static readonly HashSet<string> WebsiteVisitorChat = new(StringComparer.OrdinalIgnoreCase)
    {
        WebsiteChat, "chat-qualify", "chat-insights",
    };
}
