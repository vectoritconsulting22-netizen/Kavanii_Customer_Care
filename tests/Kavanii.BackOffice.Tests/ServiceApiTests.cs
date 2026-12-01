using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

public sealed class ServiceApiTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private Task<HttpResponseMessage> RequestToken(Dictionary<string, string> form) =>
        factory.Client(withHeader: false).PostAsync("/connect/token", new FormUrlEncodedContent(form));

    private static Dictionary<string, string> Form(string secret = BackOfficeFactory.ServiceClientSecret,
        string clientId = BackOfficeFactory.ServiceClientId, string? scope = null, string grant = "client_credentials")
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = grant,
            ["client_id"] = clientId,
            ["client_secret"] = secret,
        };
        if (scope is not null) form["scope"] = scope;
        return form;
    }

    [Fact]
    public async Task Bad_secret_gives_401_invalid_client()
    {
        var response = await RequestToken(Form(secret: "wrong-secret"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("invalid_client", (await Json(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Unknown_client_gives_401_invalid_client()
    {
        var response = await RequestToken(Form(clientId: "someone-else"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("invalid_client", (await Json(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Unknown_scope_gives_400_invalid_scope()
    {
        var response = await RequestToken(Form(scope: "practices.read tickets.write"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_scope", (await Json(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Wrong_grant_type_and_missing_grant_type_give_400()
    {
        var wrong = await RequestToken(Form(grant: "password"));
        Assert.Equal("unsupported_grant_type", (await Json(wrong)).GetProperty("error").GetString());

        var form = Form();
        form.Remove("grant_type");
        var missing = await RequestToken(form);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("invalid_request", (await Json(missing)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Good_credentials_give_a_token_that_works_on_ping()
    {
        var response = await RequestToken(Form());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var body = await Json(response);
        Assert.Equal("Bearer", body.GetProperty("token_type").GetString());
        Assert.Equal(900, body.GetProperty("expires_in").GetInt32());
        Assert.Equal(BackOfficeFactory.ServiceClientScopes, body.GetProperty("scope").GetString()); // none asked = all

        var client = factory.Client(withHeader: false);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("access_token").GetString());
        var ping = await client.GetAsync("/api/v1/ping");
        Assert.Equal(HttpStatusCode.OK, ping.StatusCode);
        var pong = await Json(ping);
        Assert.Equal("backoffice", pong.GetProperty("service").GetString());
        Assert.Equal(BackOfficeFactory.ServiceClientId, pong.GetProperty("clientId").GetString());
        Assert.Equal(["practices.read", "subscriptions.read"],
            pong.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()!).ToArray());
        Assert.EndsWith("Z", pong.GetProperty("time").GetString());
    }

    [Fact]
    public async Task Asking_for_one_scope_gives_only_that_scope()
    {
        var token = await factory.ServiceToken("practices.read");
        var client = factory.Client(withHeader: false);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var pong = await Json(await client.GetAsync("/api/v1/ping"));
        Assert.Equal(["practices.read"], pong.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()!).ToArray());
    }

    [Fact]
    public async Task Ping_without_or_with_a_bad_token_gives_401()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.Client().GetAsync("/api/v1/ping")).StatusCode);

        var client = factory.Client(withHeader: false);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "abc.def.ghi");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/ping")).StatusCode);
    }

    [Fact]
    public async Task A_staff_cookie_never_works_on_the_service_api()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/v1/ping")).StatusCode);
    }

    [Fact]
    public async Task A_service_token_never_works_on_staff_endpoints()
    {
        var token = await factory.ServiceToken();
        var client = factory.Client();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/staff")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);

        // Even when smuggled in as the session cookie.
        var smuggled = factory.Client();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/staff");
        request.Headers.Add("Cookie", "kbo_session=" + token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await smuggled.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Service_calls_and_token_issuance_are_audited_without_bodies_or_secrets()
    {
        using var isolated = new BackOfficeFactory();
        var token = await isolated.ServiceToken();
        var client = isolated.Client(withHeader: false);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        await client.GetAsync("/api/v1/ping");

        var rows = await isolated.WithDb(db => db.AuditEvents.Where(e => e.ActorType == "service").OrderBy(e => e.Id).ToListAsync());
        Assert.Equal(2, rows.Count);

        Assert.Equal("service.token", rows[0].Action);
        Assert.Equal(BackOfficeFactory.ServiceClientId, rows[0].ActorId);
        Assert.Equal("200", rows[0].Status);

        Assert.Equal("service.call", rows[1].Action);
        Assert.Equal(BackOfficeFactory.ServiceClientId, rows[1].ActorId);
        Assert.Equal("GET /api/v1/ping", rows[1].Target);
        Assert.Equal("200", rows[1].Status);

        foreach (var row in rows)
        {
            var all = string.Join("|", row.ActorId, row.ActorName, row.Target, row.Detail);
            Assert.DoesNotContain(BackOfficeFactory.ServiceClientSecret, all);
            Assert.DoesNotContain(token, all);
            Assert.DoesNotContain("\"service\"", all); // no response body
        }
    }

    [Fact]
    public async Task Calls_without_a_valid_token_are_refused_but_not_audited()
    {
        // Anyone can make these, so a flood mustn't fill the audit log (they're logged as a warning instead).
        using var isolated = new BackOfficeFactory();
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await isolated.Client().GetAsync("/api/v1/ping")).StatusCode);
        Assert.False(await isolated.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == "service.call")));

        // A valid token without the scope is still audited (403).
        var client = isolated.Client(withHeader: false);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await isolated.ServiceToken());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/practices/{Guid.NewGuid()}/tickets")).StatusCode);
        var row = await isolated.WithDb(db => db.AuditEvents.SingleAsync(e => e.Action == "service.call"));
        Assert.Equal("403", row.Status);
        Assert.Equal(BackOfficeFactory.ServiceClientId, row.ActorId);
    }

    [Fact]
    public async Task The_service_api_and_webhooks_share_a_per_ip_limit()
    {
        using var limited = new BackOfficeFactory();
        limited.Settings["RateLimiting:ServicePermitsPerMinute"] = "3";
        var client = limited.Client(withHeader: false);
        for (var i = 0; i < 2; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/ping")).StatusCode);
        var email = new HttpRequestMessage(HttpMethod.Post, "/webhooks/email") { Content = new StringContent("{}") };
        email.Headers.Add("X-Email-Key", "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(email)).StatusCode);

        var limitedPing = await client.GetAsync("/api/v1/ping");
        Assert.Equal(HttpStatusCode.TooManyRequests, limitedPing.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsync("/webhooks/stripe", new StringContent("{}"))).StatusCode);

        // The staff app isn't held to it.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await limited.Client().GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Health_is_anonymous_and_checks_the_database()
    {
        var response = await factory.Client(withHeader: false).GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Json(response);
        Assert.Equal("ok", body.GetProperty("status").GetString());
        Assert.Equal("ok", body.GetProperty("database").GetString());
    }

    [Fact]
    public async Task No_clients_configured_means_the_token_endpoint_refuses_everything()
    {
        using var empty = new BackOfficeFactory();
        empty.Settings[$"ServiceApi:Clients:{BackOfficeFactory.ServiceClientId}:SecretSha256"] = "";
        var response = await empty.Client(withHeader: false).PostAsync("/connect/token", new FormUrlEncodedContent(Form()));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_api_paths_are_404_not_the_web_app()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await factory.Client().GetAsync("/api/nothing-here")).StatusCode);
    }
}
