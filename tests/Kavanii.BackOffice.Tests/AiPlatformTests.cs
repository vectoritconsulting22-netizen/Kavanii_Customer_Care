using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Kavanii.BackOffice.Tests;

/// <summary>The AI platform: routing, redaction, usage log, budgets, switches and the settings endpoints. No real AI calls.</summary>
public sealed class AiPlatformTests
{
    private static AiRequest Request(bool sensitive, string text = "Hello", string purpose = "test-feature") =>
        new(purpose, "You help.", [new AiMessage("user", text)], CustomerSensitive: sensitive);

    // ---------- Routing ----------

    [Fact]
    public async Task Sensitive_requests_never_go_to_a_provider_outside_Australia()
    {
        var us = new FakeAiProvider(AiOptions.Anthropic, australianHosted: false);
        var au = new FakeAiProvider(AiOptions.Bedrock, australianHosted: true, configured: false);
        using var host = new AiHost(s => s["Ai:DefaultProvider"] = "anthropic", us, au);
        var ai = host.Get<IAiClient>();

        var result = await ai.CompleteAsync(Request(sensitive: true), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(AiResult.NotConnectedInAustralia.Error, result.Error);
        Assert.Empty(us.Requests); // nothing left the server
        Assert.Empty(au.Requests);

        // D15: a feature that isn't marked as public business information stays in Australia even when not flagged.
        Assert.False((await ai.CompleteAsync(Request(sensitive: false), CancellationToken.None)).Ok);
        Assert.Empty(us.Requests);

        // A public marketing feature that isn't sensitive goes to the default provider.
        Assert.True((await ai.CompleteAsync(Request(sensitive: false, purpose: "content-draft"), CancellationToken.None)).Ok);
        Assert.Single(us.Requests);
    }

    [Fact]
    public async Task Sensitive_requests_go_to_the_Australian_provider_even_when_another_is_the_default()
    {
        var us = new FakeAiProvider(AiOptions.Anthropic, australianHosted: false);
        var au = new FakeAiProvider(AiOptions.Bedrock, australianHosted: true);
        using var host = new AiHost(s => s["Ai:DefaultProvider"] = "anthropic", us, au);
        var ai = host.Get<IAiClient>();

        Assert.True((await ai.CompleteAsync(Request(sensitive: true), CancellationToken.None)).Ok);
        Assert.Single(au.Requests);
        Assert.Empty(us.Requests);
    }

    [Fact]
    public async Task With_no_provider_configured_everything_is_not_connected()
    {
        using var host = new AiHost(null,
            new FakeAiProvider(AiOptions.Anthropic, false, configured: false),
            new FakeAiProvider(AiOptions.Bedrock, true, configured: false));
        var ai = host.Get<IAiClient>();
        Assert.False(ai.IsConfigured);
        var result = await ai.CompleteAsync(Request(sensitive: false), CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Equal(AiResult.NotConnected.Error, result.Error);
    }

    [Fact]
    public async Task The_real_registration_is_not_connected_without_settings()
    {
        using var factory = new BackOfficeFactory();
        var ai = (IAiClient)factory.Services.GetService(typeof(IAiClient))!;
        Assert.False(ai.IsConfigured);
        Assert.Equal(AiResult.NotConnected.Error, (await ai.CompleteAsync(Request(true), CancellationToken.None)).Error);
        // Bedrock in Sydney counts as Australian-hosted once switched on.
        var options = new AiOptions(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ai:Bedrock:Enabled"] = "true",
        }).Build());
        var bedrock = ClaudeProvider.ForBedrock(options);
        Assert.True(bedrock.AustralianHosted);
        Assert.True(bedrock.IsConfigured);
        Assert.Equal("anthropic.claude-opus-5-5", bedrock.Model);
        Assert.False(ClaudeProvider.ForAnthropic(options).IsConfigured);
    }

    [Fact]
    public async Task A_switched_off_feature_sends_nothing()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true);
        using var host = new AiHost(s => s["Ai:Features:test-feature"] = "false", au);
        var result = await host.Get<IAiClient>().CompleteAsync(Request(true), CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Equal(AiRouter.SwitchedOff, result.Error);
        Assert.Empty(au.Requests);
        Assert.False(host.Get<IAiFeatures>().IsAvailable("test-feature", true));
    }

    // ---------- Redaction ----------

    [Fact]
    public void Redaction_removes_contact_details_and_patient_identifiers()
    {
        var text = "Email jane.citizen@example.com or call 0412 345 678 or +61 2 9876 5432. Medicare 2123 45670 1. " +
                   "IHI 8003 6012 3456 7890. Ticket KAV-2026-000123 on 2026-12-01.\nPatient: Jane Citizen, DOB 1/2/1980\n" +
                   "Patient John Smith rang.";
        var clean = AiRedactor.Redact(text);
        Assert.DoesNotContain("jane.citizen@example.com", clean);
        Assert.DoesNotContain("0412 345 678", clean);
        Assert.DoesNotContain("9876 5432", clean);
        Assert.DoesNotContain("2123 45670 1", clean);
        Assert.DoesNotContain("8003 6012 3456 7890", clean);
        Assert.DoesNotContain("Jane Citizen", clean);
        Assert.DoesNotContain("1/2/1980", clean);
        Assert.DoesNotContain("John Smith", clean);
        Assert.Contains("KAV-2026-000123", clean); // our own references survive
        Assert.Contains("2026-12-01", clean);
        Assert.Contains(AiRedactor.PatientRemoved, clean);
    }

    [Fact]
    public async Task Everything_sent_is_redacted()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true);
        using var host = new AiHost(null, au);
        await host.Get<IAiClient>().CompleteAsync(new AiRequest("test-feature", "System about bob@example.com",
            [new AiMessage("user", "Call me on 0412 345 678. Patient: Mary Jones")], CustomerSensitive: true), CancellationToken.None);
        var sent = Assert.Single(au.Requests);
        Assert.DoesNotContain("bob@example.com", sent.System);
        var message = Assert.Single(sent.Messages);
        Assert.DoesNotContain("0412 345 678", message.Text);
        Assert.DoesNotContain("Mary Jones", message.Text);
    }

    // ---------- Usage and budget ----------

    [Fact]
    public async Task Usage_is_logged_with_tokens_but_never_the_text()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true) { TokensPerCall = 21 };
        using var host = new AiHost(null, au);
        const string secret = "Unusual words that must not be stored";
        au.Script.Enqueue(_ => au.Text("An answer that must not be stored"));
        await host.Get<IAiClient>().CompleteAsync(Request(true, secret), CancellationToken.None);

        var rows = await host.WithDb(db => db.Set<AiUsage>().AsNoTracking().ToListAsync());
        var row = Assert.Single(rows);
        Assert.Equal("test-feature", row.Purpose);
        Assert.Equal(AiOptions.Bedrock, row.Provider);
        Assert.Equal(21, row.InputTokens);
        Assert.Equal(21, row.OutputTokens);
        Assert.True(row.Ok);
        var stored = JsonSerializer.Serialize(row);
        Assert.DoesNotContain("Unusual words", stored);
        Assert.DoesNotContain("must not be stored", stored);
        // The table has no column that could hold text from the conversation.
        var columns = await host.WithDb(db => Task.FromResult(db.Model.FindEntityType(typeof(AiUsage))!.GetProperties()
            .Select(p => p.Name).ToList()));
        Assert.Equal(["Error", "Id", "InputTokens", "Model", "Ok", "OutputTokens", "Provider", "Purpose", "StaffId", "Utc"],
            columns.Order().ToList());
    }

    [Fact]
    public async Task A_feature_over_its_monthly_budget_stops_before_sending()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true) { TokensPerCall = 40 }; // 80 a call
        using var host = new AiHost(s => s["Ai:MonthlyTokenBudget"] = "100", au);
        var ai = host.Get<IAiClient>();

        Assert.True((await ai.CompleteAsync(Request(true), CancellationToken.None)).Ok); // 80 used
        Assert.True((await ai.CompleteAsync(Request(true), CancellationToken.None)).Ok); // 160 used
        var third = await ai.CompleteAsync(Request(true), CancellationToken.None);
        Assert.False(third.Ok);
        Assert.Equal(AiRouter.OverBudget, third.Error);
        Assert.Equal(2, au.Requests.Count);

        // Another feature has its own allowance.
        Assert.True((await ai.CompleteAsync(Request(true, purpose: "other-feature"), CancellationToken.None)).Ok);
    }

    // ---------- Endpoints ----------

    [Fact]
    public async Task Status_and_usage_are_for_Admins_only()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true);
        using var host = new AiHost(null, au, new FakeAiProvider(AiOptions.Anthropic, false, configured: false));
        await host.Get<IAiClient>().CompleteAsync(Request(true, purpose: AiPurposes.Triage), CancellationToken.None);

        var support = await host.SignedIn(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/ai/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/ai/usage")).StatusCode);

        var admin = await host.SignedIn(StaffRole.Admin);
        var status = await admin.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.True(status.GetProperty("configured").GetBoolean());
        Assert.Equal("bedrock", status.GetProperty("sensitiveProvider").GetString());
        var triage = status.GetProperty("features").EnumerateArray().Single(f => f.GetProperty("purpose").GetString() == "triage");
        Assert.True(triage.GetProperty("on").GetBoolean());
        Assert.Equal(20, triage.GetProperty("usedThisMonth").GetInt64());

        var usage = await admin.GetFromJsonAsync<JsonElement>("/api/ai/usage");
        Assert.Equal(20, usage.GetProperty("totalTokens").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/ai/usage?month=December")).StatusCode);
    }

    // ---------- Claude-backed support features ----------

    [Fact]
    public async Task Triage_uses_Claude_when_available_and_the_rules_otherwise()
    {
        var categories = new List<SupportCategory>
        {
            new() { Key = "billing", Name = "Billing", Keywords = "invoice", Order = 1 },
            new() { Key = "other", Name = "Other", Order = 9 },
        };
        var au = new FakeAiProvider(AiOptions.Bedrock, true);
        using var host = new AiHost(null, au);
        var triage = host.Get<ITicketTriage>();
        au.Script.Enqueue(r => au.Text("""{"category":"other","severity":"s1","confidence":0.9,"reasons":["Whole practice is down."]}"""));
        var ai = triage.Suggest("Invoice question", "Everything is broken", null, categories);
        Assert.Equal("s1", ai.Severity);
        Assert.Equal("other", ai.Category);
        Assert.StartsWith("AI:", ai.Reasons[0]);
        Assert.Equal("low", au.Requests.Single().Effort); // classification runs at low effort

        // A made-up category falls back to the keyword rules.
        au.Script.Enqueue(r => au.Text("""{"category":"nonsense","severity":"s1","confidence":0.9,"reasons":[]}"""));
        Assert.Equal("billing", triage.Suggest("Invoice question", "When is my invoice due?", null, categories).Category);

        // Switched off: rules only, nothing sent.
        using var off = new AiHost(s => s["Ai:Features:triage"] = "false", au);
        var before = au.Requests.Count;
        Assert.Equal("billing", off.Get<ITicketTriage>().Suggest("Invoice question", null, null, categories).Category);
        Assert.Equal(before, au.Requests.Count);
    }

    // ---------- The SDK adapter, against a fake HTTP handler ----------

    private sealed class CapturingHandler(string responseJson) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json"),
            };
        }
    }

    private static string Message(string stopReason, string text) => JsonSerializer.Serialize(new
    {
        id = "msg_test", type = "message", role = "assistant", model = "claude-opus-5-5",
        content = new object[] { new { type = "text", text } },
        stop_reason = stopReason, stop_sequence = (string?)null,
        usage = new { input_tokens = 12, output_tokens = 7 },
    });

    private static AiOptions Options(Dictionary<string, string?> values) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    [Fact]
    public async Task Claude_API_requests_use_Opus_5_5_with_effort_and_server_side_fallbacks()
    {
        var handler = new CapturingHandler(Message("end_turn", "Hello there"));
        var provider = ClaudeProvider.ForAnthropic(Options(new() { ["Ai:Anthropic:ApiKey"] = "test-not-a-real-key" }),
            new HttpClient(handler));

        var turn = await provider.SendAsync(new AiProviderRequest("Be brief.", [new AiProviderMessage("user", "Hi")], 500,
            "low", Sensitive: false), CancellationToken.None);

        Assert.True(turn.Ok);
        Assert.Equal("Hello there", turn.Text);
        Assert.Equal(12, turn.InputTokens);
        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        Assert.Equal("claude-opus-5-5", root.GetProperty("model").GetString());
        Assert.Equal("low", root.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("default", root.GetProperty("fallbacks").GetString());
        Assert.False(root.TryGetProperty("temperature", out _));
        Assert.False(root.TryGetProperty("top_p", out _));
        Assert.False(root.TryGetProperty("thinking", out _)); // adaptive by default on Opus 5.5
        Assert.Contains(ClaudeProvider.ServerSideFallbackBeta,
            string.Join(",", handler.Request!.Headers.GetValues("anthropic-beta")));
    }

    [Fact]
    public async Task A_refusal_or_cut_off_answer_is_not_treated_as_an_answer()
    {
        var options = Options(new() { ["Ai:Anthropic:ApiKey"] = "test-not-a-real-key" });
        var refused = await ClaudeProvider.ForAnthropic(options, new HttpClient(new CapturingHandler(Message("refusal", "partial"))))
            .SendAsync(new AiProviderRequest("s", [new AiProviderMessage("user", "Hi")], 500, "medium", Sensitive: false), CancellationToken.None);
        Assert.False(refused.Ok);
        Assert.Equal("", refused.Text);
        var cut = await ClaudeProvider.ForAnthropic(options, new HttpClient(new CapturingHandler(Message("max_tokens", "partial"))))
            .SendAsync(new AiProviderRequest("s", [new AiProviderMessage("user", "Hi")], 500, "medium", Sensitive: false), CancellationToken.None);
        Assert.False(cut.Ok);
        Assert.Equal("", cut.Text);
    }

    [Fact]
    public async Task Bedrock_requests_go_to_Sydney_with_the_Bedrock_model_id_and_no_server_side_fallbacks()
    {
        var handler = new CapturingHandler(Message("end_turn", "G'day"));
        var provider = ClaudeProvider.ForBedrock(Options(new()
        {
            ["Ai:Bedrock:ApiKey"] = "test-not-a-real-key", ["Ai:Bedrock:FallbackModel"] = "",
        }), new HttpClient(handler));

        var turn = await provider.SendAsync(new AiProviderRequest("s", [new AiProviderMessage("user", "Hi")], 500, "medium"),
            CancellationToken.None);

        Assert.True(turn.Ok);
        Assert.Contains("ap-southeast-2", handler.Request!.RequestUri!.Host);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("anthropic.claude-opus-5-5", body.RootElement.GetProperty("model").GetString());
        Assert.False(body.RootElement.TryGetProperty("fallbacks", out _));
        Assert.Equal("medium", body.RootElement.GetProperty("output_config").GetProperty("effort").GetString());
    }
}
