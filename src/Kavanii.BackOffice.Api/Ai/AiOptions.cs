namespace Kavanii.BackOffice.Api.Ai;

/// <summary>
/// The AI settings, read from configuration each time (so test and environment overrides apply):
/// <list type="bullet">
/// <item><c>Ai:Model</c> - default <c>claude-opus-5-5</c> (Bedrock gets the <c>anthropic.</c> prefix added).</item>
/// <item><c>Ai:DefaultProvider</c> - <c>anthropic</c> or <c>bedrock</c>, for requests that aren't customer-sensitive.</item>
/// <item><c>Ai:Anthropic:ApiKey</c> - the Claude API (first party, hosted outside Australia).</item>
/// <item><c>Ai:Bedrock:Enabled</c>, <c>:Region</c> (default ap-southeast-2), <c>:ApiKey</c>, <c>:AwsProfile</c>,
/// <c>:FallbackModel</c> - Claude in Amazon Bedrock, the approved Australian-hosted service.</item>
/// <item><c>Ai:OpenAI:ApiKey</c>, <c>:Model</c> (default gpt-5), <c>:ImageModel</c> (default gpt-image-1),
/// <c>:BaseUrl</c> (default https://api.openai.com/v1) - OpenAI, hosted outside Australia. Never takes customer-sensitive
/// requests, except the website chat's (<c>Ai:WebsiteChat:Offshore</c>, <c>Ai:WebsiteChat:Provider</c>).</item>
/// <item><c>Ai:Growth:Provider</c> - who powers the Growth (Marketing) features, default <c>openai</c>; falls back to the
/// normal routing while that provider isn't set up. <c>Ai:Providers:&lt;purpose&gt;</c> pins any one feature.</item>
/// <item><c>Ai:Features:&lt;purpose&gt;</c> - false switches one feature off (default on).</item>
/// <item><c>Ai:MonthlyTokenBudget</c> - tokens (input + output) each feature may use per calendar month (Sydney);
/// <c>Ai:MonthlyTokenBudgets:&lt;purpose&gt;</c> overrides it for one feature. 0 or unset = no limit.</item>
/// </list>
/// </summary>
public sealed class AiOptions(IConfiguration configuration)
{
    public const string DefaultModel = "claude-opus-5-5";
    public const string DefaultBedrockRegion = "ap-southeast-2";
    public const string Anthropic = "anthropic";
    public const string Bedrock = "bedrock";
    public const string OpenAi = "openai";
    public const string DefaultOpenAiModel = "gpt-5";
    public const string DefaultOpenAiImageModel = "gpt-image-1";
    public const string DefaultOpenAiBaseUrl = "https://api.openai.com/v1";

    /// <summary>AWS regions in Australia: Sydney and Melbourne.</summary>
    public static readonly string[] AustralianRegions = ["ap-southeast-2", "ap-southeast-4"];

    public const string AllowedRegionsKey = "Ai:AllowedRegions";
    public const string OffshoreEnabledKey = "Ai:Offshore:Enabled";

    /// <summary>The website chat's AI may run outside Australia (default true; false keeps it on Australian AI only).</summary>
    public const string WebsiteChatOffshoreKey = "Ai:WebsiteChat:Offshore";

    /// <summary>
    /// The regions customer, financial and support data may be sent to (D15): <c>Ai:AllowedRegions</c>, comma separated,
    /// default Sydney and Melbourne. Only Australian regions are ever honoured: anything else in the list is ignored (and
    /// named in a start-up warning), so the list can narrow the choice (Sydney only) but never widen it.
    /// </summary>
    public IReadOnlyList<string> AllowedRegions
    {
        get
        {
            var listed = ListedRegions();
            if (listed.Count == 0) return AustralianRegions;
            return listed.Where(r => AustralianRegions.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        }
    }

    /// <summary>Entries in <c>Ai:AllowedRegions</c> that are outside Australia, so were ignored.</summary>
    public IReadOnlyList<string> IgnoredRegions =>
        ListedRegions().Where(r => !AustralianRegions.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();

    public bool RegionAllowed(string? region) =>
        region is not null && AllowedRegions.Contains(region.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True when a feature may use AI hosted outside Australia: only the features explicitly marked as working on public,
    /// non-sensitive business information (<see cref="AiPurposes.PublicMarketing"/>), and only while
    /// <c>Ai:Offshore:Enabled</c> and <c>Ai:Offshore:&lt;purpose&gt;</c> aren't false. Every other feature, and any new
    /// one nobody has marked, stays in Australia.
    /// </summary>
    public bool OffshoreAllowed(string? purpose) =>
        purpose is not null && AiPurposes.PublicMarketing.Contains(purpose) &&
        configuration.GetValue(OffshoreEnabledKey, true) && configuration.GetValue($"Ai:Offshore:{purpose}", true);

    /// <summary>
    /// True when a website chat feature (<see cref="AiPurposes.WebsiteVisitorChat"/>) may use AI outside Australia even
    /// though it carries a visitor's words: on unless <c>Ai:WebsiteChat:Offshore</c>, <c>Ai:Offshore:Enabled</c> or
    /// <c>Ai:Offshore:&lt;purpose&gt;</c> is false. Nothing else is affected.
    /// </summary>
    public bool WebsiteChatOffshore(string? purpose) =>
        purpose is not null && AiPurposes.WebsiteVisitorChat.Contains(purpose) &&
        configuration.GetValue(WebsiteChatOffshoreKey, true) && configuration.GetValue(OffshoreEnabledKey, true) &&
        configuration.GetValue($"Ai:Offshore:{purpose}", true);

    /// <summary>Who powers the website chat's AI: <c>Ai:WebsiteChat:Provider</c>, default OpenAI.</summary>
    public string WebsiteChatProvider => Value("Ai:WebsiteChat:Provider")?.ToLowerInvariant() ?? OpenAi;

    private List<string> ListedRegions() =>
        (configuration[AllowedRegionsKey] ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(r => r.ToLowerInvariant()).Distinct().ToList();

    public string Model => Value("Ai:Model") ?? DefaultModel;

    public string? AnthropicApiKey => Value("Ai:Anthropic:ApiKey");

    public string BedrockRegion => Value("Ai:Bedrock:Region") ?? DefaultBedrockRegion;

    public string? BedrockApiKey => Value("Ai:Bedrock:ApiKey");

    public string? BedrockProfile => Value("Ai:Bedrock:AwsProfile");

    /// <summary>The model a Bedrock refusal is retried on (client-side; Bedrock has no server-side fallbacks). Empty = none.</summary>
    public string? BedrockFallbackModel => configuration["Ai:Bedrock:FallbackModel"] is { } v
        ? (string.IsNullOrWhiteSpace(v) ? null : v.Trim())
        : "anthropic.claude-opus-5";

    /// <summary>Bedrock is on when switched on explicitly or given credentials (otherwise the AWS default chain is used).</summary>
    public bool BedrockEnabled => configuration.GetValue("Ai:Bedrock:Enabled", false) || BedrockApiKey is not null ||
                                  BedrockProfile is not null;

    public string? OpenAiApiKey => Value("Ai:OpenAI:ApiKey");

    public string OpenAiModel => Value("Ai:OpenAI:Model") ?? DefaultOpenAiModel;

    public string OpenAiImageModel => Value("Ai:OpenAI:ImageModel") ?? DefaultOpenAiImageModel;

    public string OpenAiBaseUrl => (Value("Ai:OpenAI:BaseUrl") ?? DefaultOpenAiBaseUrl).TrimEnd('/');

    /// <summary>Who powers the Growth features: <c>Ai:Growth:Provider</c>, default OpenAI.</summary>
    public string GrowthProvider => Value("Ai:Growth:Provider")?.ToLowerInvariant() ?? OpenAi;

    /// <summary>The provider a feature asks for: <c>Ai:Providers:&lt;purpose&gt;</c>, else the Growth provider for Growth features.</summary>
    public string? ProviderFor(string? purpose) =>
        purpose is null ? null
        : Value($"Ai:Providers:{purpose}")?.ToLowerInvariant() ??
          (AiPurposes.Growth.Contains(purpose) ? GrowthProvider
              : AiPurposes.WebsiteVisitorChat.Contains(purpose) ? WebsiteChatProvider : null);

    public string? DefaultProvider => Value("Ai:DefaultProvider")?.ToLowerInvariant();

    public bool FeatureOn(string purpose) => configuration.GetValue($"Ai:Features:{purpose}", true);

    public long MonthlyTokenBudget(string purpose)
    {
        var specific = configuration.GetValue<long?>($"Ai:MonthlyTokenBudgets:{purpose}");
        return Math.Max(0, specific ?? configuration.GetValue<long>("Ai:MonthlyTokenBudget", 0));
    }

    /// <summary>Effort per feature: low for classification-like work, medium otherwise. <c>Ai:Effort:&lt;purpose&gt;</c> overrides.</summary>
    public string Effort(string purpose) =>
        Value($"Ai:Effort:{purpose}")?.ToLowerInvariant() is { } e && e is "low" or "medium" or "high" or "max"
            ? e
            : purpose is AiPurposes.Triage ? "low" : "medium";

    /// <summary>The features listed under Ai:Features (for the settings screen), plus the known ones.</summary>
    public IReadOnlyDictionary<string, bool> Features()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AiPurposes.Triage, AiPurposes.KnowledgeDraft, AiPurposes.ChatAgent, AiPurposes.TicketAnswer, AiPurposes.InsightsAsk,
            AiPurposes.CustomerHealth, AiPurposes.SalesFollowUp, AiPurposes.MarketingStudio, AiPurposes.MarketingCampaign,
            AiPurposes.MarketingImage, AiPurposes.WebsiteChat,
        };
        foreach (var known in AiPurposeCatalogue.All) names.Add(known.Purpose);
        foreach (var child in configuration.GetSection("Ai:Features").GetChildren()) names.Add(child.Key);
        return names.ToDictionary(n => n, FeatureOn, StringComparer.OrdinalIgnoreCase);
    }

    private string? Value(string key) => configuration[key] is { } v && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
}
