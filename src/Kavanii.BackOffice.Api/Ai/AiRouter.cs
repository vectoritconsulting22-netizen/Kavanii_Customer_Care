using System.Text.Json;
using Kavanii.BackOffice.Api.Security;

namespace Kavanii.BackOffice.Api.Ai;

/// <summary>
/// The approved-AI gate every module goes through (<see cref="IAiClient"/>, <see cref="IAiToolClient"/>):
/// <list type="number">
/// <item>the feature switch (<c>Ai:Features:&lt;purpose&gt;</c>) and the monthly token budget;</item>
/// <item>routing (D15): a request goes only to an Australian-hosted provider (Bedrock in an allowed Australian region),
/// never anywhere else even when that isn't set up, unless its feature is explicitly marked as public marketing
/// information (<see cref="AiOptions.OffshoreAllowed"/>); those may go to <c>Ai:Growth:Provider</c> or
/// <c>Ai:DefaultProvider</c>;</item>
/// <item>redaction of everything sent (system prompt, messages, tool results);</item>
/// <item>a usage row per call (tokens and outcome, never the text).</item>
/// </list>
/// </summary>
public sealed class AiRouter(IEnumerable<IAiProvider> providers, AiOptions options, AiUsageLog usage,
    IHttpContextAccessor? http = null) : IAiClient, IAiToolClient, IAiFeatures
{
    private readonly IReadOnlyList<IAiProvider> _providers = providers.ToList();

    public const string SwitchedOff = "This AI feature is switched off on this server.";
    public const string OverBudget = "This feature has used its AI allowance for the month. An Admin can raise Ai:MonthlyTokenBudget.";

    public IReadOnlyList<IAiProvider> Providers => _providers;

    public bool IsConfigured => _providers.Any(p => p.IsConfigured);

    public bool IsAvailable(string purpose, bool customerSensitive) =>
        options.FeatureOn(purpose) && Choose(customerSensitive, purpose) is not null;

    /// <summary>
    /// D15: whether a request must stay in Australia. True when the caller says so, and for every feature not explicitly
    /// marked as public marketing information, whatever the caller says.
    /// </summary>
    /// <remarks>The website chat's features are the one exception Kavanii chose: they may go overseas (OpenAI) while
    /// <see cref="AiOptions.WebsiteChatOffshore"/> is on, although they carry visitors' words.</remarks>
    public bool MustStayInAustralia(bool customerSensitive, string? purpose) =>
        !options.WebsiteChatOffshore(purpose) && (customerSensitive || !options.OffshoreAllowed(purpose));

    /// <summary>
    /// The provider a request may use, or null (nothing may be sent). A feature pinned to a provider (Growth features go
    /// to OpenAI) uses it when it's set up; customer-sensitive requests ignore that and only ever go to Australia.
    /// </summary>
    public IAiProvider? Choose(bool customerSensitive, string? purpose = null)
    {
        if (MustStayInAustralia(customerSensitive, purpose))
            return _providers.FirstOrDefault(p => p.AustralianHosted && p.IsConfigured);

        if (options.ProviderFor(purpose) is { } pinned &&
            _providers.FirstOrDefault(p => p.Name == pinned && p.IsConfigured) is { } chosen)
            return chosen;

        var preferred = options.DefaultProvider;
        if (preferred is not null)
            return _providers.FirstOrDefault(p => p.Name == preferred && p.IsConfigured);
        // No preference: the Australian-hosted service first, then any other.
        return _providers.Where(p => p.IsConfigured).OrderByDescending(p => p.AustralianHosted).FirstOrDefault();
    }

    public async Task<AiResult> CompleteAsync(AiRequest request, CancellationToken ct)
    {
        var (provider, refusal) = await GateAsync(request.Purpose, request.CustomerSensitive, ct);
        if (provider is null) return refusal!;
        if (request.Messages.Count == 0 || request.Messages[^1].Role != "user")
            return AiResult.Failed("The conversation must end with the user's message."); // no prefill on Claude 4.6+

        var messages = AiRedactor.Redact(request.Messages)
            .Select(m => new AiProviderMessage(m.Role == "assistant" ? "assistant" : "user", m.Text)).ToList();
        var turn = await provider.SendAsync(new AiProviderRequest(AiRedactor.Redact(request.System), messages,
            Math.Clamp(request.MaxTokens, 16, 32000), options.Effort(request.Purpose), null, request.JsonSchema,
            MustStayInAustralia(request.CustomerSensitive, request.Purpose)), ct);
        await usage.WriteAsync(request.Purpose, provider.Name, turn.Model ?? provider.Model, turn.InputTokens,
            turn.OutputTokens, turn.Ok, turn.Error, StaffId(), ct);
        return turn.Ok
            ? new AiResult(true, turn.Text, null, turn.Model, turn.InputTokens, turn.OutputTokens)
            : new AiResult(false, "", turn.Error, turn.Model, turn.InputTokens, turn.OutputTokens);
    }

    /// <summary>
    /// The tool-use loop: ask, run the tools the model calls (through <paramref name="execute"/>, which validates its own
    /// input), send the results back, until the model answers or <see cref="AiToolRequest.MaxTurns"/> is reached. Thinking
    /// and tool-call blocks are echoed back unchanged; the transcript is only ever appended to.
    /// </summary>
    public async Task<AiToolRunResult> RunToolsAsync(AiToolRequest request,
        Func<AiToolCall, CancellationToken, Task<AiToolOutput>> execute, CancellationToken ct)
    {
        var (provider, refusal) = await GateAsync(request.Purpose, request.CustomerSensitive, ct);
        if (provider is null) return new AiToolRunResult(false, "", refusal!.Error, []);

        var allowed = request.Tools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var system = AiRedactor.Redact(request.System);
        var messages = new List<AiProviderMessage> { new("user", AiRedactor.Redact(request.Question)) };
        var calls = new List<AiToolCallRecord>();
        int input = 0, output = 0;
        string? model = null;

        for (var turnNumber = 1; turnNumber <= Math.Clamp(request.MaxTurns, 1, 12); turnNumber++)
        {
            if (turnNumber > 1 && await OverBudgetAsync(request.Purpose, ct))
                return new AiToolRunResult(false, "", OverBudget, calls, model, input, output);

            var turn = await provider.SendAsync(new AiProviderRequest(system, messages.ToList(), // a snapshot: the list grows
                Math.Clamp(request.MaxTokens, 256, 32000), options.Effort(request.Purpose), request.Tools,
                Sensitive: MustStayInAustralia(request.CustomerSensitive, request.Purpose)), ct);
            input += turn.InputTokens;
            output += turn.OutputTokens;
            model = turn.Model ?? provider.Model;
            await usage.WriteAsync(request.Purpose, provider.Name, model, turn.InputTokens, turn.OutputTokens, turn.Ok,
                turn.Error, StaffId(), ct);
            if (!turn.Ok) return new AiToolRunResult(false, "", turn.Error, calls, model, input, output);

            if (turn.StopReason != "tool_use" || turn.ToolCalls.Count == 0)
                return new AiToolRunResult(true, turn.Text.Trim(), null, calls, model, input, output);

            messages.Add(new AiProviderMessage("assistant", turn.Text, turn.Native));
            var results = new List<AiToolResultBlock>();
            foreach (var call in turn.ToolCalls)
            {
                AiToolOutput result;
                if (!allowed.Contains(call.Name))
                    result = new AiToolOutput($"There's no tool called {call.Name}.", true);
                else
                {
                    try { result = await execute(call, ct); }
                    catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException
                                                   or JsonException or KeyNotFoundException)
                    {
                        result = new AiToolOutput("That tool input wasn't valid: " + ex.Message, true);
                    }
                }
                calls.Add(new AiToolCallRecord(call.Name, Compact(call.Input), !result.IsError));
                results.Add(new AiToolResultBlock(call.Id, AiRedactor.Redact(result.Content), result.IsError));
            }
            messages.Add(new AiProviderMessage("user", null, null, results));
        }
        return new AiToolRunResult(false, "", "The AI needed too many steps to answer. Try a narrower question.", calls,
            model, input, output);
    }

    /// <summary>Switch, provider and budget. Refusals are logged (provider "none", no tokens).</summary>
    private async Task<(IAiProvider? Provider, AiResult? Refusal)> GateAsync(string purpose, bool sensitive,
        CancellationToken ct)
    {
        if (!IsConfigured) return (null, AiResult.NotConnected); // not set up at all: nothing to log
        AiResult? refusal = null;
        IAiProvider? provider = null;
        if (!options.FeatureOn(purpose)) refusal = AiResult.Failed(SwitchedOff);
        else if ((provider = Choose(sensitive, purpose)) is null)
            refusal = MustStayInAustralia(sensitive, purpose) ? AiResult.NotConnectedInAustralia : AiResult.NotConnected;
        else if (await OverBudgetAsync(purpose, ct)) refusal = AiResult.Failed(OverBudget);

        if (refusal is null) return (provider, null);
        await usage.WriteAsync(purpose, AiUsageLog.NoProvider, null, 0, 0, false, refusal.Error, StaffId(), ct);
        return (null, refusal);
    }

    private async Task<bool> OverBudgetAsync(string purpose, CancellationToken ct)
    {
        var budget = options.MonthlyTokenBudget(purpose);
        return budget > 0 && await usage.UsedThisMonthAsync(purpose, ct) >= budget;
    }

    private Guid? StaffId() =>
        Guid.TryParse(http?.HttpContext?.User.FindFirst(StaffClaims.Subject)?.Value, out var id) ? id : null;

    private static string Compact(JsonElement input)
    {
        var text = input.ValueKind == JsonValueKind.Undefined ? "{}" : input.GetRawText();
        return text.Length <= 300 ? text : text[..300];
    }
}
