using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// Growth powered by OpenAI: Growth features route to OpenAI (never customer-sensitive ones), AI drafts whole campaigns
/// (still needing approval), and each campaign's content mode (Fully AI / your graphics with AI copy / fully manual) decides
/// how its content is made.
/// </summary>
public sealed class GrowthAiTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    // ---------- Routing ----------

    [Fact]
    public void Growth_features_go_to_openai_and_sensitive_ones_never_do()
    {
        var openAi = new FakeAiProvider(AiOptions.OpenAi, australianHosted: false);
        var claude = new FakeAiProvider(AiOptions.Anthropic, australianHosted: false);
        var bedrock = new FakeAiProvider(AiOptions.Bedrock, australianHosted: true);
        using var host = new AiHost(s => s["Ai:DefaultProvider"] = "anthropic", claude, bedrock, openAi);
        var router = host.Get<AiRouter>();

        Assert.Equal("openai", router.Choose(false, AiPurposes.MarketingStudio)!.Name);
        Assert.Equal("openai", router.Choose(false, AiPurposes.MarketingCampaign)!.Name);
        Assert.Equal("openai", router.Choose(false, AiPurposes.SeoKeywords)!.Name);
        // D15: people's details (lead scoring) and anything not marked as public stay in Australia.
        Assert.Equal("bedrock", router.Choose(false, "lead-score")!.Name);
        Assert.Equal("bedrock", router.Choose(false)!.Name);
        // Customer-sensitive requests stay in Australia whatever the feature asks for.
        Assert.Equal("bedrock", router.Choose(true, AiPurposes.MarketingStudio)!.Name);
        Assert.Equal("bedrock", router.Choose(true, AiPurposes.Triage)!.Name);
    }

    [Fact]
    public void Growth_falls_back_to_normal_routing_until_openai_is_set_up_and_can_be_pinned()
    {
        var openAiOff = new FakeAiProvider(AiOptions.OpenAi, australianHosted: false, configured: false);
        var claude = new FakeAiProvider(AiOptions.Anthropic, australianHosted: false);
        using (var host = new AiHost(null, claude, openAiOff))
            Assert.Equal("anthropic", host.Get<AiRouter>().Choose(false, AiPurposes.MarketingStudio)!.Name);

        var openAi = new FakeAiProvider(AiOptions.OpenAi, australianHosted: false);
        using (var host = new AiHost(s =>
               {
                   s["Ai:Growth:Provider"] = "anthropic";
                   s["Ai:Providers:review-reply"] = "openai";
                   s["Ai:Providers:content-draft"] = "anthropic";
               }, claude, openAi))
        {
            var router = host.Get<AiRouter>();
            Assert.Equal("anthropic", router.Choose(false, AiPurposes.MarketingStudio)!.Name);
            Assert.Equal("anthropic", router.Choose(false, "content-draft")!.Name);
            // D15: a pin can't send review replies (people's names and words) outside Australia; with no Australian
            // provider set up, there's nothing to use.
            Assert.Null(router.Choose(false, "review-reply"));
        }
    }

    // ---------- AI-created campaigns ----------

    [Fact]
    public async Task Ai_drafts_a_whole_campaign_with_openai_and_it_still_needs_approval()
    {
        var openAi = new FakeAiProvider(AiOptions.OpenAi, australianHosted: false);
        var claude = new FakeAiProvider(AiOptions.Anthropic, australianHosted: false);
        using var host = new AiHost(null, claude, openAi);
        openAi.Script.Enqueue(_ => openAi.Text(JsonSerializer.Serialize(new
        {
            name = "Queensland online bookings push",
            objective = "Get 30 Queensland physio clinics to book a demo of online bookings.",
            offer = "Kavanii online bookings",
            audience = "Physio practice owners and managers in Queensland",
            targetConversion = "30 demo bookings",
            callToAction = "Book a demo",
            channels = new[] { "linkedin", "email", "not-a-channel" },
            contentMode = "ai-text",
            imagePrompt = "A bright, calm clinic reception with a tablet showing a calendar",
            plan = "Key messages:\n- Patients book any time\nWeek 1:\n- LinkedIn post",
        })));
        var m = await host.SignedIn(StaffRole.Marketing);

        var tooShort = await m.PostAsJsonAsync("/api/marketing/programs/ai-draft", new { goal = "demos" });
        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);

        var r = await m.PostAsJsonAsync("/api/marketing/programs/ai-draft", new
        {
            goal = "Get 30 physio clinics in Queensland to book a demo of online bookings before March", budget = 2000m,
        });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var campaign = (await Json(r)).GetProperty("campaign");
        Assert.Equal("draft", campaign.GetProperty("status").GetString());
        Assert.True(campaign.GetProperty("aiDrafted").GetBoolean());
        Assert.Equal("Queensland online bookings push", campaign.GetProperty("name").GetString());
        Assert.Equal("ai-text", campaign.GetProperty("contentMode").GetString());
        Assert.Equal(["linkedin", "email"], campaign.GetProperty("channels").EnumerateArray().Select(c => c.GetString()!).ToArray());
        Assert.Equal(2000m, campaign.GetProperty("budget").GetDecimal());
        Assert.StartsWith("Key messages:", campaign.GetProperty("plan").GetString());
        Assert.Contains("tablet", campaign.GetProperty("imagePrompt").GetString());

        // Went to OpenAI with a JSON schema, not to Claude; logged under the campaign feature.
        Assert.Single(openAi.Requests);
        Assert.Empty(claude.Requests);
        Assert.NotNull(openAi.Requests.Single().JsonSchema);
        Assert.Contains("Queensland", openAi.Requests.Single().Messages[0].Text);
        Assert.True(await host.WithDb(db => db.Set<AiUsage>().AnyAsync(u =>
            u.Purpose == AiPurposes.MarketingCampaign && u.Provider == AiOptions.OpenAi && u.Ok)));

        // No content until a person approves it.
        var id = campaign.GetProperty("id").GetGuid();
        var package = await m.PostAsJsonAsync($"/api/marketing/programs/{id}/package", new { channels = new[] { "linkedin" } });
        Assert.Equal(HttpStatusCode.Forbidden, package.StatusCode);
    }

    [Fact]
    public async Task Choices_made_before_asking_ai_win_and_a_bad_answer_creates_nothing()
    {
        var openAi = new FakeAiProvider(AiOptions.OpenAi, australianHosted: false);
        using var host = new AiHost(null, openAi);
        openAi.Script.Enqueue(_ => openAi.Text("""{"name":"Reminders","channels":["sms"],"contentMode":"ai-full","plan":"- go"}"""));
        openAi.Script.Enqueue(_ => openAi.Text("Sorry, I can't plan that."));
        var m = await host.SignedIn(StaffRole.Marketing);

        var r = await m.PostAsJsonAsync("/api/marketing/programs/ai-draft", new
        {
            goal = "Fewer no-shows for podiatry clinics using reminders", channels = new[] { "facebook" }, contentMode = "manual",
        });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var campaign = (await Json(r)).GetProperty("campaign");
        Assert.Equal("manual", campaign.GetProperty("contentMode").GetString());
        Assert.Equal("facebook", campaign.GetProperty("channels")[0].GetString());

        var before = await host.WithDb(db => db.Set<MarketingProgram>().CountAsync());
        var bad = await m.PostAsJsonAsync("/api/marketing/programs/ai-draft", new { goal = "Fewer no-shows for podiatry clinics" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, bad.StatusCode);
        Assert.Equal(before, await host.WithDb(db => db.Set<MarketingProgram>().CountAsync()));

        var badMode = await m.PostAsJsonAsync("/api/marketing/programs/ai-draft", new { goal = "Fewer no-shows for clinics", contentMode = "half" });
        Assert.Equal(HttpStatusCode.BadRequest, badMode.StatusCode);
    }

    // ---------- Content modes ----------

    private static async Task<Guid> ApprovedProgram(HttpClient author, HttpClient approver, string? mode)
    {
        var r = await author.PostAsJsonAsync("/api/marketing/programs", new
        {
            name = "Mode test " + Guid.NewGuid().ToString("N")[..6], objective = "More demos", channels = new[] { "linkedin" },
            landingUrl = "https://kavanii.com.au/start", contentMode = mode,
        });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var id = (await Json(r)).GetProperty("campaign").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/marketing/programs/{id}/submit", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await approver.PostAsync($"/api/marketing/programs/{id}/approve", null)).StatusCode);
        return id;
    }

    [Fact]
    public async Task The_campaign_content_mode_decides_who_writes_and_who_designs()
    {
        var a = await factory.SignedInClient(StaffRole.Marketing);
        var b = await factory.SignedInClient(StaffRole.Marketing);

        var unknown = await a.PostAsJsonAsync("/api/marketing/programs", new { name = "x", channels = new[] { "email" }, contentMode = "robots" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        // Fully manual: AI copy and AI graphics are refused; your own copy works (default image when none chosen).
        var manual = await ApprovedProgram(a, b, "manual");
        var aiCopy = await a.PostAsJsonAsync($"/api/marketing/programs/{manual}/package", new { copySource = "ai" });
        Assert.Equal(HttpStatusCode.BadRequest, aiCopy.StatusCode);
        Assert.Contains("Fully manual", (await Json(aiCopy)).GetProperty("title").GetString() ?? (await Json(aiCopy)).ToString());
        var aiImage = await a.PostAsJsonAsync($"/api/marketing/programs/{manual}/package", new { imageSource = "ai" });
        Assert.Equal(HttpStatusCode.BadRequest, aiImage.StatusCode);
        var mine = await a.PostAsJsonAsync($"/api/marketing/programs/{manual}/package", new
        {
            items = new[] { new { channel = "linkedin", body = "Reminders that help patients turn up." } },
        });
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        var item = (await Json(mine)).GetProperty("detail").GetProperty("items")[0];
        Assert.Equal("user", item.GetProperty("copySource").GetString());
        Assert.Equal("default", item.GetProperty("imageSource").GetString());

        // Your graphics, AI copy: you must choose the graphic; an AI graphic isn't allowed.
        var aiText = await ApprovedProgram(a, b, "ai-text");
        var noImage = await a.PostAsJsonAsync($"/api/marketing/programs/{aiText}/package", new { });
        Assert.Equal(HttpStatusCode.BadRequest, noImage.StatusCode);
        Assert.Contains("graphic", (await Json(noImage)).ToString());
        var wrong = await a.PostAsJsonAsync($"/api/marketing/programs/{aiText}/package", new { imageSource = "ai" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        // Fully AI: asking to write it yourself is refused.
        var full = await ApprovedProgram(a, b, "ai-full");
        var own = await a.PostAsJsonAsync($"/api/marketing/programs/{full}/package", new { copySource = "user" });
        Assert.Equal(HttpStatusCode.BadRequest, own.StatusCode);
        Assert.Equal(0, await factory.WithDb(db => db.Set<StudioItem>().CountAsync(i => i.ProgramId == full || i.ProgramId == aiText)));
    }

    [Fact]
    public void Content_modes_resolve_to_copy_and_image_sources()
    {
        Assert.Equal((CopySources.Ai, ImageSources.Ai, (string?)null), ContentModes.Resolve(ContentModes.AiFull, null, null, false));
        Assert.Equal((CopySources.Ai, ImageSources.User, (string?)null), ContentModes.Resolve(ContentModes.AiText, null, null, true));
        Assert.Equal((CopySources.User, ImageSources.User, (string?)null), ContentModes.Resolve(ContentModes.Manual, null, null, true));
        Assert.Equal((CopySources.User, ImageSources.None, (string?)null), ContentModes.Resolve(ContentModes.Manual, "user", "none", false));
        Assert.NotNull(ContentModes.Resolve(ContentModes.AiFull, "user", null, false).Problem);
        Assert.NotNull(ContentModes.Resolve(ContentModes.Manual, null, "ai", false).Problem);
        // No mode: the request chooses (the old behaviour).
        Assert.Equal((CopySources.User, ImageSources.Ai, (string?)null), ContentModes.Resolve(null, "user", "ai", false));
    }

    // ---------- The OpenAI provider (fake HTTP) ----------

    private sealed class FakeHttp(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request, body));
            return answer(request, body);
        }
    }

    private static HttpResponseMessage JsonResponse(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static AiOptions Options(Dictionary<string, string?>? extra = null)
    {
        var values = new Dictionary<string, string?> { ["Ai:OpenAI:ApiKey"] = "sk-test" };
        foreach (var (k, v) in extra ?? []) values[k] = v;
        return new AiOptions(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }

    [Fact]
    public async Task Openai_text_sends_chat_completions_and_reads_the_answer()
    {
        var http = new FakeHttp((_, _) => JsonResponse(new
        {
            model = "gpt-5-2026", choices = new[] { new { finish_reason = "stop", message = new { content = "{\"a\":1}" } } },
            usage = new { prompt_tokens = 12, completion_tokens = 7 },
        }));
        var provider = new OpenAiProvider(Options(), new HttpClient(http));
        Assert.True(provider.IsConfigured);
        Assert.False(provider.AustralianHosted);

        var turn = await provider.SendAsync(new AiProviderRequest("Be brief.", [new AiProviderMessage("user", "Hello")], 500,
            "medium", null, """{"type":"object"}""", Sensitive: false), CancellationToken.None);
        Assert.True(turn.Ok);
        Assert.Equal("{\"a\":1}", turn.Text);
        Assert.Equal((12, 7), (turn.InputTokens, turn.OutputTokens));

        var (request, body) = http.Calls.Single();
        Assert.Equal("https://api.openai.com/v1/chat/completions", request.RequestUri!.ToString());
        Assert.Equal("Bearer sk-test", request.Headers.Authorization!.ToString());
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("gpt-5", root.GetProperty("model").GetString());
        Assert.Equal("system", root.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("Hello", root.GetProperty("messages")[1].GetProperty("content").GetString());
        Assert.Equal(500, root.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal("medium", root.GetProperty("reasoning_effort").GetString());
        Assert.Equal("json_schema", root.GetProperty("response_format").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Openai_failures_become_plain_words()
    {
        var status = HttpStatusCode.Unauthorized;
        var http = new FakeHttp((_, _) => JsonResponse(new { error = new { message = "secret detail" } }, status));
        var provider = new OpenAiProvider(Options(new() { ["Ai:OpenAI:Model"] = "gpt-4.1" }), new HttpClient(http));
        var request = new AiProviderRequest("s", [new AiProviderMessage("user", "x")], 100, "low", Sensitive: false);

        var turn = await provider.SendAsync(request, CancellationToken.None);
        Assert.False(turn.Ok);
        Assert.Equal("The AI service refused this server's credentials.", turn.Error);
        Assert.DoesNotContain("reasoning_effort", http.Calls.Single().Body); // not a reasoning model

        status = HttpStatusCode.TooManyRequests;
        Assert.Contains("busy", (await provider.SendAsync(request, CancellationToken.None)).Error);

        var cut = new OpenAiProvider(Options(), new HttpClient(new FakeHttp((_, _) => JsonResponse(new
        {
            choices = new[] { new { finish_reason = "length", message = new { content = "half" } } },
        }))));
        Assert.Contains("cut off", (await cut.SendAsync(request, CancellationToken.None)).Error);

        var tools = await provider.SendAsync(request with
        {
            Tools = [new AiToolDefinition("t", "d", JsonDocument.Parse("{}").RootElement)],
        }, CancellationToken.None);
        Assert.False(tools.Ok);

        Assert.False(new OpenAiProvider(new AiOptions(new ConfigurationBuilder().Build())).IsConfigured);
    }

    [Fact]
    public async Task Openai_images_are_requested_in_kavanii_style_and_decoded()
    {
        var jpeg = MediaRules.Png(4, 4, (_, _) => (200, 100, 50)); // any valid image bytes
        var http = new FakeHttp((_, _) => JsonResponse(new
        {
            data = new[] { new { b64_json = Convert.ToBase64String(jpeg) } }, usage = new { input_tokens = 40, output_tokens = 1000 },
        }));
        var options = Options();
        var provider = new OpenAiProvider(options, new HttpClient(http));
        var generator = new OpenAiImageGenerator(provider, options, usage: null);
        Assert.True(generator.IsConfigured);

        var image = await generator.GenerateAsync("A calm clinic reception, call 0412 345 678", CancellationToken.None);
        Assert.False(image.IsSample);
        Assert.Equal("openai", image.Provider);
        Assert.Equal(jpeg, image.Data);

        var (request, body) = http.Calls.Single();
        Assert.Equal("https://api.openai.com/v1/images/generations", request.RequestUri!.ToString());
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("gpt-image-1", root.GetProperty("model").GetString());
        Assert.Equal("1536x1024", root.GetProperty("size").GetString());
        var prompt = root.GetProperty("prompt").GetString()!;
        Assert.StartsWith(OpenAiImageGenerator.StylePrefix, prompt);
        Assert.DoesNotContain("0412 345 678", prompt); // redacted

        // The generator is chosen automatically once OpenAI is set up, and can be switched off per feature.
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Ai:OpenAI:ApiKey"] = "k" }).Build();
        Assert.IsType<OpenAiImageGenerator>(ImageGenerators.From(config, provider, options));
        Assert.IsType<NotConfiguredImageGenerator>(ImageGenerators.From(new ConfigurationBuilder().Build()));
        var off = Options(new() { ["Ai:Features:marketing-image"] = "false" });
        Assert.False(new OpenAiImageGenerator(new OpenAiProvider(off, new HttpClient(http)), off, null).IsConfigured);

        var failing = new OpenAiProvider(options, new HttpClient(new FakeHttp((_, _) =>
            JsonResponse(new { error = new { message = "Your request was rejected by the safety system" } }, HttpStatusCode.BadRequest))));
        var ex = await Assert.ThrowsAsync<ImageGenerationException>(() =>
            new OpenAiImageGenerator(failing, options, null).GenerateAsync("x", CancellationToken.None));
        Assert.Contains("safety", ex.Message);
    }
}
