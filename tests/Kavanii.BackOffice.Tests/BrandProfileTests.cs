using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Knowledge;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>The Kavanii brand and product profile: defaults from the catalogue, prompt facts, draft checks, endpoints.</summary>
public sealed class BrandProfileTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static BrandProfile Profile(params BrandFeature[] features)
    {
        var p = BrandRules.Default();
        p.RestrictedTerms = "cure\nmiracle";
        p.FeaturesJson = BrandRules.SerializeFeatures(features);
        return p;
    }

    private static List<string> Ids(IEnumerable<StudioCheck> checks) => checks.Select(c => c.Id).ToList();

    // ---------- Rules ----------

    [Fact]
    public void Defaults_come_from_the_help_catalogue()
    {
        var features = BrandRules.Default().Features();
        Assert.Contains(features, f => f.Name == "Appointments" && f.Status == BrandFeatureStatuses.Available && f.Note is { Length: > 0 });
        Assert.Contains(features, f => f.Name == "Billing" && f.Status == BrandFeatureStatuses.Available);
        Assert.Contains(features, f => f.Name == "HICAPS terminals" && f.Status == BrandFeatureStatuses.NotAvailable);
        // Account housekeeping isn't marketed.
        Assert.DoesNotContain(features, f => f.Name == "Settings" || f.Name == "Support");
        Assert.Equal(features.Count, features.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(BrandRules.FeaturesFrom(AskKavanii.Bundled()).Count, features.Count);
    }

    [Fact]
    public void Prompt_facts_separate_available_coming_soon_and_not_offered()
    {
        var p = Profile(
            new BrandFeature("Online booking", BrandFeatureStatuses.Available, "Patients book online."),
            new BrandFeature("Patient app", BrandFeatureStatuses.ComingSoon, null),
            new BrandFeature("HICAPS terminals", BrandFeatureStatuses.NotAvailable, null, "hicaps"));
        p.ApprovedClaims = "Built in Australia";
        var facts = BrandRules.PromptFacts(p);
        Assert.Contains("Features available today:\n- Online booking: Patients book online.", facts);
        Assert.Contains("Coming soon (never present these as available today", facts);
        Assert.Contains("- Patient app", facts);
        Assert.Contains("Not offered (never say or imply Kavanii does these):\n- HICAPS terminals", facts);
        Assert.Contains("- Built in Australia", facts);
        Assert.Contains("Never use these words or phrases: cure, miracle", facts);
        Assert.Contains("Pricing: don't mention prices", facts);
    }

    [Fact]
    public void Drafts_presenting_unavailable_features_as_available_are_flagged()
    {
        var p = Profile(
            new BrandFeature("Patient app", BrandFeatureStatuses.ComingSoon, null),
            new BrandFeature("Prescriptions", BrandFeatureStatuses.NotAvailable, null, "prescri, e-script"),
            new BrandFeature("Online booking", BrandFeatureStatuses.Available, null));

        Assert.Contains("brand-coming-soon", Ids(BrandRules.Check(p, "Your patients can use the Kavanii patient app today.")));
        Assert.DoesNotContain("brand-coming-soon", Ids(BrandRules.Check(p, "A patient app is coming soon.")));
        Assert.Contains("brand-not-offered", Ids(BrandRules.Check(p, "Write prescriptions in seconds.")));
        Assert.DoesNotContain("brand-not-offered", Ids(BrandRules.Check(p, "Kavanii doesn't write prescriptions.")));
        Assert.Contains("brand-restricted", Ids(BrandRules.Check(p, "A miracle for your front desk.")));
        Assert.Empty(BrandRules.Check(p, "Patients book online, any time. Description of services."));
        Assert.All(BrandRules.Check(p, "Write prescriptions with the patient app."), c => Assert.Equal(StudioCheck.Error, c.Level));
    }

    [Fact]
    public void Invalid_profiles_are_refused()
    {
        var p = new BrandProfile();
        Assert.Equal("Enter the product name.", BrandRules.Apply(p, new BrandProfileRequest(null, null, null, null, null, null, null, null, null, null, null)));
        Assert.Contains("http", BrandRules.Apply(p, new BrandProfileRequest("Kavanii", null, "kavanii.com.au", null, null, null, null, null, null, null, null)));
        Assert.Contains("coming soon", BrandRules.Apply(p, new BrandProfileRequest("Kavanii", null, null, null, null, null, null, null, null, null,
            [new BrandFeature("X", "maybe", null)])));
        Assert.Contains("twice", BrandRules.Apply(p, new BrandProfileRequest("Kavanii", null, null, null, null, null, null, null, null, null,
            [new BrandFeature("X", "available", null), new BrandFeature("x", "available", null)])));
    }

    // ---------- Endpoints and wiring ----------

    private async Task ResetAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        await db.Set<BrandProfile>().ExecuteDeleteAsync();
    }

    private static object Request(string restricted, params object[] features) => new
    {
        productName = "Kavanii",
        summary = "Practice software for allied health.",
        websiteUrl = "https://www.kavanii.com.au",
        specialties = "Physiotherapy\nPodiatry\nPhysiotherapy",
        restrictedTerms = restricted,
        approvedClaims = "Built in Australia",
        features,
    };

    [Fact]
    public async Task Profile_is_read_by_sales_saved_by_marketing_and_audited()
    {
        await ResetAsync();
        try
        {
            var sales = await factory.SignedInClient(StaffRole.Sales);
            var marketing = await factory.SignedInClient(StaffRole.Marketing);
            var unsaved = await Json(await sales.GetAsync("/api/marketing/brand"));
            Assert.False(unsaved.GetProperty("saved").GetBoolean());
            Assert.True(unsaved.GetProperty("features").GetArrayLength() > 10);
            Assert.Contains("Approved facts about Kavanii", unsaved.GetProperty("prompt").GetString());

            Assert.Equal(HttpStatusCode.Forbidden, (await sales.PutAsJsonAsync("/api/marketing/brand", Request(""))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PutAsJsonAsync("/api/marketing/brand",
                Request("", new { name = "Patient app", status = "soon" }))).StatusCode);

            var saved = await Json(await marketing.PutAsJsonAsync("/api/marketing/brand",
                Request("miracle", new { name = "Patient app", status = "coming-soon", note = "Due 2027" })));
            Assert.True(saved.GetProperty("saved").GetBoolean());
            Assert.Equal("Physiotherapy\nPodiatry", saved.GetProperty("specialties").GetString());
            Assert.Equal(1, saved.GetProperty("features").GetArrayLength());

            var check = await Json(await sales.PostAsJsonAsync("/api/marketing/brand/check",
                new { text = "The best patient app, a miracle for clinics." }));
            var ids = check.GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("id").GetString()).ToList();
            Assert.Contains("brand-coming-soon", ids);
            Assert.Contains("brand-restricted", ids);
            Assert.Contains("claims", ids);

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            Assert.True(await db.AuditEvents.AnyAsync(a => a.Action == MarketingEndpoints.BrandAuditAction));
        }
        finally { await ResetAsync(); }
    }

    [Fact]
    public async Task Content_drafts_are_checked_against_the_profile_and_ai_drafts_use_it()
    {
        await ResetAsync();
        var ai = new RecordingAi();
        var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IAiClient>(ai)));
        try
        {
            var author = await factory.SignedInClient(StaffRole.Marketing);
            var other = await factory.SignedInClient(StaffRole.Marketing);
            Assert.Equal(HttpStatusCode.OK, (await author.PutAsJsonAsync("/api/marketing/brand",
                Request("", new { name = "Patient app", status = "coming-soon" }))).StatusCode);

            var d = await Json(await author.PostAsJsonAsync("/api/marketing/content",
                new { type = "blog", title = "Meet the Kavanii patient app", body = "Patients can now book in the patient app." }));
            var id = d.GetProperty("draft").GetProperty("id").GetGuid();
            Assert.Contains(d.GetProperty("checks").EnumerateArray(), c => c.GetProperty("id").GetString() == "brand-coming-soon");
            await author.PostAsync($"/api/marketing/content/{id}/submit", null);
            var refused = await other.PostAsync($"/api/marketing/content/{id}/approve", null);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Contains("coming soon", await refused.Content.ReadAsStringAsync());

            // Saying it's coming soon fixes it.
            await author.PutAsJsonAsync($"/api/marketing/content/{id}",
                new { title = "Coming soon: the Kavanii patient app", body = "A patient app is coming soon." });
            await author.PostAsync($"/api/marketing/content/{id}/submit", null);
            Assert.Equal(HttpStatusCode.OK, (await other.PostAsync($"/api/marketing/content/{id}/approve", null)).StatusCode);

            // AI drafts are written from the profile.
            var aiAuthor = await SignedIn(app, StaffRole.Marketing);
            var made = await aiAuthor.PostAsJsonAsync("/api/marketing/content/ai-draft", new { type = "blog", brief = "No-shows" });
            Assert.Equal(HttpStatusCode.OK, made.StatusCode);
            var request = Assert.Single(ai.Requests, r => r.Purpose == "content-draft");
            Assert.Contains("Coming soon (never present these as available today", request.System);
            Assert.Contains("- Patient app", request.System);
            Assert.Contains("patient information", request.System);
        }
        finally { await ResetAsync(); }
    }

    /// <summary>Signs in through <paramref name="app"/> (the app with the fake AI).</summary>
    private static async Task<HttpClient> SignedIn(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app, StaffRole role)
    {
        const string password = "correct-horse-battery-1";
        var secret = Totp.NewSecret();
        string email;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.IPasswordHasher<StaffUser>>();
            var protector = scope.ServiceProvider.GetRequiredService<MfaSecretProtector>();
            var user = new StaffUser
            {
                Email = $"brand-{Guid.NewGuid():N}@kavanii.test", Name = "Brand " + role, Role = role,
                CreatedUtc = DateTime.UtcNow, MfaEnabled = true, MfaSecret = protector.Protect(Base32.Encode(secret)),
            };
            user.PasswordHash = hasher.HashPassword(user, password);
            db.StaffUsers.Add(user);
            await db.SaveChangesAsync();
            email = user.Email;
        }
        var client = app.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false,
        });
        client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email, password });
        step.EnsureSuccessStatusCode();
        var token = (await Json(step)).GetProperty("mfaToken").GetString();
        (await client.PostAsJsonAsync("/api/auth/mfa",
            new { mfaToken = token, code = Totp.ComputeAt(secret, DateTimeOffset.UtcNow) })).EnsureSuccessStatusCode();
        return client;
    }

    private sealed class RecordingAi : IAiClient
    {
        public List<AiRequest> Requests { get; } = [];
        public bool IsConfigured => true;

        public Task<AiResult> CompleteAsync(AiRequest request, CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            return Task.FromResult(new AiResult(true, "# A draft\n\nPatients book online.", null, "fake"));
        }
    }
}
