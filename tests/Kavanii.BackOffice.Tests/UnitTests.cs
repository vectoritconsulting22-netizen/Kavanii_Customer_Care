using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Cli;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Tests;

public sealed class TotpTests
{
    private static readonly byte[] Rfc6238Seed = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData(59L, "94287082")]
    [InlineData(1111111109L, "07081804")]
    [InlineData(1111111111L, "14050471")]
    [InlineData(1234567890L, "89005924")]
    [InlineData(2000000000L, "69279037")]
    [InlineData(20000000000L, "65353130")]
    public void Matches_the_RFC_6238_SHA1_test_vectors(long unixTime, string expected8)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(unixTime);
        Assert.Equal(expected8, Totp.ComputeAt(Rfc6238Seed, time, digits: 8));
        Assert.Equal(expected8[2..], Totp.ComputeAt(Rfc6238Seed, time)); // 6-digit truncation of the same value
    }

    [Fact]
    public void Six_digit_code_at_59_seconds_is_287082_and_verifies_within_one_step()
    {
        var at59 = DateTimeOffset.FromUnixTimeSeconds(59);
        Assert.Equal("287082", Totp.ComputeAt(Rfc6238Seed, at59));
        Assert.True(Totp.Verify(Rfc6238Seed, "287082", at59));
        Assert.True(Totp.Verify(Rfc6238Seed, "287 082", at59.AddSeconds(30))); // one step later, with a space
        Assert.False(Totp.Verify(Rfc6238Seed, "287082", at59.AddSeconds(90))); // three steps later
        Assert.False(Totp.Verify(Rfc6238Seed, "28708", at59));
        Assert.False(Totp.Verify(Rfc6238Seed, null, at59));
    }

    [Fact]
    public void Base32_round_trips_and_matches_RFC_4648()
    {
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Base32.Encode(Rfc6238Seed));
        Assert.Equal(Rfc6238Seed, Base32.Decode("gezdgnbvgy3tqojqgezdgnbvgy3tqojq"));
        Assert.Equal("MZXW6YQ", Base32.Encode("foob"u8));
    }
}

public sealed class KavaniiClientTests
{
    private sealed class FakeKavanii : HttpMessageHandler
    {
        public int TokenCalls;
        public readonly List<string> Paths = [];
        public HttpStatusCode PingStatus = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Paths.Add(request.RequestUri!.PathAndQuery);
            if (request.RequestUri.AbsolutePath == "/service/token")
            {
                TokenCalls++;
                var form = await request.Content!.ReadAsStringAsync(ct);
                Assert.Contains("grant_type=client_credentials", form);
                Assert.Contains("client_id=backoffice", form);
                return JsonResponse(new { access_token = $"token-{TokenCalls}", token_type = "Bearer", expires_in = 900, scope = "practices.read" });
            }

            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            return request.RequestUri.AbsolutePath switch
            {
                "/service/v1/ping" when PingStatus != HttpStatusCode.OK => new HttpResponseMessage(PingStatus),
                "/service/v1/ping" => JsonResponse(new { service = "kavanii", clientId = "backoffice", scopes = new[] { "practices.read" }, time = "2026-11-30T10:00:00Z" }),
                "/service/v1/practices" => JsonResponse(new { page = 1, pageSize = 100, total = 1, items = new[] { new { practiceId = Guid.Empty, name = "City Physio", subscriptionId = (string?)null, subscriptionStatus = "trial", createdUtc = "2026-01-01T00:00:00Z" } } }),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = "not_found" }) },
            };
        }

        private static HttpResponseMessage JsonResponse(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    }

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static KavaniiServiceClient Create(FakeKavanii handler, FakeClock clock, KavaniiTokenCache cache, string? baseUrl = "https://kavanii.test/") =>
        new(new HttpClient(handler), new StaticOptions(new KavaniiOptions { BaseUrl = baseUrl, ClientId = "backoffice", ClientSecret = "s3cret" }), cache, clock);

    private sealed class StaticOptions(KavaniiOptions value) : IOptionsMonitor<KavaniiOptions>
    {
        public KavaniiOptions CurrentValue => value;
        public KavaniiOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<KavaniiOptions, string?> listener) => null;
    }

    [Fact]
    public async Task Caches_the_token_until_60_seconds_before_expiry()
    {
        var handler = new FakeKavanii();
        var clock = new FakeClock();
        var cache = new KavaniiTokenCache();

        var ping = await Create(handler, clock, cache).PingAsync();
        Assert.Equal("kavanii", ping.Service);
        await Create(handler, clock, cache).GetPracticesAsync(search: "city physio");
        Assert.Equal(1, handler.TokenCalls);
        Assert.Contains("/service/v1/practices?page=1&pageSize=100&search=city%20physio", handler.Paths);

        clock.Now = clock.Now.AddSeconds(900 - 61);
        await Create(handler, clock, cache).PingAsync();
        Assert.Equal(1, handler.TokenCalls);

        clock.Now = clock.Now.AddSeconds(2); // now inside the last 60 seconds
        await Create(handler, clock, cache).PingAsync();
        Assert.Equal(2, handler.TokenCalls);
    }

    [Fact]
    public async Task Unknown_practice_summary_is_null()
    {
        var summary = await Create(new FakeKavanii(), new FakeClock(), new KavaniiTokenCache()).GetPracticeSummaryAsync(Guid.NewGuid());
        Assert.Null(summary);
    }

    [Fact]
    public async Task A_401_gets_one_retry_with_a_fresh_token_then_a_plain_error()
    {
        var handler = new FakeKavanii { PingStatus = HttpStatusCode.Unauthorized };
        var error = await Assert.ThrowsAsync<KavaniiServiceException>(() =>
            Create(handler, new FakeClock(), new KavaniiTokenCache()).PingAsync());
        Assert.Equal(2, handler.TokenCalls);
        Assert.DoesNotContain("s3cret", error.Message);
    }
}

public sealed class ConnectionEndpointTests
{
    [Fact]
    public async Task Not_configured_gives_a_plain_message_not_an_error()
    {
        using var factory = new BackOfficeFactory();
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var response = await admin.GetAsync("/api/connections/kavanii");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("configured").GetBoolean());
        Assert.False(body.GetProperty("reachable").GetBoolean());
        Assert.Contains("Not set up yet", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Unreachable_gives_a_plain_message_not_an_error()
    {
        using var factory = new BackOfficeFactory();
        factory.Settings["Kavanii:BaseUrl"] = "http://127.0.0.1:9"; // nothing listens here
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-secret";
        var admin = await factory.SignedInClient(StaffRole.Admin);

        var body = await (await admin.GetAsync("/api/connections/kavanii")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("configured").GetBoolean());
        Assert.False(body.GetProperty("reachable").GetBoolean());
        Assert.Equal("backoffice", body.GetProperty("clientId").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("error").GetString()));
        Assert.DoesNotContain("test-only-secret", body.ToString());
    }
}

public sealed class CreateStaffCommandTests
{
    [Fact]
    public async Task Refuses_a_missing_or_short_password_and_creates_an_admin_otherwise()
    {
        using var factory = new BackOfficeFactory();
        var args = new[] { "--email", "First.Admin@Kavanii.test", "--name", "First Admin", "--role", "Admin" };

        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(2, await CreateStaffCommand.RunAsync(factory.Services, args, null, output, error));
        Assert.Equal(2, await CreateStaffCommand.RunAsync(factory.Services, args, "short-pass", output, error));
        Assert.Contains("BACKOFFICE_NEW_PASSWORD", error.ToString());

        Assert.Equal(0, await CreateStaffCommand.RunAsync(factory.Services, args, "a-long-enough-password", output, error));
        var user = await factory.WithDb(db => db.StaffUsers.SingleAsync(u => u.Email == "first.admin@kavanii.test"));
        Assert.Equal(StaffRole.Admin, user.Role);
        Assert.False(user.MfaEnabled);
        Assert.DoesNotContain("a-long-enough-password", output.ToString());

        Assert.Equal(1, await CreateStaffCommand.RunAsync(factory.Services, args, "a-long-enough-password", output, error));

        var signIn = await factory.Client().PostAsJsonAsync("/api/auth/sign-in",
            new { email = "first.admin@kavanii.test", password = "a-long-enough-password" });
        Assert.Equal("enrol", (await signIn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("step").GetString());
    }
}

public sealed class StartupTests
{
    [Fact]
    public void A_short_signing_key_stops_the_app_from_starting()
    {
        using var factory = new BackOfficeFactory();
        factory.Settings["ServiceApi:SigningKey"] = "too-short";
        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("ServiceApi:SigningKey", error.ToString());
    }

    [Fact]
    public void The_development_placeholder_key_is_refused_outside_development()
    {
        using var factory = new BackOfficeFactory();
        factory.Settings["Session:SigningKey"] = "DEV-ONLY-session-signing-key-not-for-real-use-0001";
        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("development placeholder", error.ToString());
    }
}

public sealed class RateLimitTests
{
    [Fact]
    public async Task Sign_in_and_token_calls_are_rate_limited_per_ip()
    {
        using var factory = new BackOfficeFactory();
        factory.Settings["RateLimiting:AuthPermitsPerMinute"] = "3";
        var client = factory.Client();

        for (var i = 0; i < 3; i++)
        {
            var r = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = "x@kavanii.test", password = "nope-nope-nope" });
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        var limited = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = "x@kavanii.test", password = "nope-nope-nope" });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        var token = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "client_credentials" }));
        Assert.Equal(HttpStatusCode.TooManyRequests, token.StatusCode);
    }
}
