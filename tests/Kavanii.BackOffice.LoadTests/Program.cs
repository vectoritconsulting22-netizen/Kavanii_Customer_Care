using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Tests;

// Kavanii Back Office load test: an in-process host (TestServer, SQLite file), never a remote server.
// Usage: dotnet run -c Release --project tests/Kavanii.BackOffice.LoadTests -- [--seconds 10] [--concurrency 16] [--accounts 300]
var seconds = Arg("--seconds", 10);
var concurrency = Arg("--concurrency", 16);
var accountCount = Arg("--accounts", 300);
const string webhookSecret = "whsec_loadtest_only_not_a_real_secret";

// Point the in-process host at the API project folder (the test project finds it through its own deps file).
var apiFolder = FindApiFolder();
Environment.SetEnvironmentVariable("ASPNETCORE_TEST_CONTENTROOT_KAVANII_BACKOFFICE_API", apiFolder);

var kavanii = new StubKavanii();
using var factory = new BackOfficeFactory { UseRealStripeGateway = true, KavaniiHandler = kavanii };
factory.Settings["Stripe:SecretKey"] = "sk_test_loadtest_not_real"; // never called: the scenarios make no Stripe API calls
factory.Settings["Stripe:WebhookSecret"] = webhookSecret;
factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
factory.Settings["Kavanii:ClientId"] = "backoffice";
factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
factory.Settings["Logging:LogLevel:Default"] = "Warning";
factory.Settings["Logging:LogLevel:Microsoft.AspNetCore"] = "Warning";

Console.WriteLine($"Seeding {accountCount} synthetic accounts...");
var random = new Random(42);
var statuses = new[] { BillingStatuses.Active, BillingStatuses.Active, BillingStatuses.Active, BillingStatuses.Trial,
    BillingStatuses.PastDue, BillingStatuses.CancellationScheduled, BillingStatuses.Cancelled };
var plans = new[] { "KAV101", "KAV102", "KAV105", "KAV106", "KAV107" };
var paying = new List<BillingAccount>();
for (var i = 0; i < accountCount; i++)
{
    var status = statuses[random.Next(statuses.Length)];
    var created = DateTime.UtcNow.AddDays(-random.Next(10, 700));
    var account = await factory.SeedAccount(a =>
    {
        a.PracticeName = $"Load Test Practice {i:000}";
        a.Status = status;
        a.PlanCode = plans[random.Next(plans.Length)];
        a.CreatedUtc = created;
        a.TrialEndsUtc = status == BillingStatuses.Trial ? DateTime.UtcNow.AddDays(7) : null;
        a.FirstPaidUtc = status == BillingStatuses.Trial ? null : created.AddDays(14);
        a.CancelledUtc = status == BillingStatuses.Cancelled ? DateTime.UtcNow.AddDays(-random.Next(1, 300)) : null;
        a.StripeCustomerId = $"cus_load{i:000}";
    });
    if (BillingStatuses.IsPaying(status)) paying.Add(account);
}

var admin = await factory.SignedInClient(StaffRole.Admin);
var service = await factory.BillingServiceClient();
var signInStaff = await factory.SeedStaff(StaffRole.Sales);
// Warm up: the first look works out the revenue snapshots and the risk scores.
(await admin.GetAsync("/api/revenue/summary")).EnsureSuccessStatusCode();
(await admin.GetAsync("/api/retention/")).EnsureSuccessStatusCode();

var scenarios = new (string Name, Func<int, Task<HttpResponseMessage>> Send)[]
{
    ("Staff sign-in (password step)", _ => factory.Client().PostAsJsonAsync("/api/auth/sign-in",
        new { email = signInStaff.Email, password = signInStaff.Password })),
    ("Dashboard (GET /api/dashboard)", _ => admin.GetAsync("/api/dashboard")),
    ("Revenue summary (GET /api/revenue/summary)", _ => admin.GetAsync("/api/revenue/summary?compare=previous")),
    ("Retention list (GET /api/retention/)", _ => admin.GetAsync("/api/retention/")),
    ("Stripe webhook, signed (POST /webhooks/stripe)", n => Webhook(factory, paying[n % paying.Count], n)),
    ("Service API subscription (GET /api/v1/practices/{id}/subscription)",
        n => service.GetAsync($"/api/v1/practices/{paying[n % paying.Count].PracticeId}/subscription")),
};

var results = new List<string>();
foreach (var (name, send) in scenarios)
{
    for (var i = 0; i < 20; i++) (await send(i)).Dispose(); // warm-up, not measured
    var latencies = new System.Collections.Concurrent.ConcurrentBag<double>();
    var errors = 0;
    var counter = 0;
    var stop = Stopwatch.StartNew();
    var until = TimeSpan.FromSeconds(seconds);
    await Task.WhenAll(Enumerable.Range(0, concurrency).Select(async _ =>
    {
        while (stop.Elapsed < until)
        {
            var n = Interlocked.Increment(ref counter);
            var sw = Stopwatch.StartNew();
            try
            {
                using var response = await send(n);
                sw.Stop();
                if (!response.IsSuccessStatusCode) Interlocked.Increment(ref errors);
            }
            catch (Exception)
            {
                sw.Stop();
                Interlocked.Increment(ref errors);
            }
            latencies.Add(sw.Elapsed.TotalMilliseconds);
        }
    }));
    stop.Stop();
    var sorted = latencies.Order().ToArray();
    double P(double q) => sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(q * sorted.Length) - 1)];
    var line = string.Create(CultureInfo.InvariantCulture,
        $"| {name} | {sorted.Length} | {sorted.Length / stop.Elapsed.TotalSeconds:0.0} | {P(0.50):0.0} | {P(0.95):0.0} | {P(0.99):0.0} | {errors} |");
    results.Add(line);
    Console.WriteLine(line);
}

Console.WriteLine();
Console.WriteLine($"Concurrency {concurrency}, {seconds}s per scenario, {accountCount} accounts ({paying.Count} paying), " +
                  $"{Environment.ProcessorCount} logical CPUs, .NET {Environment.Version}.");
Console.WriteLine("| Scenario | Requests | Requests/sec | p50 ms | p95 ms | p99 ms | Errors |");
Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|");
foreach (var r in results) Console.WriteLine(r);
return 0;

static string FindApiFolder()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
    {
        var candidate = Path.Combine(dir.FullName, "src", "Kavanii.BackOffice.Api");
        if (Directory.Exists(candidate)) return candidate;
    }
    throw new DirectoryNotFoundException("Run this from inside the kavanii-backoffice repository.");
}

int Arg(string name, int fallback)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var v) ? v : fallback;
}

// A Stripe "invoice.paid" event for a paying account, signed the way Stripe signs (t=..., v1=HMAC-SHA256).
static Task<HttpResponseMessage> Webhook(BackOfficeFactory factory, BillingAccount account, int n)
{
    var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var body =
        "{\"id\":\"evt_load_" + n + "_" + Guid.NewGuid().ToString("N") + "\",\"object\":\"event\"," +
        "\"api_version\":\"2025-01-27.acacia\",\"created\":" + created + ",\"livemode\":false,\"pending_webhooks\":0," +
        "\"request\":{\"id\":null,\"idempotency_key\":null},\"type\":\"invoice.paid\"," +
        "\"data\":{\"object\":{\"id\":\"in_load_" + n + "\",\"object\":\"invoice\",\"customer\":\"" +
        account.StripeCustomerId + "\",\"status\":\"paid\",\"amount_paid\":9350,\"currency\":\"aud\"}}}";
    var payload = $"{created}.{body}";
    var signature = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("whsec_loadtest_only_not_a_real_secret"),
        Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/stripe")
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
    request.Headers.Add("Stripe-Signature", $"t={created},v1={signature}");
    return factory.Client(withHeader: false).SendAsync(request);
}
