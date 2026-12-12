using System.Net;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Kavanii.BackOffice.Api.Visitors;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Marketing → Live visitors: everyone browsing the website, with location and network name but never the IP.</summary>
public sealed class LiveVisitorsTests : IClassFixture<BackOfficeFactory>
{
    private const string Site = "https://kavanii.test";
    private readonly BackOfficeFactory factory;

    public LiveVisitorsTests(BackOfficeFactory factory)
    {
        this.factory = factory;
        factory.Settings[WebsiteChat.OriginsKey] = Site;
        factory.Settings["RateLimiting:PublicVisitPermitsPerMinute"] = "10000";
        ChatTestKit.HighLimits(factory);
    }

    private static string Key() => Convert.ToHexString(Guid.NewGuid().ToByteArray()).ToLowerInvariant()[..24];

    private async Task Visit(string session, params string[] paths)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/public/visits/events")
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                session, timeZone = "Australia/Sydney",
                events = paths.Select(p => (object)new { kind = WebEventKinds.PageView, url = Site + p, title = "Page " + p })
                    .Append(new { kind = WebEventKinds.Engaged, value = 15 }).ToArray(),
            }), Encoding.UTF8, "text/plain"),
        };
        request.Headers.Add("Origin", Site);
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Macintosh; Intel Mac OS X 14_0) AppleWebKit/605.1.15 Version/17.0 Safari/605.1.15");
        var response = await factory.Client(withHeader: false).SendAsync(request);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static JsonElement Find(JsonElement list, string path) =>
        list.EnumerateArray().Single(v => v.GetProperty("currentPath").GetString() == path);

    [Fact]
    public async Task A_visitor_who_never_chats_shows_as_on_the_site_now_with_the_page_they_are_on()
    {
        var page = $"/features/{Guid.NewGuid():N}";
        await Visit(Key(), "/", page);

        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var live = await ChatTestKit.Json(await marketing.GetAsync("/api/marketing/visitors/live"));
        var row = Find(live.GetProperty("online"), page);
        Assert.Equal("Page " + page, row.GetProperty("currentTitle").GetString());
        Assert.Equal(2, row.GetProperty("pageViews").GetInt32());
        Assert.Equal("Direct", row.GetProperty("channel").GetString());
        Assert.True(live.GetProperty("onlineCount").GetInt32() >= 1);

        // The visit's timeline, page by page.
        var detail = await ChatTestKit.Json(await marketing.GetAsync($"/api/marketing/visitors/{row.GetProperty("id").GetString()}"));
        Assert.Equal(["/", page], detail.GetProperty("events").EnumerateArray()
            .Where(e => e.GetProperty("kind").GetString() == WebEventKinds.PageView).Select(e => e.GetProperty("path").GetString()!).ToArray());
        Assert.Equal("Australia/Sydney", detail.GetProperty("timeZone").GetString());
    }

    [Fact]
    public async Task A_visitor_who_left_moves_to_earlier_today()
    {
        var session = Key();
        var page = $"/pricing/{Guid.NewGuid():N}";
        await Visit(session, page);
        await factory.WithDb(async db =>
        {
            (await db.Set<WebSession>().SingleAsync(s => s.Key == session)).LastSeenUtc = DateTime.UtcNow.AddMinutes(-20);
            return await db.SaveChangesAsync();
        });

        var sales = await factory.SignedInClient(StaffRole.Sales);
        var live = await ChatTestKit.Json(await sales.GetAsync("/api/marketing/visitors/live"));
        Assert.DoesNotContain(live.GetProperty("online").EnumerateArray(), v => v.GetProperty("currentPath").GetString() == page);
        Assert.False(Find(live.GetProperty("earlier"), page).GetProperty("online").GetBoolean());
    }

    [Fact]
    public async Task Only_marketing_and_sales_can_see_visitors()
    {
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/marketing/visitors/live")).StatusCode);
        var technical = await factory.SignedInClient(StaffRole.Technical);
        Assert.Equal(HttpStatusCode.Forbidden, (await technical.GetAsync("/api/marketing/visitors/live")).StatusCode);
    }

    private sealed class FakeNetworks(string name) : INetworkLookup
    {
        public System.Net.IPAddress? Asked { get; private set; }
        public string? Find(System.Net.IPAddress? ip)
        {
            Asked = ip;
            return name;
        }
    }

    [Fact]
    public async Task The_network_name_is_kept_and_the_ip_address_is_not()
    {
        var networks = new FakeNetworks("Telstra");
        var session = Key();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            var http = new DefaultHttpContext();
            http.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.45");
            http.Request.Headers.Origin = Site;
            http.Request.Headers.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/131.0 Safari/537.36";
            var recorder = new VisitRecorder(db, config, TimeProvider.System, networks);
            var outcome = await recorder.RecordAsync(http.Request,
                new VisitPost(session, null, null, [new VisitEventPost(WebEventKinds.PageView, Site + "/", null, "Home", null)]), default);
            Assert.Equal(VisitOutcome.Recorded, outcome);
        }
        Assert.Equal(IPAddress.Parse("203.0.113.45"), networks.Asked);
        var saved = await factory.WithDb(db => db.Set<WebSession>().AsNoTracking().SingleAsync(s => s.Key == session));
        Assert.Equal("Telstra", saved.Network);
        // Nothing on the visit holds the address.
        Assert.DoesNotContain("203.0.113.45", JsonSerializer.Serialize(saved));
    }

    [Theory]
    [InlineData("TPG Telecom Limited", "TPG Telecom")]
    [InlineData("Telstra Corporation Ltd", "Telstra Corporation")]
    [InlineData("Optus Internet Pty Ltd", "Optus Internet")]
    [InlineData("Amazon.com, Inc.", "Amazon.com")]
    [InlineData("  ", null)]
    public void Network_names_read_as_people_say_them(string raw, string? expected) =>
        Assert.Equal(expected, NetworkNames.Tidy(raw));

    [Theory]
    [InlineData("10.1.2.3", false)]
    [InlineData("192.168.0.10", false)]
    [InlineData("172.20.1.1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("203.0.113.45", true)]
    [InlineData("2001:4860:4860::8888", true)]
    public void Private_addresses_are_never_looked_up(string ip, bool lookedUp) =>
        Assert.Equal(lookedUp, MmdbNetworkLookup.Public(IPAddress.Parse(ip)));

    /// <summary>With the real database file (set KBO_ASN_DB to its path), a known address names its network.</summary>
    [Fact]
    public void The_real_database_names_a_known_network_when_it_is_there()
    {
        var path = Environment.GetEnvironmentVariable("KBO_ASN_DB");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [MmdbNetworkLookup.PathKey] = path }).Build();
        using var lookup = new MmdbNetworkLookup(config, Microsoft.Extensions.Logging.Abstractions.NullLogger<MmdbNetworkLookup>.Instance);
        Assert.True(lookup.Loaded);
        Assert.Contains("Google", lookup.Find(IPAddress.Parse("8.8.8.8")));
        Assert.Null(lookup.Find(IPAddress.Parse("192.168.1.1")));
    }
}
