using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kavanii.BackOffice.Api.Ai;

/// <summary>
/// OpenAI through its REST API (Chat Completions for text, Images for graphics), with no SDK. Hosted outside Australia,
/// so it never takes customer-sensitive requests: the router only sends it Growth features (and anything pinned to it).
/// The request text is never logged; errors carry only the status.
/// </summary>
public sealed class OpenAiProvider : IAiProvider
{
    private readonly AiOptions _options;
    private readonly Lazy<HttpClient> _http;
    private readonly ILogger? _logger;

    /// <param name="http">For tests (a fake handler); null = a client of its own.</param>
    public OpenAiProvider(AiOptions options, HttpClient? http = null, ILogger? logger = null)
    {
        _options = options;
        _logger = logger;
        _http = new Lazy<HttpClient>(() => http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) });
    }

    public string Name => AiOptions.OpenAi;

    public bool AustralianHosted => false;

    public bool IsConfigured => _options.OpenAiApiKey is not null;

    public string Model => _options.OpenAiModel;

    public string Location => "OpenAI API (outside Australia)";

    /// <summary>Reasoning models (gpt-5 family, o-series) take <c>reasoning_effort</c>; others reject it.</summary>
    internal static bool IsReasoningModel(string model) =>
        model.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase) ||
        (model.Length > 1 && model[0] is 'o' or 'O' && char.IsDigit(model[1]));

    public async Task<AiProviderTurn> SendAsync(AiProviderRequest request, CancellationToken ct)
    {
        if (!IsConfigured) return AiProviderTurn.Failure(AiResult.NotConnected.Error!);
        // Hosted outside Australia: never takes customer, financial or support data (D15).
        if (request.Sensitive) return AiProviderTurn.Failure(AiProviderTurn.OutsideAustralia, Model);
        if (request.Tools is { Count: > 0 })
            return AiProviderTurn.Failure("This feature needs tools, which this server only runs on Claude.", Model);

        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.System } };
        foreach (var m in request.Messages)
            messages.Add(new JsonObject { ["role"] = m.Role == "assistant" ? "assistant" : "user", ["content"] = m.Text ?? "" });

        var body = new JsonObject
        {
            ["model"] = Model,
            ["messages"] = messages,
            ["max_completion_tokens"] = request.MaxTokens,
        };
        if (IsReasoningModel(Model))
            body["reasoning_effort"] = request.Effort switch { "low" => "low", "high" or "max" => "high", _ => "medium" };
        if (request.JsonSchema is { } schema)
            body["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "answer", ["schema"] = JsonNode.Parse(schema), ["strict"] = false },
            };

        var (ok, json, error) = await PostAsync("chat/completions", body, ct);
        if (!ok) return AiProviderTurn.Failure(error!, Model);
        return Read(json!.Value);
    }

    private AiProviderTurn Read(JsonElement root)
    {
        var model = root.TryGetProperty("model", out var m) && m.GetString() is { Length: > 0 } name ? name : Model;
        int input = 0, output = 0;
        if (root.TryGetProperty("usage", out var usage))
        {
            input = usage.TryGetProperty("prompt_tokens", out var p) ? p.GetInt32() : 0;
            output = usage.TryGetProperty("completion_tokens", out var c) ? c.GetInt32() : 0;
        }
        if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            return new AiProviderTurn(false, "The AI service sent an empty answer.", "error", "", [], null, model, input, output);

        var choice = choices[0];
        var finish = choice.TryGetProperty("finish_reason", out var f) ? f.GetString() ?? "" : "";
        var message = choice.GetProperty("message");
        if (message.TryGetProperty("refusal", out var refusal) && refusal.ValueKind == JsonValueKind.String)
            return new AiProviderTurn(false, "The AI declined this request.", "refusal", "", [], null, model, input, output);
        switch (finish)
        {
            case "stop":
                break;
            case "length":
                return new AiProviderTurn(false, "The AI's answer was cut off (too long).", "max_tokens", "", [], null,
                    model, input, output);
            case "content_filter":
                return new AiProviderTurn(false, "The AI declined this request.", "refusal", "", [], null, model, input, output);
            default:
                return new AiProviderTurn(false, $"The AI stopped early ({finish}).", finish, "", [], null, model, input, output);
        }
        var text = message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
            ? content.GetString()! : "";
        return new AiProviderTurn(true, null, "end_turn", text, [], null, model, input, output);
    }

    /// <summary>Checks the key works (lists models; nothing is generated or billed). A sentence for the settings screen.</summary>
    public async Task<(bool Ok, string Message)> TestAsync(CancellationToken ct)
    {
        if (!IsConfigured) return (false, "Add the API key first.");
        using var message = new HttpRequestMessage(HttpMethod.Get, $"{_options.OpenAiBaseUrl}/models/{Uri.EscapeDataString(Model)}");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.OpenAiApiKey);
        try
        {
            using var response = await _http.Value.SendAsync(message, ct);
            return (int)response.StatusCode switch
            {
                >= 200 and < 300 => (true, $"OpenAI accepted the key and the model {Model} is available."),
                401 or 403 => (false, "OpenAI refused the API key."),
                404 => (false, $"The key works, but the model {Model} isn't available to this account. Choose another text model."),
                429 => (false, "The key works, but the account is rate limited or out of credit."),
                var code => (false, $"OpenAI answered {code}."),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, "Couldn't reach OpenAI.");
        }
    }

    /// <summary>
    /// One graphic from the Images API, as bytes (JPEG for gpt-image models, PNG for DALL-E). Throws
    /// <see cref="ImageGenerationException"/> with words fit to show staff.
    /// </summary>
    public async Task<(byte[] Data, string Model, int InputTokens, int OutputTokens)> GenerateImageAsync(string prompt,
        CancellationToken ct)
    {
        if (!IsConfigured) throw new ImageGenerationException(AiResult.NotConnected.Error!);
        var model = _options.OpenAiImageModel;
        var body = new JsonObject { ["model"] = model, ["prompt"] = prompt, ["n"] = 1 };
        if (model.StartsWith("dall-e", StringComparison.OrdinalIgnoreCase))
        {
            body["size"] = "1792x1024";
            body["response_format"] = "b64_json";
        }
        else
        {
            body["size"] = "1536x1024";
            body["quality"] = "medium";
            body["output_format"] = "jpeg";
            body["output_compression"] = 85;
        }

        var (ok, json, error) = await PostAsync("images/generations", body, ct);
        if (!ok) throw new ImageGenerationException(error!);
        var root = json!.Value;
        if (!root.TryGetProperty("data", out var data) || data.GetArrayLength() == 0 ||
            !data[0].TryGetProperty("b64_json", out var b64) || b64.GetString() is not { Length: > 0 } encoded)
            throw new ImageGenerationException("The image service sent no picture back.");
        int input = 0, output = 0;
        if (root.TryGetProperty("usage", out var usage))
        {
            input = usage.TryGetProperty("input_tokens", out var i) ? i.GetInt32() : 0;
            output = usage.TryGetProperty("output_tokens", out var o) ? o.GetInt32() : 0;
        }
        return (Convert.FromBase64String(encoded), model, input, output);
    }

    private async Task<(bool Ok, JsonElement? Json, string? Error)> PostAsync(string path, JsonObject body, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{_options.OpenAiBaseUrl}/{path}")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.OpenAiApiKey);
        try
        {
            using var response = await _http.Value.SendAsync(message, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogWarning("OpenAI {Path} answered {Status}", path, (int)response.StatusCode);
                return (false, null, response.StatusCode switch
                {
                    HttpStatusCode.TooManyRequests => "The AI service is busy (rate limited) or out of credit. Try again shortly.",
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The AI service refused this server's credentials.",
                    HttpStatusCode.NotFound => $"The AI model isn't available to this OpenAI account.",
                    >= HttpStatusCode.InternalServerError => "The AI service had a problem. Try again shortly.",
                    _ when text.Contains("moderation", StringComparison.OrdinalIgnoreCase) ||
                           text.Contains("safety", StringComparison.OrdinalIgnoreCase) =>
                        "The AI service declined this request (safety rules). Try different wording.",
                    _ => "The AI service rejected the request.",
                });
            }
            using var doc = JsonDocument.Parse(text);
            return (true, doc.RootElement.Clone(), null);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, null, "The AI service took too long to answer.");
        }
        catch (HttpRequestException)
        {
            return (false, null, "Couldn't reach the AI service.");
        }
        catch (JsonException)
        {
            return (false, null, "The AI service sent an answer this server couldn't read.");
        }
    }
}

/// <summary>An image couldn't be made. The message is fit to show staff (no prompt text, no secrets).</summary>
public sealed class ImageGenerationException(string message) : Exception(message);
