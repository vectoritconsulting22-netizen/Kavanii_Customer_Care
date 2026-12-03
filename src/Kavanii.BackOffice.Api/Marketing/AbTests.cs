using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// Landing page A/B tests. Each variant is published to the website as its own page (the control at the page's own path,
// the others at path-b, path-c). Every variant carries a small split script: it gives each visitor a variant in a
// cookie (sending them to it if they landed on another), and records views, form starts and form sends to a public,
// rate-limited endpoint (one of each per visitor). A two-proportion z-test against the control, only after a minimum
// sample, says whether a variant has won. Deploying the winner republishes the page's own path with the winning
// content and no script: a person does it, and the publishing stop blocks it.

public static class AbTestStatuses
{
    public const string Draft = "draft";
    public const string Running = "running";
    public const string Stopped = "stopped";
    public const string Completed = "completed";
    public static readonly string[] All = [Draft, Running, Stopped, Completed];
}

public static class AbEventKinds
{
    public const string View = "view";
    public const string FormStart = "form-start";
    public const string Conversion = "conversion";
    public static readonly string[] All = [View, FormStart, Conversion];
}

public sealed class AbTest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>The page's slug on the website; the control is published here, variant b at slug-b and so on.</summary>
    public string Slug { get; set; } = "";

    public string? Hypothesis { get; set; }
    public string Status { get; set; } = AbTestStatuses.Draft;

    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public string? StartedBy { get; set; }
    public DateTime? EndedUtc { get; set; }

    public string? WinnerKey { get; set; }
    public string? DeployedBy { get; set; }
    public DateTime? DeployedUtc { get; set; }
    public string? DeployChangeUrl { get; set; }
    public string? Error { get; set; }

    public List<AbVariant> Variants { get; set; } = [];
}

public sealed class AbVariant
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TestId { get; set; }

    /// <summary>"a" (the control), "b", "c", "d".</summary>
    public string Key { get; set; } = "a";
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string Body { get; set; } = "";

    /// <summary>Where it's live (path on the site), once published.</summary>
    public string? Path { get; set; }
    public string? PublishedUrl { get; set; }
    public string? PublishedChangeUrl { get; set; }
    public DateTime? PublishedUtc { get; set; }
}

/// <summary>One visitor did one thing on one variant (stored once per visitor and kind).</summary>
public sealed class AbEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TestId { get; set; }
    public string VariantKey { get; set; } = "a";
    public string Kind { get; set; } = AbEventKinds.View;

    /// <summary>The random id in the visitor's cookie. Not linked to a person.</summary>
    public string Visitor { get; set; } = "";
    public DateTime OccurredUtc { get; set; }
}

public sealed class AbTestConfiguration : IEntityTypeConfiguration<AbTest>
{
    public void Configure(EntityTypeBuilder<AbTest> e)
    {
        e.ToTable("MarketingAbTests");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(200).IsRequired();
        e.Property(x => x.Slug).HasMaxLength(80).IsRequired();
        e.Property(x => x.Hypothesis).HasMaxLength(1000);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.Property(x => x.StartedBy).HasMaxLength(200);
        e.Property(x => x.WinnerKey).HasMaxLength(2);
        e.Property(x => x.DeployedBy).HasMaxLength(200);
        e.Property(x => x.DeployChangeUrl).HasMaxLength(500);
        e.Property(x => x.Error).HasMaxLength(1000);
        e.HasMany(x => x.Variants).WithOne().HasForeignKey(v => v.TestId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(x => x.Status);
    }
}

public sealed class AbVariantConfiguration : IEntityTypeConfiguration<AbVariant>
{
    public void Configure(EntityTypeBuilder<AbVariant> e)
    {
        e.ToTable("MarketingAbVariants");
        e.HasKey(x => x.Id);
        e.Property(x => x.Key).HasMaxLength(2).IsRequired();
        e.Property(x => x.Name).HasMaxLength(100).IsRequired();
        e.Property(x => x.Title).HasMaxLength(200).IsRequired();
        e.Property(x => x.Description).HasMaxLength(300);
        e.Property(x => x.Body).HasMaxLength(MarketingEndpoints.MaxPaste).IsRequired();
        e.Property(x => x.Path).HasMaxLength(200);
        e.Property(x => x.PublishedUrl).HasMaxLength(500);
        e.Property(x => x.PublishedChangeUrl).HasMaxLength(500);
        e.HasIndex(x => new { x.TestId, x.Key }).IsUnique();
    }
}

public sealed class AbEventConfiguration : IEntityTypeConfiguration<AbEvent>
{
    public void Configure(EntityTypeBuilder<AbEvent> e)
    {
        e.ToTable("MarketingAbEvents");
        e.HasKey(x => x.Id);
        e.Property(x => x.VariantKey).HasMaxLength(2).IsRequired();
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.Visitor).HasMaxLength(64).IsRequired();
        e.HasIndex(x => new { x.TestId, x.Visitor, x.Kind }).IsUnique();
        e.HasIndex(x => new { x.TestId, x.VariantKey, x.Kind });
    }
}

// ---------- Statistics ----------

public sealed record AbVariantStats(string Key, int Views, int FormStarts, int Conversions, double Rate, double? Lift, double? Z,
    double? PValue, bool Significant, string Verdict);

public sealed record AbResult(IReadOnlyList<AbVariantStats> Variants, string? WinnerKey, bool EnoughData, string Summary);

public static class AbStats
{
    /// <summary>Each variant needs this many visitors before any verdict.</summary>
    public const int MinViewsPerVariant = 200;

    /// <summary>And the pair compared this many conversions between them.</summary>
    public const int MinConversionsPerPair = 20;

    public const double Alpha = 0.05;

    /// <summary>Two-proportion z-test (pooled). Returns z and the two-sided p-value; null when either side has no visitors.</summary>
    public static (double Z, double P)? ZTest(int conversionsA, int viewsA, int conversionsB, int viewsB)
    {
        if (viewsA <= 0 || viewsB <= 0) return null;
        var pA = (double)conversionsA / viewsA;
        var pB = (double)conversionsB / viewsB;
        var pooled = (double)(conversionsA + conversionsB) / (viewsA + viewsB);
        var se = Math.Sqrt(pooled * (1 - pooled) * (1.0 / viewsA + 1.0 / viewsB));
        if (se == 0) return (0, 1);
        var z = (pB - pA) / se;
        return (z, 2 * (1 - NormalCdf(Math.Abs(z))));
    }

    /// <summary>Standard normal CDF (Abramowitz and Stegun 7.1.26, error under 1.5e-7).</summary>
    public static double NormalCdf(double x)
    {
        var t = 1 / (1 + 0.3275911 * Math.Abs(x) / Math.Sqrt(2));
        var erf = 1 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t *
            Math.Exp(-x * x / 2);
        return x >= 0 ? 0.5 * (1 + erf) : 0.5 * (1 - erf);
    }

    /// <summary>
    /// Each challenger against the control "a". With more than one challenger the threshold is split (Bonferroni). The
    /// winner is the best significant challenger; the control wins when every challenger is significantly worse.
    /// </summary>
    public static AbResult Evaluate(IReadOnlyList<(string Key, int Views, int FormStarts, int Conversions)> counts)
    {
        var control = counts.FirstOrDefault(c => c.Key == "a");
        var challengers = counts.Where(c => c.Key != "a").ToList();
        var alpha = Alpha / Math.Max(1, challengers.Count);
        var enough = counts.Count >= 2 && counts.All(c => c.Views >= MinViewsPerVariant);
        var stats = new List<AbVariantStats>();
        foreach (var c in counts.OrderBy(c => c.Key))
        {
            var rate = c.Views == 0 ? 0 : (double)c.Conversions / c.Views;
            if (c.Key == "a")
            {
                stats.Add(new(c.Key, c.Views, c.FormStarts, c.Conversions, rate, null, null, null, false, "Control"));
                continue;
            }
            var controlRate = control.Views == 0 ? 0 : (double)control.Conversions / control.Views;
            double? lift = controlRate > 0 ? (rate - controlRate) / controlRate : null;
            var test = ZTest(control.Conversions, control.Views, c.Conversions, c.Views);
            var pairEnough = c.Views >= MinViewsPerVariant && control.Views >= MinViewsPerVariant &&
                             c.Conversions + control.Conversions >= MinConversionsPerPair;
            var significant = pairEnough && test is { } t && t.P < alpha;
            var verdict = !pairEnough
                ? $"Not enough data yet (needs {MinViewsPerVariant} visitors each and {MinConversionsPerPair} conversions between them)"
                : !significant ? "No clear difference yet"
                : test!.Value.Z > 0 ? "Better than the control" : "Worse than the control";
            stats.Add(new(c.Key, c.Views, c.FormStarts, c.Conversions, rate, lift, test?.Z, test?.P, significant, verdict));
        }
        var better = stats.Where(s => s.Key != "a" && s.Significant && s.Z > 0).OrderByDescending(s => s.Rate).FirstOrDefault();
        string? winner = better?.Key;
        if (winner is null && challengers.Count > 0 && stats.Where(s => s.Key != "a").All(s => s.Significant && s.Z < 0)) winner = "a";
        var summary = winner is null
            ? enough ? "No winner yet: keep the test running." : $"Collecting data: each variant needs {MinViewsPerVariant} visitors."
            : winner == "a" ? "The control (A) beats every variant." : $"Variant {winner.ToUpperInvariant()} wins against the control.";
        return new AbResult(stats, winner, enough, summary);
    }
}

// ---------- Publishing and the split script ----------

public static partial class AbTests
{
    public const string AuditAction = "marketing.ab-test";
    public const string EventsPath = "/api/public/ab/events";
    public static readonly string[] Keys = ["a", "b", "c", "d"];

    public static string VariantSlug(AbTest t, string key) => key == "a" ? t.Slug : $"{t.Slug}-{key}";

    public static string VariantPath(WebsiteSettings w, AbTest t, string key) => $"{w.PagesUrlPrefix}/{VariantSlug(t, key)}";

    public static string ScriptUrl(string publicBase, Guid id) => $"{publicBase.TrimEnd('/')}/api/public/ab/{id:N}/split.js";

    public static string ScriptTag(string publicBase, AbTest t, string key) =>
        $"<script src=\"{ScriptUrl(publicBase, t.Id)}\" data-variant=\"{key}\" async></script>";

    /// <summary>The split script for a test: assigns, redirects, and records. Stopped tests do nothing; finished ones send visitors to the page itself.</summary>
    public static string Script(AbTest t, WebsiteSettings w, string publicBase)
    {
        var variants = JsonSerializer.Serialize(t.Variants.OrderBy(v => v.Key)
            .Select(v => new { k = v.Key, p = VariantPath(w, t, v.Key) }));
        var events = JsonSerializer.Serialize(publicBase.TrimEnd('/') + EventsPath);
        var control = JsonSerializer.Serialize(VariantPath(w, t, "a"));
        if (t.Status == AbTestStatuses.Completed)
            return "(function(){var s=document.currentScript,h=s&&s.getAttribute('data-variant');" +
                   $"if(h&&h!=='a'){{location.replace({control}+location.search+location.hash);}}}})();";
        if (t.Status != AbTestStatuses.Running) return "/* This test isn't running. */";
        return $$$"""
            (function(){
            var T="{{{t.Id:N}}}",V={{{variants}}},E={{{events}}};
            var s=document.currentScript,here=s&&s.getAttribute('data-variant');
            function ck(n){var m=document.cookie.match('(?:^|; )'+n+'=([^;]*)');return m?decodeURIComponent(m[1]):null;}
            function set(n,v){document.cookie=n+'='+v+';path=/;max-age=7776000;SameSite=Lax';}
            var vid=ck('kv_abv');
            if(!vid||!/^[A-Za-z0-9-]{8,64}$/.test(vid)){vid=(window.crypto&&crypto.randomUUID)?crypto.randomUUID():(Date.now().toString(36)+Math.random().toString(36).slice(2,12));set('kv_abv',vid);}
            var cn='kv_ab_'+T.slice(0,12),a=ck(cn);
            if(!a||!V.some(function(x){return x.k===a;})){a=V[Math.floor(Math.random()*V.length)].k;set(cn,a);}
            if(here&&a!==here){var to=V.filter(function(x){return x.k===a;})[0];if(to){location.replace(to.p+location.search+location.hash);return;}}
            function send(kind){try{fetch(E,{method:'POST',mode:'cors',keepalive:true,
            headers:{'Content-Type':'application/json','X-Requested-With':'backoffice'},
            body:JSON.stringify({testId:T,variant:a,kind:kind,visitor:vid})}).catch(function(){});}catch(e){}}
            send('view');var started=false;
            document.addEventListener('focusin',function(e){if(!started&&e.target&&e.target.form){started=true;send('form-start');}});
            document.addEventListener('submit',function(){send('conversion');});
            window.kavaniiAb={convert:function(){send('conversion');}};
            })();
            """;
    }

    /// <summary>Distinct visitors per variant and kind.</summary>
    public static async Task<List<(string Key, int Views, int FormStarts, int Conversions)>> CountsAsync(BackOfficeDbContext db,
        AbTest t, CancellationToken ct)
    {
        var rows = await db.Set<AbEvent>().AsNoTracking().Where(e => e.TestId == t.Id)
            .GroupBy(e => new { e.VariantKey, e.Kind }).Select(g => new { g.Key.VariantKey, g.Key.Kind, Count = g.Count() })
            .ToListAsync(ct);
        int Get(string key, string kind) => rows.FirstOrDefault(r => r.VariantKey == key && r.Kind == kind)?.Count ?? 0;
        return t.Variants.OrderBy(v => v.Key)
            .Select(v => (v.Key, Get(v.Key, AbEventKinds.View), Get(v.Key, AbEventKinds.FormStart), Get(v.Key, AbEventKinds.Conversion)))
            .ToList();
    }

    /// <summary>Command centre: running tests with a significant winner, waiting for someone to deploy it.</summary>
    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var running = await db.Set<AbTest>().AsNoTracking().Include(t => t.Variants)
            .Where(t => t.Status == AbTestStatuses.Running || t.Status == AbTestStatuses.Stopped).ToListAsync(ct);
        var list = new List<RecommendationCandidate>();
        foreach (var t in running)
        {
            var result = AbStats.Evaluate(await CountsAsync(db, t, ct));
            if (result.WinnerKey is not { } w) continue;
            var s = result.Variants.First(v => v.Key == w);
            list.Add(new RecommendationCandidate(AdsSources.AbWinner, $"ab-winner:{t.Id}:{w}", "growth",
                w == "a" ? $"End the A/B test “{t.Name}”: keep the current page" : $"Deploy variant {w.ToUpperInvariant()} of “{t.Name}”",
                result.Summary + " Deploying republishes the page with the winning version.",
                $"{s.Conversions} conversions from {s.Views} visitors ({s.Rate:P1})" +
                (s.PValue is { } p ? $", p = {p:0.000} against the control." : "."),
                RecommendationImpacts.High, "none", false, true, $"#/marketing/ab-tests/{t.Id}", Urgency: 2));
        }
        return list;
    }

    [GeneratedRegex("^[A-Za-z0-9-]{8,64}$")]
    internal static partial Regex VisitorPattern();
}

// ---------- Endpoints ----------

public sealed record AbVariantInput(string? Name, string? Title, string? Description, string? Body);

public sealed record AbTestRequest(string? Name, string? Slug, string? Hypothesis, List<AbVariantInput>? Variants);

public sealed record AbEventInput(string? TestId, string? Variant, string? Kind, string? Visitor);

public static partial class MarketingEndpoints
{
    private static void MapAbTestEndpoints(IEndpointRouteBuilder app, RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        app.MapGet("/api/public/ab/{id:guid}/split.js", AbScript).AllowAnonymous()
            .RequireRateLimiting(EngageSetup.PublicPolicy).WithTags("Marketing: public links");
        app.MapPost(AbTests.EventsPath, AbEventPost).AllowAnonymous().DisableAntiforgery()
            .RequireRateLimiting(EngageSetup.PublicPolicy).RequireCors("public-chat").WithTags("Marketing: public links");

        view.MapGet("/ab-tests", ListAbTests);
        view.MapGet("/ab-tests/{id:guid}", GetAbTest);
        manage.MapPost("/ab-tests", CreateAbTest);
        manage.MapDelete("/ab-tests/{id:guid}", DeleteAbTest);
        manage.MapPost("/ab-tests/{id:guid}/start", StartAbTest);
        manage.MapPost("/ab-tests/{id:guid}/stop", StopAbTest);
        manage.MapPost("/ab-tests/{id:guid}/deploy", DeployAbWinner);
    }

    private static async Task<IResult> AbScript(Guid id, BackOfficeDbContext db, IConfiguration config, MarketingSettings marketing,
        HttpContext http, CancellationToken ct)
    {
        var t = await db.Set<AbTest>().AsNoTracking().Include(x => x.Variants).FirstOrDefaultAsync(x => x.Id == id, ct);
        http.Response.Headers.CacheControl = "public, max-age=300";
        if (t is null || marketing.PublicBaseUrl is null) return Results.Text("/* Unknown test. */", "application/javascript");
        return Results.Text(AbTests.Script(t, WebsiteSettings.From(config), marketing.PublicBaseUrl), "application/javascript");
    }

    /// <summary>Records one event. Always answers 204 so the page learns nothing; bad or duplicate events are dropped.</summary>
    private static async Task<IResult> AbEventPost(HttpRequest request, BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var none = Results.NoContent();
        if (request.ContentLength is > 2048) return none;
        string text;
        using (var reader = new StreamReader(request.Body))
        {
            var buffer = new char[2049];
            var read = await reader.ReadBlockAsync(buffer.AsMemory(), ct);
            if (read > 2048) return none;
            text = new string(buffer, 0, read);
        }
        AbEventInput? e;
        try { e = JsonSerializer.Deserialize<AbEventInput>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { return none; }
        if (e is null || !Guid.TryParse(e.TestId, out var testId) || e.Kind is null || !AbEventKinds.All.Contains(e.Kind) ||
            e.Visitor is null || !AbTests.VisitorPattern().IsMatch(e.Visitor) || e.Variant is null || !AbTests.Keys.Contains(e.Variant))
            return none;
        var running = await db.Set<AbTest>().AsNoTracking().AnyAsync(t => t.Id == testId && t.Status == AbTestStatuses.Running &&
            t.Variants.Any(v => v.Key == e.Variant), ct);
        if (!running) return none;
        if (await db.Set<AbEvent>().AnyAsync(x => x.TestId == testId && x.Visitor == e.Visitor && x.Kind == e.Kind, ct)) return none;
        db.Set<AbEvent>().Add(new AbEvent
        {
            TestId = testId, VariantKey = e.Variant, Kind = e.Kind, Visitor = e.Visitor, OccurredUtc = Now(clock),
        });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { /* the same visitor twice at once */ }
        return none;
    }

    private static async Task<IResult> ListAbTests(BackOfficeDbContext db, CancellationToken ct)
    {
        var tests = await db.Set<AbTest>().AsNoTracking().Include(t => t.Variants).OrderByDescending(t => t.CreatedUtc)
            .Take(100).ToListAsync(ct);
        var list = new List<object>();
        foreach (var t in tests)
        {
            var result = AbStats.Evaluate(await AbTests.CountsAsync(db, t, ct));
            list.Add(new
            {
                t.Id, t.Name, t.Slug, t.Status, t.CreatedUtc, t.StartedUtc, t.EndedUtc, t.WinnerKey, t.DeployedUtc,
                variants = t.Variants.Count, views = result.Variants.Sum(v => v.Views), leader = result.WinnerKey, result.Summary,
            });
        }
        return Results.Ok(list);
    }

    private static async Task<IResult> GetAbTest(Guid id, BackOfficeDbContext db, IConfiguration config, MarketingSettings marketing,
        CancellationToken ct)
    {
        var t = await db.Set<AbTest>().AsNoTracking().Include(x => x.Variants).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound("A/B test");
        var w = WebsiteSettings.From(config);
        var result = AbStats.Evaluate(await AbTests.CountsAsync(db, t, ct));
        return Results.Ok(new
        {
            t.Id, t.Name, t.Slug, t.Hypothesis, t.Status, t.CreatedBy, t.CreatedUtc, t.StartedBy, t.StartedUtc, t.EndedUtc,
            t.WinnerKey, t.DeployedBy, t.DeployedUtc, t.DeployChangeUrl, t.Error,
            variants = t.Variants.OrderBy(v => v.Key).Select(v => new
            {
                v.Key, v.Name, v.Title, v.Description, v.Body, path = v.Path ?? AbTests.VariantPath(w, t, v.Key), v.PublishedUrl,
                v.PublishedChangeUrl, v.PublishedUtc,
            }),
            result,
            scriptTag = marketing.PublicBaseUrl is { } b ? AbTests.ScriptTag(b, t, "a") : null,
            minViews = AbStats.MinViewsPerVariant, minConversions = AbStats.MinConversionsPerPair, alpha = AbStats.Alpha,
            notes = new[]
            {
                "Each visitor is counted once per variant for a view, a form start and a form sent. The split cookie lasts 90 days.",
                $"A winner needs at least {AbStats.MinViewsPerVariant} visitors on each variant and {AbStats.MinConversionsPerPair} " +
                "conversions between it and the control, and a two-proportion z-test below p = 0.05 (split between variants when there are several).",
                "Variant pages are published like any page. Deploying the winner republishes the page's own address with that version and no script.",
            },
        });
    }

    private static async Task<IResult> CreateAbTest(AbTestRequest? r, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var name = Clean(r?.Name, 200);
        if (name is null) return Bad("Name the test.");
        var slug = WebsitePublisher.Slug(Clean(r!.Slug, 80) ?? name);
        if (slug.Length > 70) slug = slug[..70].TrimEnd('-');
        var inputs = r.Variants ?? [];
        if (inputs.Count is < 2 or > 4) return Bad("A test needs 2 to 4 versions: the control (A) and up to three variants.");
        if (await db.Set<AbTest>().AnyAsync(t => t.Slug == slug && t.Status != AbTestStatuses.Completed, ct))
            return Bad("Another test is already using that page address.");
        var now = Now(clock);
        var t = new AbTest { Name = name, Slug = slug, Hypothesis = Clean(r.Hypothesis, 1000), CreatedBy = StaffName(user), CreatedUtc = now };
        for (var i = 0; i < inputs.Count; i++)
        {
            var v = inputs[i];
            var title = Clean(v.Title, 200);
            var body = Clean(v.Body, MaxPaste);
            if (title is null || body is null) return Bad($"Version {AbTests.Keys[i].ToUpperInvariant()} needs a page title and the page text.");
            t.Variants.Add(new AbVariant
            {
                TestId = t.Id, Key = AbTests.Keys[i], Name = Clean(v.Name, 100) ?? (i == 0 ? "Control" : $"Variant {AbTests.Keys[i].ToUpperInvariant()}"),
                Title = title, Description = Clean(v.Description, 300), Body = body,
            });
        }
        db.Set<AbTest>().Add(t);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, AbTests.AuditAction, $"ab test {t.Id}", AuditStatus.Success, $"created “{name}” at /{slug}");
        return Results.Ok(new { t.Id });
    }

    private static async Task<IResult> DeleteAbTest(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit, CancellationToken ct)
    {
        var t = await db.Set<AbTest>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound("A/B test");
        if (t.Status != AbTestStatuses.Draft) return Bad("Only a draft can be deleted. Stop a running test instead.");
        db.Set<AbTest>().Remove(t);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, AbTests.AuditAction, $"ab test {id}", AuditStatus.Success, "deleted draft");
        return Results.Ok(new { deleted = true });
    }

    /// <summary>Publishes every version (each with the split script) and starts counting. A person's action; the publishing stop blocks it.</summary>
    private static async Task<IResult> StartAbTest(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, WebsitePublisher publisher,
        IConfiguration config, MarketingSettings marketing, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var t = await db.Set<AbTest>().Include(x => x.Variants).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound("A/B test");
        if (t.Status is not (AbTestStatuses.Draft or AbTestStatuses.Stopped)) return Bad("This test is already running or finished.");
        if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is { } stopped) return Problem(StatusCodes.Status409Conflict, stopped);
        var w = WebsiteSettings.From(config);
        if (!w.Configured) return Problem(StatusCodes.Status409Conflict, "Connect the website first (Settings → Website).");
        if (marketing.PublicBaseUrl is not { } publicBase)
            return Problem(StatusCodes.Status409Conflict, "Set the Back Office public address (Settings → Sender details) so the split script can load.");
        var now = Now(clock);
        // Running before publishing, so the script served to the new pages counts from the first visitor.
        t.Status = AbTestStatuses.Running;
        try
        {
            foreach (var v in t.Variants.OrderBy(v => v.Key))
            {
                var doc = new WebsiteDocument(WebsiteDocumentKinds.Page, v.Title, v.Description, null,
                    v.Body.Trim() + "\n\n" + AbTests.ScriptTag(publicBase, t, v.Key) + "\n", now, "Kavanii", null,
                    AbTests.VariantSlug(t, v.Key));
                var result = await publisher.PublishAsync(w, doc, ct);
                v.Path = AbTests.VariantPath(w, t, v.Key);
                v.PublishedUrl = result.Url;
                v.PublishedChangeUrl = result.ChangeUrl;
                v.PublishedUtc = now;
            }
        }
        catch (WebsitePublishException ex)
        {
            t.Status = AbTestStatuses.Draft;
            t.Error = AdsManager.Cut(ex.Message, 1000);
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, AbTests.AuditAction, $"ab test {t.Id}", AuditStatus.Failure, ex.Message);
            return Problem(StatusCodes.Status502BadGateway, ex.Message);
        }
        t.StartedUtc ??= now;
        t.StartedBy = StaffName(user);
        t.Error = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, AbTests.AuditAction, $"ab test {t.Id}", AuditStatus.Success,
            $"started: {t.Variants.Count} versions published");
        return Results.Ok(new { started = true });
    }

    private static async Task<IResult> StopAbTest(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var t = await db.Set<AbTest>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound("A/B test");
        if (t.Status != AbTestStatuses.Running) return Bad("This test isn't running.");
        t.Status = AbTestStatuses.Stopped;
        t.EndedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, AbTests.AuditAction, $"ab test {t.Id}", AuditStatus.Success, "stopped");
        return Results.Ok(new { stopped = true });
    }

    /// <summary>
    /// The approval step: a person deploys the declared winner. Republishes the page's own address with the winning
    /// version and no split script. Refused without a significant winner, and while the publishing stop is on.
    /// </summary>
    private static async Task<IResult> DeployAbWinner(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, WebsitePublisher publisher,
        IConfiguration config, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var t = await db.Set<AbTest>().Include(x => x.Variants).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound("A/B test");
        if (t.Status is not (AbTestStatuses.Running or AbTestStatuses.Stopped)) return Bad("Only a running or stopped test can be deployed.");
        if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is { } stopped) return Problem(StatusCodes.Status409Conflict, stopped);
        var result = AbStats.Evaluate(await AbTests.CountsAsync(db, t, ct));
        if (result.WinnerKey is not { } winner) return Problem(StatusCodes.Status409Conflict, "There's no winner yet. " + result.Summary);
        var w = WebsiteSettings.From(config);
        var v = t.Variants.First(x => x.Key == winner);
        var now = Now(clock);
        try
        {
            var published = await publisher.PublishAsync(w, new WebsiteDocument(WebsiteDocumentKinds.Page, v.Title, v.Description, null,
                v.Body.Trim() + "\n", now, "Kavanii", null, AbTests.VariantSlug(t, "a")), ct);
            t.DeployChangeUrl = published.ChangeUrl;
        }
        catch (WebsitePublishException ex)
        {
            t.Error = AdsManager.Cut(ex.Message, 1000);
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, AbTests.AuditAction, $"ab test {t.Id}", AuditStatus.Failure, ex.Message);
            return Problem(StatusCodes.Status502BadGateway, ex.Message);
        }
        t.Status = AbTestStatuses.Completed;
        t.WinnerKey = winner;
        t.EndedUtc ??= now;
        t.DeployedBy = StaffName(user);
        t.DeployedUtc = now;
        t.Error = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, AbTests.AuditAction, $"ab test {t.Id}", AuditStatus.Success,
            $"deployed version {winner.ToUpperInvariant()} at /{t.Slug}");
        return Results.Ok(new { deployed = true, winner, changeUrl = t.DeployChangeUrl });
    }
}
