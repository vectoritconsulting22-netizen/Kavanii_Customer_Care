using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Phase 4: the audit log's hash chain, its check, and the alert when it's broken.</summary>
public sealed class AuditChainTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task Write(BackOfficeFactory f, string detail)
    {
        await using var scope = f.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AuditLog>()
            .WriteAsync(AuditActorTypes.System, "test", "Test", "test.action", "Target", AuditStatus.Success, detail);
    }

    private static async Task<AuditChainReport> Verify(BackOfficeFactory f)
    {
        await using var scope = f.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AuditChain>().VerifyAsync(alert: true, CancellationToken.None);
    }

    [Fact]
    public void The_hash_covers_every_field_and_the_previous_hash()
    {
        var e = new AuditEvent
        {
            Id = 7, ActorType = "staff", ActorId = "1", ActorName = "Ann", Action = "a.b", Target = "T", Detail = "D", Ip = "1.2.3.4",
            Status = "success", OccurredUtc = new DateTime(2026, 12, 7, 1, 2, 3, DateTimeKind.Utc).AddTicks(1234567),
        };
        var hash = AuditChain.HashOf(e, 3, "abc");
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, AuditChain.HashOf(e, 3, "abc"));
        Assert.NotEqual(hash, AuditChain.HashOf(e, 4, "abc"));
        Assert.NotEqual(hash, AuditChain.HashOf(e, 3, "abd"));
        e.Detail = "D2";
        Assert.NotEqual(hash, AuditChain.HashOf(e, 3, "abc"));
        // "ab"+"c" and "a"+"bc" can't read the same.
        var x = new AuditEvent { Action = "ab", Target = "c", ActorType = "s", Status = "s" };
        var y = new AuditEvent { Action = "a", Target = "bc", ActorType = "s", Status = "s" };
        Assert.NotEqual(AuditChain.Canonical(x), AuditChain.Canonical(y));
    }

    [Fact]
    public async Task Rows_are_sealed_as_written_and_the_start_point_and_backfill_are_recorded()
    {
        using var factory = new BackOfficeFactory();
        // Rows already in the log before the chain started.
        await factory.WithDb(async db =>
        {
            for (var i = 0; i < 3; i++)
                db.AuditEvents.Add(new AuditEvent
                {
                    ActorType = "system", Action = "old.row", Status = "success", Detail = $"old {i}", OccurredUtc = DateTime.UtcNow.AddDays(-30),
                });
            return await db.SaveChangesAsync();
        });
        var before = await factory.WithDb(db => db.AuditEvents.CountAsync());
        await Write(factory, "first new row");

        var rows = await factory.WithDb(db => db.AuditEvents.AsNoTracking().OrderBy(e => e.Id).ToListAsync());
        Assert.All(rows, r => Assert.NotNull(r.Hash));
        Assert.Equal(Enumerable.Range(1, rows.Count).Select(i => (long?)i), rows.Select(r => r.ChainIndex));
        var state = await factory.WithDb(db => db.Set<AuditChainState>().SingleAsync());
        Assert.Equal(rows[0].Id, state.StartEventId);
        Assert.Equal(before + 1, state.BackfilledRows);
        Assert.Contains(rows, r => r.Action == AuditChain.ActionStart);

        var report = await Verify(factory);
        Assert.True(report.Intact);
        Assert.Equal(0, report.UnsealedRows);
    }

    [Fact]
    public async Task A_changed_row_is_found_and_admins_are_alerted_once()
    {
        using var factory = new BackOfficeFactory();
        await factory.SeedStaff(StaffRole.Admin);
        for (var i = 0; i < 5; i++) await Write(factory, $"row {i}");
        Assert.True((await Verify(factory)).Intact);

        var target = await factory.WithDb(db => db.AuditEvents.Where(e => e.Detail == "row 2").Select(e => e.Id).SingleAsync());
        await factory.WithDb(db => db.Database.ExecuteSqlRawAsync("UPDATE \"AuditEvent\" SET \"Detail\" = 'nothing happened' WHERE \"Id\" = {0}", target));

        var report = await Verify(factory);
        Assert.False(report.Intact);
        Assert.Equal(target, report.FirstBrokenEventId);
        Assert.Contains("changed", report.FirstBrokenReason);
        Assert.Single(factory.Emails.Sent, e => e.Subject.Contains("tamper check failed"));
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == AuditChain.ActionBroken)));

        // Checked again the same day: still broken, no second email.
        Assert.False((await Verify(factory)).Intact);
        Assert.Single(factory.Emails.Sent, e => e.Subject.Contains("tamper check failed"));
    }

    [Fact]
    public async Task Deleted_rows_in_the_middle_or_at_the_end_break_the_chain()
    {
        using var factory = new BackOfficeFactory();
        for (var i = 0; i < 5; i++) await Write(factory, $"row {i}");
        Assert.True((await Verify(factory)).Intact);

        var head = await factory.WithDb(db => db.AuditEvents.MaxAsync(e => e.ChainIndex));
        // Remove the newest rows (after the check saw them).
        await factory.WithDb(db => db.Database.ExecuteSqlRawAsync("DELETE FROM \"AuditEvent\" WHERE \"ChainIndex\" >= {0}", head!.Value - 1));
        var tail = await Verify(factory);
        Assert.False(tail.Intact);
        Assert.Contains("newest rows are missing", tail.FirstBrokenReason);

        using var second = new BackOfficeFactory();
        for (var i = 0; i < 5; i++) await Write(second, $"row {i}");
        var middle = await second.WithDb(db => db.AuditEvents.Where(e => e.Detail == "row 1").Select(e => e.Id).SingleAsync());
        await second.WithDb(db => db.Database.ExecuteSqlRawAsync("DELETE FROM \"AuditEvent\" WHERE \"Id\" = {0}", middle));
        var gap = await Verify(second);
        Assert.False(gap.Intact);
        Assert.Contains("missing", gap.FirstBrokenReason);
    }

    [Fact]
    public async Task Staff_with_audit_view_check_the_chain_and_the_check_is_audited()
    {
        using var factory = new BackOfficeFactory();
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var r = await admin.PostAsync("/api/audit/chain/verify", null);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True((await Json(r)).GetProperty("intact").GetBoolean());
        var state = await Json(await admin.GetAsync("/api/audit/chain"));
        Assert.True(state.GetProperty("started").GetBoolean());
        Assert.Equal("intact", state.GetProperty("lastResult").GetString());
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == AuditChain.ActionVerify)));

        var sales = await factory.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.GetAsync("/api/audit/chain")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsync("/api/audit/chain/verify", null)).StatusCode);
    }
}
