using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Microsoft.Extensions.Configuration;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// D15: customer, financial, support and internal data only goes to AI hosted in an allowed Australian region. Only the
/// marketing features marked as public business information may use AI outside Australia.
/// </summary>
public sealed class AiResidencyTests
{
    private static AiOptions Options(Dictionary<string, string?> values) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    /// <summary>Counts calls and fails the test if anything is actually sent.</summary>
    private sealed class NoCalls : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }

    private static AiProviderRequest Request(bool sensitive) =>
        new("s", [new AiProviderMessage("user", "Patient Jane Citizen owes $120")], 100, "low", Sensitive: sensitive);

    [Fact]
    public void Only_Sydney_and_Melbourne_are_allowed_and_the_list_can_only_narrow_it()
    {
        var defaults = Options([]);
        Assert.Equal(["ap-southeast-2", "ap-southeast-4"], defaults.AllowedRegions);
        Assert.True(defaults.RegionAllowed("ap-southeast-2"));
        Assert.True(defaults.RegionAllowed("AP-SOUTHEAST-4"));
        Assert.False(defaults.RegionAllowed("us-east-1"));
        Assert.False(defaults.RegionAllowed(null));

        var sydneyOnly = Options(new() { [AiOptions.AllowedRegionsKey] = "ap-southeast-2" });
        Assert.Equal(["ap-southeast-2"], sydneyOnly.AllowedRegions);
        Assert.False(sydneyOnly.RegionAllowed("ap-southeast-4"));

        // An overseas region in the list is ignored (and reported), never allowed.
        var widened = Options(new() { [AiOptions.AllowedRegionsKey] = "us-east-1, ap-southeast-2" });
        Assert.Equal(["ap-southeast-2"], widened.AllowedRegions);
        Assert.Equal(["us-east-1"], widened.IgnoredRegions);
        Assert.False(widened.RegionAllowed("us-east-1"));
    }

    [Fact]
    public async Task Bedrock_outside_the_allowed_regions_refuses_sensitive_requests_without_sending_anything()
    {
        var handler = new NoCalls();
        var provider = ClaudeProvider.ForBedrock(Options(new()
        {
            ["Ai:Bedrock:Enabled"] = "true", ["Ai:Bedrock:Region"] = "us-east-1", ["Ai:Bedrock:ApiKey"] = "test-not-a-real-key",
            ["Ai:Bedrock:FallbackModel"] = "",
        }), new HttpClient(handler));

        Assert.False(provider.AustralianHosted);
        var turn = await provider.SendAsync(Request(sensitive: true), CancellationToken.None);
        Assert.False(turn.Ok);
        Assert.Equal(AiProviderTurn.OutsideAustralia, turn.Error);
        Assert.Equal(0, handler.Calls);

        // Melbourne, when only Sydney is on the list, isn't Australian-hosted for this purpose either.
        var melbourne = ClaudeProvider.ForBedrock(Options(new()
        {
            ["Ai:Bedrock:Enabled"] = "true", ["Ai:Bedrock:Region"] = "ap-southeast-4", [AiOptions.AllowedRegionsKey] = "ap-southeast-2",
        }), new HttpClient(handler));
        Assert.False(melbourne.AustralianHosted);
        Assert.True(ClaudeProvider.ForBedrock(Options(new() { ["Ai:Bedrock:Region"] = "ap-southeast-4" })).AustralianHosted);
    }

    [Fact]
    public async Task Claude_API_and_OpenAI_refuse_anything_sensitive_without_sending_it()
    {
        var handler = new NoCalls();
        var claude = ClaudeProvider.ForAnthropic(Options(new() { ["Ai:Anthropic:ApiKey"] = "test-not-a-real-key" }), new HttpClient(handler));
        Assert.Equal(AiProviderTurn.OutsideAustralia, (await claude.SendAsync(Request(true), CancellationToken.None)).Error);

        var openAi = new OpenAiProvider(Options(new() { ["Ai:OpenAI:ApiKey"] = "sk-test" }), new HttpClient(handler));
        Assert.Equal(AiProviderTurn.OutsideAustralia, (await openAi.SendAsync(Request(true), CancellationToken.None)).Error);

        // A request left unmarked counts as sensitive.
        Assert.True(new AiProviderRequest("s", [], 1, "low").Sensitive);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Features_not_marked_public_stay_in_Australia_even_when_the_caller_did_not_flag_them()
    {
        var overseas = new FakeAiProvider(AiOptions.Anthropic, australianHosted: false);
        var openAi = new FakeAiProvider(AiOptions.OpenAi, australianHosted: false);
        var au = new FakeAiProvider(AiOptions.Bedrock, australianHosted: true);
        using var host = new AiHost(s => s["Ai:DefaultProvider"] = "anthropic", overseas, au, openAi);
        var router = host.Get<AiRouter>();

        foreach (var purpose in new[] { "lead-score", "lead-handover", "review-reply", "review-sentiment", "brand-new-feature" })
        {
            Assert.True(router.MustStayInAustralia(false, purpose), purpose);
            Assert.Equal("bedrock", router.Choose(false, purpose)!.Name);
            var result = await router.CompleteAsync(new AiRequest(purpose, "s", [new AiMessage("user", "Hi")]), CancellationToken.None);
            Assert.True(result.Ok, purpose);
        }
        Assert.Empty(overseas.Requests);
        Assert.Empty(openAi.Requests);
        Assert.All(au.Requests, r => Assert.True(r.Sensitive)); // the provider is told too

        // Public marketing features may go overseas, and say so to the provider.
        Assert.False(router.MustStayInAustralia(false, "content-draft"));
        Assert.Equal("openai", router.Choose(false, "content-draft")!.Name);
        Assert.True((await router.CompleteAsync(new AiRequest("content-draft", "s", [new AiMessage("user", "Hi")]),
            CancellationToken.None)).Ok);
        Assert.False(Assert.Single(openAi.Requests).Sensitive);
        // ...but not when the caller marks the request as holding customer details.
        Assert.True(router.MustStayInAustralia(true, "content-draft"));
    }

    [Fact]
    public async Task The_website_chat_uses_OpenAI_but_customers_in_app_chats_stay_in_Australia()
    {
        var openAi = new FakeAiProvider(AiOptions.OpenAi, australianHosted: false);
        var au = new FakeAiProvider(AiOptions.Bedrock, australianHosted: true);
        using (var host = new AiHost(_ => { }, au, openAi))
        {
            var router = host.Get<AiRouter>();
            foreach (var purpose in AiPurposes.WebsiteVisitorChat)
            {
                Assert.False(router.MustStayInAustralia(true, purpose), purpose);
                Assert.Equal("openai", router.Choose(true, purpose)!.Name);
            }
            Assert.True((await router.CompleteAsync(new AiRequest(AiPurposes.WebsiteChat, "s", [new AiMessage("user", "Hi")],
                CustomerSensitive: true), CancellationToken.None)).Ok);
            Assert.False(Assert.Single(openAi.Requests).Sensitive); // so the OpenAI provider accepts it
            // Customers' in-app chat and everything else customer-sensitive still go only to Australia.
            Assert.True(router.MustStayInAustralia(true, AiPurposes.ChatAgent));
            Assert.Equal("bedrock", router.Choose(true, AiPurposes.ChatAgent)!.Name);
            Assert.Equal("bedrock", router.Choose(true, "lead-score")!.Name);
        }

        // Switched off (for the website chat, or all offshore AI): back to Australia only.
        foreach (var key in new[] { AiOptions.WebsiteChatOffshoreKey, AiOptions.OffshoreEnabledKey })
        {
            using var off = new AiHost(s => s[key] = "false", au, openAi);
            Assert.Equal("bedrock", off.Get<AiRouter>().Choose(true, AiPurposes.WebsiteChat)!.Name);
            Assert.True(off.Get<AiRouter>().MustStayInAustralia(true, "chat-insights"));
        }
        Assert.Equal(AiDataClasses.WebsiteVisitor, AiPurposeCatalogue.Find(AiPurposes.WebsiteChat)!.DataClass);
    }

    [Fact]
    public void Offshore_AI_can_be_switched_off_for_everything_or_one_feature()
    {
        var overseas = new FakeAiProvider(AiOptions.OpenAi, australianHosted: false);
        var au = new FakeAiProvider(AiOptions.Bedrock, australianHosted: true);

        using (var off = new AiHost(s => s[AiOptions.OffshoreEnabledKey] = "false", au, overseas))
        {
            var router = off.Get<AiRouter>();
            Assert.Equal("bedrock", router.Choose(false, "content-draft")!.Name);
            Assert.Equal("bedrock", router.Choose(false, AiPurposes.MarketingStudio)!.Name);
        }

        using (var one = new AiHost(s => s["Ai:Offshore:content-draft"] = "false", au, overseas))
        {
            var router = one.Get<AiRouter>();
            Assert.Equal("bedrock", router.Choose(false, "content-draft")!.Name);
            Assert.Equal("openai", router.Choose(false, AiPurposes.MarketingStudio)!.Name);
        }

        // With no Australian provider and offshore off, nothing is chosen rather than going overseas.
        using var none = new AiHost(s => s[AiOptions.OffshoreEnabledKey] = "false", overseas);
        Assert.Null(none.Get<AiRouter>().Choose(false, "content-draft"));
    }

    [Fact]
    public void Campaign_graphics_stop_when_offshore_AI_is_off()
    {
        var on = Options(new() { ["Ai:OpenAI:ApiKey"] = "sk-test" });
        Assert.True(new OpenAiImageGenerator(new OpenAiProvider(on, new HttpClient(new NoCalls())), on, null).IsConfigured);

        var off = Options(new() { ["Ai:OpenAI:ApiKey"] = "sk-test", [AiOptions.OffshoreEnabledKey] = "false" });
        var generator = new OpenAiImageGenerator(new OpenAiProvider(off, new HttpClient(new NoCalls())), off, null);
        Assert.False(generator.IsConfigured);
        Assert.False(string.IsNullOrWhiteSpace(generator.Message));
    }

    [Fact]
    public void Every_AI_feature_is_in_the_catalogue_and_only_marketing_ones_are_public()
    {
        var purposes = AiPurposeCatalogue.All.Select(p => p.Purpose).ToList();
        Assert.Equal(purposes.Count, purposes.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        // Each named purpose in code has a catalogue entry.
        var named = typeof(AiPurposes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!);
        foreach (var p in named) Assert.Contains(p, purposes);

        // The public list in the catalogue is exactly the router's public list.
        var publicInCatalogue = AiPurposeCatalogue.All.Where(p => p.DataClass == AiDataClasses.PublicMarketing)
            .Select(p => p.Purpose).Order().ToList();
        Assert.Equal(AiPurposes.PublicMarketing.Order().ToList(), publicInCatalogue);
        Assert.All(AiPurposeCatalogue.All, p => Assert.False(string.IsNullOrWhiteSpace(p.Sends)));
        foreach (var sensitive in new[] { "triage", "chat-agent", "insights-ask", "customer-health", "lead-score", "review-reply", "phone-agent" })
            Assert.Equal(AiDataClasses.AustraliaOnly, AiPurposeCatalogue.Find(sensitive)!.DataClass);
    }

    [Fact]
    public async Task The_AI_status_screen_shows_the_allowed_regions_and_each_feature_class()
    {
        using var host = new AiHost(s => s[AiOptions.AllowedRegionsKey] = "ap-southeast-2,eu-west-1",
            new FakeAiProvider(AiOptions.Bedrock, true));
        var client = await host.SignedIn(StaffRole.Admin);
        var status = await client.GetFromJsonAsync<JsonElement>("/api/ai/status");
        Assert.Equal(["ap-southeast-2"], status.GetProperty("allowedRegions").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(["eu-west-1"], status.GetProperty("ignoredRegions").EnumerateArray().Select(r => r.GetString()));
        var features = status.GetProperty("features").EnumerateArray().ToDictionary(f => f.GetProperty("purpose").GetString()!);
        Assert.Equal(AiDataClasses.AustraliaOnly, features["lead-score"].GetProperty("dataClass").GetString());
        Assert.True(features["lead-score"].GetProperty("customerSensitive").GetBoolean());
        Assert.Equal(AiDataClasses.PublicMarketing, features["content-draft"].GetProperty("dataClass").GetString());
        Assert.False(features["content-draft"].GetProperty("customerSensitive").GetBoolean());
    }
}
