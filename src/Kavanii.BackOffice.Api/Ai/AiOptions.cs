namespace Kavanii.BackOffice.Api.Ai;

/// <summary>
/// The AI settings, read from configuration each time (so test and environment overrides apply):
/// <list type="bullet">
/// <item><c>Ai:Model</c> - default <c>claude-opus-5-5</c> (Bedrock gets the <c>anthropic.</c> prefix added).</item>
/// <item><c>Ai:DefaultProvider</c> - <c>anthropic</c> or <c>bedrock</c>, for requests that aren't customer-sensitive.</item>
/// <item><c>Ai:Anthropic:ApiKey</c> - the Claude API (first party, hosted outside Australia).</item>
/// <item><c>Ai:Bedrock:Enabled</c>, <c>:Region</c> (default ap-southeast-2), <c>:ApiKey</c>, <c>:AwsProfile</c>,
/// <c>:FallbackModel</c> - Claude in Amazon Bedrock, the approved Australian-hosted service.</item>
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

    /// <summary>AWS regions in Australia: Sydney and Melbourne.</summary>
    public static readonly string[] AustralianRegions = ["ap-southeast-2", "ap-southeast-4"];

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
            AiPurposes.Triage, AiPurposes.KnowledgeDraft, AiPurposes.ChatAgent, AiPurposes.InsightsAsk,
            AiPurposes.CustomerHealth, AiPurposes.SalesFollowUp,
        };
        foreach (var child in configuration.GetSection("Ai:Features").GetChildren()) names.Add(child.Key);
        return names.ToDictionary(n => n, FeatureOn, StringComparer.OrdinalIgnoreCase);
    }

    private string? Value(string key) => configuration[key] is { } v && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
}
