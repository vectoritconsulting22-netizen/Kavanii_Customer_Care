namespace Kavanii.BackOffice.Api.Ai;

/// <summary>One message in an AI conversation: role is "user" or "assistant".</summary>
public sealed record AiMessage(string Role, string Text);

/// <summary>
/// A request to the approved AI service. <see cref="Purpose"/> names the feature (for usage logs and per-feature
/// switches). <see cref="CustomerSensitive"/> requests must go to the Australian-hosted provider only.
/// </summary>
public sealed record AiRequest(
    string Purpose,
    string System,
    IReadOnlyList<AiMessage> Messages,
    int MaxTokens = 4000,
    bool CustomerSensitive = false,
    string? JsonSchema = null);

public sealed record AiResult(bool Ok, string Text, string? Error, string? Model = null, int InputTokens = 0,
    int OutputTokens = 0)
{
    public static AiResult NotConnected { get; } =
        new(false, "", "AI isn't connected on this server. Add an approved AI provider in the settings.");

    /// <summary>
    /// A customer-sensitive request with no Australian-hosted provider set up. Nothing was sent anywhere: sensitive
    /// requests never fall back to a provider outside Australia.
    /// </summary>
    public static AiResult NotConnectedInAustralia { get; } =
        new(false, "", "This feature needs the Australian-hosted AI service (Amazon Bedrock in Sydney), which isn't " +
                       "set up on this server. Nothing was sent.");

    public static AiResult Failed(string error) => new(false, "", error);
}

/// <summary>The one way modules call AI. Implementations live in this folder (the AI module owns them).</summary>
public interface IAiClient
{
    bool IsConfigured { get; }

    Task<AiResult> CompleteAsync(AiRequest request, CancellationToken ct);
}

/// <summary>Used until an AI provider is configured: every call answers "not connected", and nothing leaves the server.</summary>
public sealed class NotConfiguredAiClient : IAiClient
{
    public bool IsConfigured => false;

    public Task<AiResult> CompleteAsync(AiRequest request, CancellationToken ct) => Task.FromResult(AiResult.NotConnected);
}
