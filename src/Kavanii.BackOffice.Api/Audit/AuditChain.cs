using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Audit;

/// <summary>The trail of the audit log's hash chain: where it started and the last check.</summary>
public sealed class AuditChainState
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    public DateTime StartedUtc { get; set; }

    /// <summary>The first audit row in the chain.</summary>
    public long? StartEventId { get; set; }

    /// <summary>Rows that were already in the log when the chain started (sealed as they were then).</summary>
    public int BackfilledRows { get; set; }

    public DateTime? LastVerifiedUtc { get; set; }

    /// <summary>The highest chain position the last check found intact. A later check finding less means rows went missing.</summary>
    public long? LastVerifiedIndex { get; set; }

    public string? LastVerifiedHash { get; set; }

    /// <summary>intact or broken.</summary>
    public string? LastResult { get; set; }

    public long? BrokenEventId { get; set; }

    public string? BrokenReason { get; set; }

    public DateTime? LastAlertUtc { get; set; }
}

public sealed class AuditChainStateConfiguration : IEntityTypeConfiguration<AuditChainState>
{
    public void Configure(EntityTypeBuilder<AuditChainState> e)
    {
        e.ToTable("AuditChainState");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.LastVerifiedHash).HasMaxLength(64);
        e.Property(x => x.LastResult).HasMaxLength(10);
        e.Property(x => x.BrokenReason).HasMaxLength(300);
    }
}

/// <summary>What a check of the chain found.</summary>
public sealed record AuditChainReport(bool Intact, long CheckedRows, long UnsealedRows, DateTime? StartedUtc, long? StartEventId,
    int BackfilledRows, long? FirstBrokenEventId, string? FirstBrokenReason, DateTime VerifiedUtc, long? HeadIndex);

/// <summary>
/// Makes the audit log tamper-evident. Each row gets a place in the chain (<see cref="AuditEvent.ChainIndex"/>), the hash
/// of the row before it (<see cref="AuditEvent.PrevHash"/>) and its own SHA-256 over its fields and that previous hash
/// (<see cref="AuditEvent.Hash"/>). Changing, removing or reordering a sealed row breaks every hash after it. Rows are sealed
/// straight after they are written (and by the background loop, for any missed); rows already in the log when the chain
/// started are sealed as they were and recorded as the start point. A daily check walks the chain and emails the Admins
/// and Platform Owners when it is broken.
/// </summary>
public sealed class AuditChain(BackOfficeDbContext db, IEmailSender email, IOptionsMonitor<EmailOptions> emailOptions,
    TimeProvider clock, ILogger<AuditChain> logger)
{
    public const string ActionStart = "audit.chain-start";
    public const string ActionVerify = "audit.chain-verify";
    public const string ActionBroken = "audit.chain-broken";
    public const string Intact = "intact";
    public const string Broken = "broken";
    public const int SealBatch = 500;
    public const int VerifyBatch = 2000;

    /// <summary>A broken chain is emailed again at most once a day.</summary>
    public static readonly TimeSpan AlertEvery = TimeSpan.FromHours(24);

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new();

    // ---------- Hashing ----------

    /// <summary>Microseconds: what every supported database keeps, so a row reads back with the same hash.</summary>
    public static long Micros(DateTime value) => value.Ticks / 10;

    public static string Canonical(AuditEvent e) =>
        string.Join("\n", Field(e.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)), Field(e.ActorType), Field(e.ActorId),
            Field(e.ActorName), Field(e.Action), Field(e.Target), Field(e.Detail), Field(e.Ip), Field(e.Status),
            Field(Micros(e.OccurredUtc).ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>Length-prefixed so no two different rows can read the same ("-" for null).</summary>
    private static string Field(string? value) => value is null ? "-" : $"{value.Length}:{value}";

    public static string HashOf(AuditEvent e, long index, string? prevHash) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"kbo-audit-v1\n{index}\n{prevHash ?? ""}\n{Canonical(e)}"))).ToLowerInvariant();

    // ---------- Sealing ----------

    /// <summary>
    /// Seals every row not yet in the chain, oldest id first. One sealer at a time per database; a clash with another
    /// server is caught by the unique chain position and left for the next run. Returns how many were sealed.
    /// </summary>
    public static async Task<int> SealPendingAsync(BackOfficeDbContext db, DateTime now, ILogger? logger, CancellationToken ct)
    {
        var gate = Locks.GetOrAdd(db.Database.GetConnectionString() ?? "", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        var sealedCount = 0;
        try
        {
            while (true)
            {
                var pending = await db.AuditEvents.Where(e => e.ChainIndex == null).OrderBy(e => e.Id).Take(SealBatch).ToListAsync(ct);
                if (pending.Count == 0) return sealedCount;
                var head = await db.AuditEvents.AsNoTracking().Where(e => e.ChainIndex != null)
                    .OrderByDescending(e => e.ChainIndex).Select(e => new { e.ChainIndex, e.Hash }).FirstOrDefaultAsync(ct);
                if (head is null && !await db.Set<AuditChainState>().AnyAsync(ct))
                {
                    // The first seal: the rows already here are the backfill, recorded as the start point.
                    var existing = await db.AuditEvents.CountAsync(ct);
                    db.Set<AuditChainState>().Add(new AuditChainState
                    {
                        StartedUtc = now, StartEventId = pending[0].Id, BackfilledRows = existing,
                    });
                    db.AuditEvents.Add(new AuditEvent
                    {
                        ActorType = AuditActorTypes.System, ActorId = "audit-chain", ActorName = "Audit chain", Action = ActionStart,
                        Target = "Audit log", Status = AuditStatus.Success, OccurredUtc = now,
                        Detail = $"Tamper check started. {existing} earlier rows were sealed as they were, from row {pending[0].Id}.",
                    });
                }
                var index = head?.ChainIndex ?? 0;
                var prev = head?.Hash;
                foreach (var e in pending)
                {
                    index++;
                    e.ChainIndex = index;
                    e.PrevHash = prev;
                    e.Hash = HashOf(e, index, prev);
                    prev = e.Hash;
                }
                try
                {
                    await db.SaveChangesAsync(ct);
                    sealedCount += pending.Count;
                }
                catch (DbUpdateException ex)
                {
                    // Another server sealed these a moment ago. Leave them for the next run.
                    foreach (var entry in db.ChangeTracker.Entries().Where(x => x.Entity is AuditEvent or AuditChainState).ToList())
                        entry.State = EntityState.Detached;
                    logger?.LogInformation("Audit rows were sealed elsewhere first: {Error}", ex.InnerException?.Message ?? ex.Message);
                    return sealedCount;
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    // ---------- Checking ----------

    /// <summary>Walks the whole chain. Seals anything waiting first. Records the result, and alerts when it's broken.</summary>
    public async Task<AuditChainReport> VerifyAsync(bool alert, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await SealPendingAsync(db, now, logger, ct);
        var state = await db.Set<AuditChainState>().FirstOrDefaultAsync(ct);

        long expected = 1, checkedRows = 0;
        string? prev = null;
        long? brokenId = null, headIndex = null;
        string? reason = null, headHash = null;
        long after = 0;
        while (brokenId is null)
        {
            var batch = await db.AuditEvents.AsNoTracking().Where(e => e.ChainIndex != null && e.ChainIndex > after)
                .OrderBy(e => e.ChainIndex).Take(VerifyBatch).ToListAsync(ct);
            if (batch.Count == 0) break;
            foreach (var e in batch)
            {
                var index = e.ChainIndex!.Value;
                if (index != expected)
                    (brokenId, reason) = (e.Id, index > expected
                        ? $"Rows are missing before this one (chain position {expected} to {index - 1})."
                        : "This row's chain position is repeated.");
                else if (!string.Equals(e.PrevHash ?? "", prev ?? "", StringComparison.Ordinal))
                    (brokenId, reason) = (e.Id, "This row doesn't follow the row before it (a row before it was changed or removed).");
                else if (!string.Equals(e.Hash, HashOf(e, index, e.PrevHash), StringComparison.Ordinal))
                    (brokenId, reason) = (e.Id, "This row was changed after it was written.");
                if (brokenId is not null) break;
                prev = e.Hash;
                headIndex = index;
                headHash = e.Hash;
                expected++;
                checkedRows++;
                after = index;
            }
        }

        // Rows cut off the end leave the rest intact, so compare with what the last check saw.
        if (brokenId is null && state?.LastVerifiedIndex is { } seen && (headIndex ?? 0) < seen)
            reason = $"The newest rows are missing: the last check saw {seen} rows in the chain, now there are {headIndex ?? 0}.";
        else if (brokenId is null && state?.LastVerifiedIndex is { } at && state.LastVerifiedHash is { } hash)
        {
            var row = await db.AuditEvents.AsNoTracking().Where(e => e.ChainIndex == at).Select(e => e.Hash).FirstOrDefaultAsync(ct);
            if (row != hash) reason = $"The row at chain position {at} isn't the one the last check saw.";
        }

        var unsealed = await db.AuditEvents.CountAsync(e => e.ChainIndex == null, ct);
        var intact = brokenId is null && reason is null;
        if (state is null && checkedRows == 0 && intact)
            return new AuditChainReport(true, 0, unsealed, null, null, 0, null, null, now, null);

        if (state is null)
        {
            state = new AuditChainState { StartedUtc = now };
            db.Set<AuditChainState>().Add(state);
        }
        var wasBroken = state.LastResult == Broken;
        state.LastVerifiedUtc = now;
        state.LastResult = intact ? Intact : Broken;
        state.BrokenEventId = brokenId;
        state.BrokenReason = reason is null ? null : Cut(reason, 300);
        if (intact)
        {
            state.LastVerifiedIndex = headIndex;
            state.LastVerifiedHash = headHash;
        }
        var alertNow = !intact && alert && (!wasBroken || state.LastAlertUtc is null || now - state.LastAlertUtc >= AlertEvery);
        if (alertNow) state.LastAlertUtc = now;
        await db.SaveChangesAsync(ct);

        var report = new AuditChainReport(intact, checkedRows, unsealed, state.StartedUtc, state.StartEventId, state.BackfilledRows,
            brokenId, state.BrokenReason, now, headIndex);
        if (alertNow) await AlertAsync(report, ct);
        return report;
    }

    /// <summary>Emails every active Admin and Platform Owner, and writes a failure to the audit log.</summary>
    private async Task AlertAsync(AuditChainReport report, CancellationToken ct)
    {
        var admins = await db.StaffUsers.AsNoTracking()
            .Where(s => s.IsActive && (s.Role == StaffRole.Admin || s.Role == StaffRole.PlatformOwner))
            .Select(s => new { s.Email, s.Name }).ToListAsync(ct);
        var where = report.FirstBrokenEventId is { } id ? $"The first broken row is number {id}." : "";
        var text = "The Back Office audit log failed its tamper check.\n\n" +
                   $"{report.FirstBrokenReason} {where}\n\n" +
                   "This can mean someone changed or deleted audit rows in the database. Open Audit log in the Back Office to see " +
                   "the details, and check who had database access.\n\nKavanii Back Office";
        var domain = emailOptions.CurrentValue.MessageIdDomain;
        foreach (var admin in admins)
        {
            try
            {
                await email.SendAsync(new OutboundEmail(admin.Email, admin.Name, "Back Office audit log: tamper check failed", text,
                    $"<audit-chain-{Guid.NewGuid():N}@{domain}>", null), ct);
            }
            catch (Exception e) when (e is System.Net.Mail.SmtpException or InvalidOperationException or IOException or HttpRequestException)
            {
                logger.LogError("Couldn't email {Email} about the broken audit chain: {Error}", admin.Email, e.Message);
            }
        }
        logger.LogError("The audit chain is broken at row {Row}: {Reason}", report.FirstBrokenEventId, report.FirstBrokenReason);
        db.AuditEvents.Add(new AuditEvent
        {
            ActorType = AuditActorTypes.System, ActorId = "audit-chain", ActorName = "Audit chain", Action = ActionBroken,
            Target = report.FirstBrokenEventId is { } row ? $"Audit row {row}" : "Audit log", Status = AuditStatus.Failure,
            Detail = Cut($"Tamper check failed: {report.FirstBrokenReason} Emailed {admins.Count} admin{(admins.Count == 1 ? "" : "s")}.", 1000),
            OccurredUtc = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The last recorded result, without walking the chain.</summary>
    public async Task<object> StateAsync(CancellationToken ct)
    {
        var state = await db.Set<AuditChainState>().AsNoTracking().FirstOrDefaultAsync(ct);
        var unsealed = await db.AuditEvents.CountAsync(e => e.ChainIndex == null, ct);
        var head = await db.AuditEvents.AsNoTracking().Where(e => e.ChainIndex != null).MaxAsync(e => (long?)e.ChainIndex, ct);
        return new
        {
            started = state is not null,
            startedUtc = state?.StartedUtc,
            startEventId = state?.StartEventId,
            backfilledRows = state?.BackfilledRows ?? 0,
            lastVerifiedUtc = state?.LastVerifiedUtc,
            lastResult = state?.LastResult,
            intact = state?.LastResult != Broken,
            firstBrokenEventId = state?.BrokenEventId,
            firstBrokenReason = state?.BrokenReason,
            sealedRows = head ?? 0,
            unsealedRows = unsealed,
        };
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}
