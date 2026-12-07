using System.Text.Json;
using Anthropic;
using Anthropic.Bedrock;
using Anthropic.Core;
using Anthropic.Exceptions;
using Anthropic.Helpers;
using Anthropic.Models.Beta.Messages;

namespace Kavanii.BackOffice.Api.Ai;

/// <summary>A tool result going back to the model.</summary>
public sealed record AiToolResultBlock(string ToolUseId, string Content, bool IsError);

/// <summary>
/// One message to a provider: plain text, or (for the tool loop) the provider's own assistant content
/// (<see cref="Native"/>, echoed back unchanged so thinking blocks keep their signatures) or tool results.
/// </summary>
public sealed record AiProviderMessage(string Role, string? Text, object? Native = null,
    IReadOnlyList<AiToolResultBlock>? ToolResults = null);

/// <param name="Sensitive">
/// Customer, financial or support data (D15). A provider outside the allowed Australian regions refuses the request
/// without sending anything. True unless the router has checked the feature may go offshore.
/// </param>
public sealed record AiProviderRequest(string System, IReadOnlyList<AiProviderMessage> Messages, int MaxTokens,
    string Effort, IReadOnlyList<AiToolDefinition>? Tools = null, string? JsonSchema = null, bool Sensitive = true);

/// <summary>
/// What came back. <see cref="StopReason"/> is the API's (end_turn, tool_use, max_tokens, refusal...) and is always
/// checked before <see cref="Text"/> is used.
/// </summary>
public sealed record AiProviderTurn(bool Ok, string? Error, string StopReason, string Text,
    IReadOnlyList<AiToolCall> ToolCalls, object? Native, string? Model, int InputTokens, int OutputTokens)
{
    public static AiProviderTurn Failure(string error, string? model = null) =>
        new(false, error, "error", "", [], null, model, 0, 0);

    /// <summary>D15: a sensitive request reached a provider outside the allowed Australian regions. Nothing was sent.</summary>
    public const string OutsideAustralia =
        "This request holds customer, financial or support information, which only goes to AI hosted in Australia. " +
        "Nothing was sent.";
}

/// <summary>An approved AI service. The router decides which one a request may use.</summary>
public interface IAiProvider
{
    /// <summary><see cref="AiOptions.Anthropic"/> or <see cref="AiOptions.Bedrock"/>.</summary>
    string Name { get; }

    /// <summary>Requests are processed in Australia. Only these may take customer-sensitive requests.</summary>
    bool AustralianHosted { get; }

    bool IsConfigured { get; }

    string Model { get; }

    /// <summary>Where it runs, for the settings screen ("Claude API", "Amazon Bedrock, ap-southeast-2").</summary>
    string Location { get; }

    Task<AiProviderTurn> SendAsync(AiProviderRequest request, CancellationToken ct);
}

/// <summary>
/// Claude through the official Anthropic C# SDK (beta Messages API). The same code serves the Claude API and Claude in
/// Amazon Bedrock (Mantle client); they differ only in the client, the model id and how refusals fall back:
/// server-side <c>fallbacks: "default"</c> on the Claude API, the SDK's client-side refusal handler on Bedrock.
/// Thinking is left out (adaptive on Opus 5.5); effort is always set; no temperature, top_p or prefill.
/// </summary>
public sealed class ClaudeProvider : IAiProvider
{
    public const string ServerSideFallbackBeta = "server-side-fallback-2026-07-01";

    private readonly Lazy<IAnthropicClient> _client;
    private readonly bool _serverSideFallback;
    private readonly ILogger? _logger;

    public ClaudeProvider(string name, string location, bool australianHosted, bool configured, string model,
        Func<IAnthropicClient> client, bool serverSideFallback, ILogger? logger = null)
    {
        Name = name;
        Location = location;
        AustralianHosted = australianHosted;
        IsConfigured = configured;
        Model = model;
        _client = new Lazy<IAnthropicClient>(client);
        _serverSideFallback = serverSideFallback;
        _logger = logger;
    }

    public string Name { get; }

    public string Location { get; }

    public bool AustralianHosted { get; }

    public bool IsConfigured { get; }

    public string Model { get; }

    /// <summary>The Claude API (first party). <paramref name="http"/> is for tests (a fake handler); null = the SDK's own.</summary>
    public static ClaudeProvider ForAnthropic(AiOptions options, HttpClient? http = null, ILogger? logger = null) =>
        new(AiOptions.Anthropic, "Claude API (Anthropic, outside Australia)", australianHosted: false,
            configured: options.AnthropicApiKey is not null, options.Model,
            () => http is null
                ? new AnthropicClient { ApiKey = options.AnthropicApiKey, MaxRetries = 2, Timeout = TimeSpan.FromSeconds(90) }
                : new AnthropicClient { ApiKey = options.AnthropicApiKey, MaxRetries = 0, HttpClient = http },
            serverSideFallback: true, logger);

    /// <summary>
    /// Claude in Amazon Bedrock through the Mantle endpoint in <c>Ai:Bedrock:Region</c>. Credentials: the API key, else
    /// the named AWS profile, else the default AWS credential chain. Model ids carry the <c>anthropic.</c> prefix.
    /// </summary>
    public static ClaudeProvider ForBedrock(AiOptions options, HttpClient? http = null, ILogger? logger = null)
    {
        var region = options.BedrockRegion;
        var model = options.Model.StartsWith("anthropic.", StringComparison.Ordinal) ? options.Model : "anthropic." + options.Model;
        return new ClaudeProvider(AiOptions.Bedrock, $"Amazon Bedrock, {region}",
            // D15: only a region on the allow-list (Australian regions only) counts as Australian-hosted.
            australianHosted: options.RegionAllowed(region),
            configured: options.BedrockEnabled, model,
            () =>
            {
                // Bedrock has no server-side fallbacks: the SDK's handler retries a refusal on the fallback model.
                List<System.Net.Http.DelegatingHandler> handlers = options.BedrockFallbackModel is { } fallback
                    ? [new BetaRefusalFallbackHandler { Fallbacks = [new BetaFallbackParam { Model = fallback }] }]
                    : [];
                var clientOptions = http is null
                    ? new ClientOptions { MaxRetries = 2, Timeout = TimeSpan.FromSeconds(90), Handlers = handlers }
                    : new ClientOptions { MaxRetries = 0, HttpClient = http, Handlers = handlers };
                return new AnthropicBedrockMantleClient(new MantleAwsClientOptions
                {
                    AwsRegion = region,
                    ApiKey = options.BedrockApiKey,
                    AwsProfile = options.BedrockProfile,
                    ClientOptions = clientOptions,
                });
            },
            serverSideFallback: false, logger);
    }

    public async Task<AiProviderTurn> SendAsync(AiProviderRequest request, CancellationToken ct)
    {
        if (!IsConfigured) return AiProviderTurn.Failure(AiResult.NotConnected.Error!);
        // Defence in depth behind the router (D15): never send sensitive data outside the allowed regions.
        if (request.Sensitive && !AustralianHosted) return AiProviderTurn.Failure(AiProviderTurn.OutsideAustralia, Model);

        BetaMessage message;
        try
        {
            var parameters = new MessageCreateParams
            {
                Model = Model,
                MaxTokens = request.MaxTokens,
                System = request.System,
                Messages = request.Messages.Select(ToParam).ToList(),
                OutputConfig = new BetaOutputConfig
                {
                    Effort = request.Effort switch
                    {
                        "low" => Effort.Low,
                        "high" => Effort.High,
                        "max" => Effort.Max,
                        _ => Effort.Medium,
                    },
                    Format = request.JsonSchema is { } schema ? new BetaJsonOutputFormat { Schema = SchemaOf(schema) } : null,
                },
            };
            if (request.Tools is { Count: > 0 } tools)
                parameters = parameters with { Tools = tools.Select(ToTool).ToList() };
            if (_serverSideFallback)
                parameters = parameters with { Betas = [ServerSideFallbackBeta], Fallbacks = DefaultFallbacks() };

            message = await _client.Value.Beta.Messages.Create(parameters, ct);
        }
        // Most specific first: each kind gets its own words (and none of them carry the request text).
        catch (AnthropicRateLimitException)
        {
            return AiProviderTurn.Failure("The AI service is busy (rate limited). Try again shortly.", Model);
        }
        catch (Anthropic5xxException)
        {
            return AiProviderTurn.Failure("The AI service had a problem. Try again shortly.", Model);
        }
        catch (AnthropicUnauthorizedException)
        {
            return AiProviderTurn.Failure("The AI service refused this server's credentials.", Model);
        }
        catch (AnthropicNotFoundException)
        {
            return AiProviderTurn.Failure($"The AI model {Model} isn't available to this account or region.", Model);
        }
        catch (AnthropicBadRequestException ex)
        {
            _logger?.LogWarning("AI request rejected by {Provider}: {Status}", Name, ex.GetType().Name);
            return AiProviderTurn.Failure("The AI service rejected the request.", Model);
        }
        catch (AnthropicApiException ex)
        {
            _logger?.LogWarning("AI request failed at {Provider}: {Type}", Name, ex.GetType().Name);
            return AiProviderTurn.Failure("The AI service couldn't answer.", Model);
        }
        catch (AnthropicIOException)
        {
            return AiProviderTurn.Failure("Couldn't reach the AI service.", Model);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return AiProviderTurn.Failure("The AI service took too long to answer.", Model);
        }
        catch (HttpRequestException)
        {
            return AiProviderTurn.Failure("Couldn't reach the AI service.", Model);
        }

        return Read(message);
    }

    private AiProviderTurn Read(BetaMessage message)
    {
        var model = message.Model.ToString() is { Length: > 0 } m ? m : Model;
        var input = (int)message.Usage.InputTokens + (int)(message.Usage.CacheReadInputTokens ?? 0) +
                    (int)(message.Usage.CacheCreationInputTokens ?? 0);
        var output = (int)message.Usage.OutputTokens;
        var stop = message.StopReason?.Raw() ?? "";

        // Check why it stopped before reading any content.
        switch (stop)
        {
            case "refusal":
                return new AiProviderTurn(false, "The AI declined this request.", stop, "", [], null, model, input, output);
            case "max_tokens":
                return new AiProviderTurn(false, "The AI's answer was cut off (too long).", stop, "", [], null, model,
                    input, output);
            case "end_turn" or "stop_sequence" or "tool_use":
                break;
            default:
                return new AiProviderTurn(false, $"The AI stopped early ({stop}).", stop, "", [], null, model, input, output);
        }

        var text = new System.Text.StringBuilder();
        var calls = new List<AiToolCall>();
        var echo = new List<BetaContentBlockParam>();
        foreach (var block in message.Content)
        {
            if (block.TryPickText(out var t))
            {
                text.Append(t.Text);
                echo.Add(new BetaTextBlockParam { Text = t.Text });
            }
            else if (block.TryPickThinking(out var thinking))
            {
                echo.Add(new BetaThinkingBlockParam { Thinking = thinking.Thinking, Signature = thinking.Signature });
            }
            else if (block.TryPickRedactedThinking(out var redacted))
            {
                echo.Add(new BetaRedactedThinkingBlockParam { Data = redacted.Data });
            }
            else if (block.TryPickToolUse(out var use))
            {
                echo.Add(new BetaToolUseBlockParam { ID = use.ID, Name = use.Name, Input = use.Input });
                calls.Add(new AiToolCall(use.ID, use.Name, JsonSerializer.SerializeToElement(use.Input)));
            }
        }
        return new AiProviderTurn(true, null, stop, text.ToString(), calls, echo, model, input, output);
    }

    private static BetaMessageParam ToParam(AiProviderMessage m)
    {
        if (m.ToolResults is { } results)
            return new BetaUserMessageParam
            {
                Content = results.Select(r => (BetaContentBlockParam)new BetaToolResultBlockParam
                {
                    ToolUseID = r.ToolUseId, Content = r.Content, IsError = r.IsError,
                }).ToList(),
            };
        if (m.Native is List<BetaContentBlockParam> blocks) return new BetaAssistantMessageParam { Content = blocks };
        return m.Role == "assistant"
            ? new BetaAssistantMessageParam { Content = m.Text ?? "" }
            : new BetaUserMessageParam { Content = m.Text ?? "" };
    }

    /// <summary>A strict tool: the whole schema as given (with additionalProperties false) goes to the API.</summary>
    private static BetaToolUnion ToTool(AiToolDefinition tool) => new BetaTool
    {
        Name = tool.Name,
        Description = tool.Description,
        Strict = true,
        InputSchema = InputSchema.FromRawUnchecked(SchemaOf(tool.InputSchema.GetRawText())),
    };

    private static Dictionary<string, JsonElement> SchemaOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone());
    }

    private static BetaFallbacksParam DefaultFallbacks() => new(new Default());
}
