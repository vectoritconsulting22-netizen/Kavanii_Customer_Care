using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Kavanii.BackOffice.Api.Analytics;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Visitors;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// Ad-platform conversion feedback: tell GA4, Google Ads and Meta which visits became a trial and which became a paying
// practice, so their bidding optimises for customers rather than clicks. One row per practice, event and platform.
// Until a platform is set up, rows are recorded as "simulated" and nothing leaves the Back Office.

public sealed class AdConversion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }

    /// <summary>"trial" or "paid".</summary>
    public string Event { get; set; } = AdConversionEvents.Trial;

    /// <summary>One of <see cref="AdConversionPlatforms"/>.</summary>
    public string Platform { get; set; } = AdConversionPlatforms.Ga4;

    /// <summary>One of <see cref="AdConversionStatuses"/>.</summary>
    public string Status { get; set; } = AdConversionStatuses.Pending;

    public DateTime OccurredUtc { get; set; }
    public decimal? ValueDollars { get; set; }
    public string? Gclid { get; set; }
    public string? Fbclid { get; set; }
    public DateTime? ClickAtUtc { get; set; }
    public int Attempts { get; set; }
    public string? Message { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? SentUtc { get; set; }
}

public static class AdConversionEvents
{
    public const string Trial = "trial";
    public const string Paid = "paid";
}

public static class AdConversionPlatforms
{
    public const string Ga4 = "ga4";
    public const string GoogleAds = "google-ads";
    public const string Meta = "meta";
    public static readonly string[] All = [Ga4, GoogleAds, Meta];

    public static string Label(string p) => p switch { Ga4 => "Google Analytics 4", GoogleAds => "Google Ads", Meta => "Meta", _ => p };
}

public static class AdConversionStatuses
{
    public const string Pending = "pending";
    public const string Sent = "sent";
    public const string Simulated = "simulated";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
    public static readonly string[] All = [Pending, Sent, Simulated, Skipped, Failed];
}

public sealed class AdConversionConfiguration : IEntityTypeConfiguration<AdConversion>
{
    public void Configure(EntityTypeBuilder<AdConversion> e)
    {
        e.ToTable("AdConversions");
        e.HasKey(x => x.Id);
        e.Property(x => x.Event).HasMaxLength(10);
        e.Property(x => x.Platform).HasMaxLength(20);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.ValueDollars).HasPrecision(12, 2);
        e.Property(x => x.Gclid).HasMaxLength(200);
        e.Property(x => x.Fbclid).HasMaxLength(300);
        e.Property(x => x.Message).HasMaxLength(1000);
        e.HasIndex(x => new { x.AccountId, x.Event, x.Platform }).IsUnique();
        e.HasIndex(x => x.Status);
    }
}

/// <summary>The settings this needs (Settings → Growth → Conversion feedback).</summary>
public sealed record ConversionSettings(string? Ga4MeasurementId, string? Ga4ApiSecret, string? GoogleAdsTrialActionId,
    string? GoogleAdsPaidActionId, string? MetaPixelId, string? MetaAccessToken, string MetaApiVersion, bool MetaHashedEmail)
{
    public const string Ga4MeasurementIdKey = "Conversions:Ga4MeasurementId";
    public const string Ga4ApiSecretKey = "Conversions:Ga4ApiSecret";
    public const string GoogleAdsTrialActionKey = "Conversions:GoogleAdsTrialActionId";
    public const string GoogleAdsPaidActionKey = "Conversions:GoogleAdsPaidActionId";
    public const string MetaPixelIdKey = "Conversions:MetaPixelId";
    public const string MetaAccessTokenKey = "Conversions:MetaAccessToken";
    public const string MetaHashedEmailKey = "Conversions:MetaSendHashedEmail";

    public static ConversionSettings From(IConfiguration c)
    {
        static string? V(IConfiguration c, string key) => string.IsNullOrWhiteSpace(c[key]) ? null : c[key]!.Trim();
        return new ConversionSettings(V(c, Ga4MeasurementIdKey), V(c, Ga4ApiSecretKey), V(c, GoogleAdsTrialActionKey),
            V(c, GoogleAdsPaidActionKey), V(c, MetaPixelIdKey), V(c, MetaAccessTokenKey) ?? V(c, "MetaAds:AccessToken"),
            V(c, "MetaAds:ApiVersion") ?? "v23.0", string.Equals(V(c, MetaHashedEmailKey), "true", StringComparison.OrdinalIgnoreCase));
    }

    public bool Ga4Ready => Ga4MeasurementId is not null && Ga4ApiSecret is not null;
    public bool MetaReady => MetaPixelId is not null && MetaAccessToken is not null;
    public bool GoogleAdsReady(MarketingSettings s) => s.Ads.Connected && (GoogleAdsTrialActionId is not null || GoogleAdsPaidActionId is not null);
}

public sealed record AdConversionRunResult(int Queued, int Sent, int Simulated, int Skipped, int Failed);

public static class AdConversionRules
{
    /// <summary>How far back new trials and first payments are queued.</summary>
    public const int QueueDays = 30;

    /// <summary>Each platform's limit on how old a conversion may be.</summary>
    public static TimeSpan MaxAge(string platform) => platform switch
    {
        AdConversionPlatforms.Ga4 => TimeSpan.FromHours(72),
        AdConversionPlatforms.Meta => TimeSpan.FromDays(7),
        _ => TimeSpan.FromDays(90),
    };

    public const int MaxAttempts = 5;

    /// <summary>Meta's fbc value: fb.1.(click time in ms).(fbclid).</summary>
    public static string Fbc(string fbclid, DateTime clickUtc) =>
        $"fb.1.{new DateTimeOffset(DateTime.SpecifyKind(clickUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds()}.{fbclid}";

    /// <summary>SHA-256 of the trimmed, lower-case email, as Meta expects.</summary>
    public static string HashEmail(string email) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant()))).ToLowerInvariant();

    /// <summary>A stable, non-identifying GA4 client id for server-side events about a practice.</summary>
    public static string Ga4ClientId(Guid accountId) =>
        $"{Math.Abs(BitConverter.ToInt32(accountId.ToByteArray(), 0))}.{Math.Abs(BitConverter.ToInt32(accountId.ToByteArray(), 4))}";

    public static string OrderId(AdConversion c) => $"{c.AccountId:N}-{c.Event}";
}

public sealed class AdConversionService(BackOfficeDbContext db, IHttpClientFactory http, GoogleAdsManager googleAds,
    IConfiguration config, MarketingSettings marketing, TimeProvider clock, ILogger<AdConversionService> logger)
{
    public async Task<AdConversionRunResult> RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var queued = await QueueAsync(now, ct);
        var settings = ConversionSettings.From(config);
        var pending = await db.Set<AdConversion>().Where(c => c.Status == AdConversionStatuses.Pending || c.Status == AdConversionStatuses.Failed)
            .Where(c => c.Attempts < AdConversionRules.MaxAttempts).OrderBy(c => c.OccurredUtc).Take(500).ToListAsync(ct);
        int sent = 0, simulated = 0, skipped = 0, failed = 0;
        Dictionary<Guid, string?>? emails = null;
        foreach (var c in pending)
        {
            if (now - c.OccurredUtc > AdConversionRules.MaxAge(c.Platform))
            {
                Finish(c, AdConversionStatuses.Skipped, $"Older than {AdConversionPlatforms.Label(c.Platform)} accepts.", null);
                skipped++;
                continue;
            }
            try
            {
                switch (c.Platform)
                {
                    case AdConversionPlatforms.Ga4:
                        if (!settings.Ga4Ready) { Finish(c, AdConversionStatuses.Simulated, "GA4 isn't set up: add the measurement ID and API secret.", null); simulated++; break; }
                        await SendGa4Async(settings, c, ct);
                        Finish(c, AdConversionStatuses.Sent, null, now);
                        sent++;
                        break;
                    case AdConversionPlatforms.GoogleAds:
                        var action = c.Event == AdConversionEvents.Trial ? settings.GoogleAdsTrialActionId : settings.GoogleAdsPaidActionId;
                        if (c.Gclid is null) { Finish(c, AdConversionStatuses.Skipped, "No Google Ads click on record for this practice.", null); skipped++; break; }
                        if (!marketing.Ads.Connected || action is null)
                        {
                            Finish(c, AdConversionStatuses.Simulated, "Google Ads conversion upload isn't set up (connection and conversion action ID).", null);
                            simulated++;
                            break;
                        }
                        var error = await googleAds.UploadClickConversionAsync(marketing, action, c.Gclid, c.OccurredUtc, c.ValueDollars,
                            AdConversionRules.OrderId(c), ct);
                        if (error is null) { Finish(c, AdConversionStatuses.Sent, null, now); sent++; }
                        else { Fail(c, error); failed++; }
                        break;
                    case AdConversionPlatforms.Meta:
                        emails ??= await OwnerEmailsAsync(pending.Where(x => x.Platform == AdConversionPlatforms.Meta).Select(x => x.AccountId), ct);
                        var email = settings.MetaHashedEmail ? emails.GetValueOrDefault(c.AccountId) : null;
                        if (c.Fbclid is null && email is null) { Finish(c, AdConversionStatuses.Skipped, "No Meta click on record for this practice.", null); skipped++; break; }
                        if (!settings.MetaReady) { Finish(c, AdConversionStatuses.Simulated, "Meta Conversions API isn't set up: add the pixel (dataset) ID and token.", null); simulated++; break; }
                        await SendMetaAsync(settings, c, email, ct);
                        Finish(c, AdConversionStatuses.Sent, null, now);
                        sent++;
                        break;
                }
            }
            catch (Exception e) when (e is HttpRequestException or GoogleApiException or NotConnectedException or InvalidOperationException
                                          or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogInformation("Conversion {Id} to {Platform} failed: {Error}", c.Id, c.Platform, e.Message);
                Fail(c, e.Message);
                failed++;
            }
        }
        await db.SaveChangesAsync(ct);
        return new AdConversionRunResult(queued, sent, simulated, skipped, failed);
    }

    private static void Finish(AdConversion c, string status, string? message, DateTime? sentUtc)
    {
        c.Attempts++;
        c.Status = status;
        c.Message = message is { Length: > 1000 } ? message[..1000] : message;
        c.SentUtc = sentUtc;
    }

    private static void Fail(AdConversion c, string message) => Finish(c, AdConversionStatuses.Failed, message, null);

    /// <summary>Adds a row per platform for trials and first payments in the last 30 days that have none yet.</summary>
    public async Task<int> QueueAsync(DateTime now, CancellationToken ct)
    {
        var since = now.AddDays(-AdConversionRules.QueueDays);
        var accounts = await db.BillingAccounts.AsNoTracking()
            .Where(a => a.TrialStartedUtc >= since || a.FirstPaidUtc >= since)
            .Select(a => new { a.Id, a.TrialStartedUtc, a.FirstPaidUtc }).ToListAsync(ct);
        if (accounts.Count == 0) return 0;
        var ids = accounts.Select(a => a.Id).ToList();
        var existing = (await db.Set<AdConversion>().AsNoTracking().Where(c => ids.Contains(c.AccountId))
            .Select(c => new { c.AccountId, c.Event, c.Platform }).ToListAsync(ct))
            .Select(c => (c.AccountId, c.Event, c.Platform)).ToHashSet();

        // Click ids: from the website sessions of the account's leads.
        var leads = await db.Set<Lead>().AsNoTracking().Where(l => l.LinkedAccountId != null && ids.Contains(l.LinkedAccountId.Value))
            .Select(l => new { l.Id, Account = l.LinkedAccountId!.Value }).ToListAsync(ct);
        var leadIds = leads.Select(l => l.Id).ToList();
        var clicks = await db.Set<WebSession>().AsNoTracking()
            .Where(s => s.LeadId != null && leadIds.Contains(s.LeadId.Value) && (s.Gclid != null || s.Fbclid != null))
            .Select(s => new { LeadId = s.LeadId!.Value, s.Gclid, s.Fbclid, s.ClickAtUtc, s.StartedUtc }).ToListAsync(ct);
        var month = RevenueMonths.Of(now);
        var mrr = await db.Set<MrrSnapshot>().AsNoTracking().Where(s => s.Month == month && ids.Contains(s.AccountId))
            .Select(s => new { s.AccountId, s.MrrCents }).ToListAsync(ct);

        var added = 0;
        foreach (var a in accounts)
        {
            var mine = leads.Where(l => l.Account == a.Id).Select(l => l.Id).ToHashSet();
            var myClicks = clicks.Where(c => mine.Contains(c.LeadId)).OrderByDescending(c => c.ClickAtUtc ?? c.StartedUtc).ToList();
            var g = myClicks.FirstOrDefault(c => c.Gclid is not null);
            var f = myClicks.FirstOrDefault(c => c.Fbclid is not null);
            void Add(string evt, DateTime at, decimal? value)
            {
                foreach (var p in AdConversionPlatforms.All)
                {
                    if (existing.Contains((a.Id, evt, p))) continue;
                    db.Set<AdConversion>().Add(new AdConversion
                    {
                        AccountId = a.Id, Event = evt, Platform = p, OccurredUtc = at, ValueDollars = value, Gclid = g?.Gclid,
                        Fbclid = f?.Fbclid, ClickAtUtc = f?.ClickAtUtc ?? f?.StartedUtc ?? g?.ClickAtUtc, CreatedUtc = now,
                    });
                    added++;
                }
            }
            if (a.TrialStartedUtc is { } trial && trial >= since) Add(AdConversionEvents.Trial, trial, null);
            if (a.FirstPaidUtc is { } paid && paid >= since)
            {
                var monthly = mrr.FirstOrDefault(m => m.AccountId == a.Id)?.MrrCents;
                // Value: a year of the subscription, so the platforms bid on customer value rather than a flat count.
                Add(AdConversionEvents.Paid, paid, monthly is > 0 ? Math.Round(monthly.Value * 12 / 100m, 2) : null);
            }
        }
        await db.SaveChangesAsync(ct);
        return added;
    }

    private async Task<Dictionary<Guid, string?>> OwnerEmailsAsync(IEnumerable<Guid> accountIds, CancellationToken ct)
    {
        var ids = accountIds.Distinct().ToList();
        var contacts = await db.Set<CustomerContact>().AsNoTracking().Where(c => ids.Contains(c.AccountId) && c.Email != null)
            .Select(c => new { c.AccountId, c.Email, c.IsPrimary, c.Role }).ToListAsync(ct);
        return ids.ToDictionary(id => id, id => contacts.Where(c => c.AccountId == id)
            .OrderByDescending(c => c.IsPrimary).ThenByDescending(c => c.Role == ContactRoles.Owner).Select(c => c.Email).FirstOrDefault());
    }

    private async Task SendGa4Async(ConversionSettings s, AdConversion c, CancellationToken ct)
    {
        var parameters = new JsonObject { ["transaction_id"] = AdConversionRules.OrderId(c), ["engagement_time_msec"] = 1 };
        if (c.ValueDollars is { } v)
        {
            parameters["value"] = (double)v;
            parameters["currency"] = "AUD";
        }
        var body = new JsonObject
        {
            ["client_id"] = AdConversionRules.Ga4ClientId(c.AccountId),
            ["timestamp_micros"] = new DateTimeOffset(DateTime.SpecifyKind(c.OccurredUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds() * 1000,
            ["events"] = new JsonArray(new JsonObject
            {
                ["name"] = c.Event == AdConversionEvents.Trial ? "kavanii_trial_started" : "kavanii_paying_practice",
                ["params"] = parameters,
            }),
        };
        var url = "https://www.google-analytics.com/mp/collect?measurement_id=" + Uri.EscapeDataString(s.Ga4MeasurementId!) +
                  "&api_secret=" + Uri.EscapeDataString(s.Ga4ApiSecret!);
        using var client = http.CreateClient();
        using var response = await client.PostAsync(url, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"GA4 answered {(int)response.StatusCode}.");
    }

    private async Task SendMetaAsync(ConversionSettings s, AdConversion c, string? email, CancellationToken ct)
    {
        var user = new JsonObject();
        if (c.Fbclid is not null) user["fbc"] = AdConversionRules.Fbc(c.Fbclid, c.ClickAtUtc ?? c.OccurredUtc);
        if (email is not null) user["em"] = new JsonArray(AdConversionRules.HashEmail(email));
        var custom = new JsonObject();
        if (c.ValueDollars is { } v)
        {
            custom["value"] = (double)v;
            custom["currency"] = "AUD";
        }
        var body = new JsonObject
        {
            ["data"] = new JsonArray(new JsonObject
            {
                ["event_name"] = c.Event == AdConversionEvents.Trial ? "StartTrial" : "Subscribe",
                ["event_time"] = new DateTimeOffset(DateTime.SpecifyKind(c.OccurredUtc, DateTimeKind.Utc)).ToUnixTimeSeconds(),
                ["event_id"] = AdConversionRules.OrderId(c),
                ["action_source"] = "website",
                ["user_data"] = user,
                ["custom_data"] = custom,
            }),
        };
        var url = $"https://graph.facebook.com/{s.MetaApiVersion}/{Uri.EscapeDataString(s.MetaPixelId!)}/events";
        using var client = http.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new("Bearer", s.MetaAccessToken);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Meta answered {(int)response.StatusCode}. {(text.Length <= 300 ? text : text[..300])}");
        }
    }

    public static async Task DailyAsync(IServiceProvider sp, CancellationToken ct)
    {
        try { await sp.GetRequiredService<AdConversionService>().RunAsync(ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("Conversions").LogWarning(e, "Conversion feedback didn't run.");
        }
    }
}

public static partial class MarketingEndpoints
{
    private static void MapConversionEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/conversions", ConversionsView);
        manage.MapPost("/conversions/run", RunConversions);
    }

    private static async Task<IResult> ConversionsView(BackOfficeDbContext db, IConfiguration config, MarketingSettings marketing,
        TimeProvider clock, CancellationToken ct)
    {
        var s = ConversionSettings.From(config);
        var since = Now(clock).AddDays(-90);
        var rows = await db.Set<AdConversion>().AsNoTracking().Where(c => c.CreatedUtc >= since).ToListAsync(ct);
        var ids = rows.Select(r => r.AccountId).Distinct().ToList();
        var names = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.PracticeName, ct);
        return Results.Ok(new
        {
            platforms = AdConversionPlatforms.All.Select(p => new
            {
                key = p, label = AdConversionPlatforms.Label(p),
                ready = p switch { AdConversionPlatforms.Ga4 => s.Ga4Ready, AdConversionPlatforms.Meta => s.MetaReady, _ => s.GoogleAdsReady(marketing) },
                counts = AdConversionStatuses.All.ToDictionary(st => st, st => rows.Count(r => r.Platform == p && r.Status == st)),
            }),
            recent = rows.OrderByDescending(r => r.OccurredUtc).Take(200).Select(r => new
            {
                r.Id, r.AccountId, practiceName = names.GetValueOrDefault(r.AccountId) ?? "Unknown practice", r.Event, r.Platform,
                platformLabel = AdConversionPlatforms.Label(r.Platform), r.Status, r.OccurredUtc, r.ValueDollars,
                hasClick = r.Platform == AdConversionPlatforms.GoogleAds ? r.Gclid != null : r.Platform == AdConversionPlatforms.Meta ? r.Fbclid != null : true,
                r.Message, r.SentUtc,
            }),
            notes = new[]
            {
                "Each trial and first payment in the last 30 days is reported once to each platform. Paid conversions carry a year of the subscription as their value.",
                "Google Ads needs the visit's gclid and Meta its fbclid (kept from the landing page of tracked visitors); GA4 gets every one.",
                "A platform that isn't set up records the event as simulated: nothing leaves the Back Office. Set them up in Settings → Growth → Conversion feedback.",
                "Platforms only accept recent events: GA4 3 days, Meta 7 days, Google Ads 90 days. The daily upkeep sends them.",
            },
        });
    }

    private static async Task<IResult> RunConversions(System.Security.Claims.ClaimsPrincipal user, AdConversionService service, AuditLog audit,
        CancellationToken ct)
    {
        var result = await service.RunAsync(ct);
        await audit.WriteStaffAsync(user, "marketing.conversions", null, AuditStatus.Success, JobRunner.Describe(result) ?? "run");
        return Results.Ok(result);
    }
}
