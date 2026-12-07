using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Audit;

public sealed record AuditEventDto(long Id, string ActorType, string? ActorId, string? ActorName, string Action,
    string? Target, string? Detail, string? Ip, string Status, DateTime OccurredUtc);

public sealed record AuditPage(int Page, int PageSize, int Total, IReadOnlyList<AuditEventDto> Items);

public static class AuditEndpoints
{
    public const int DefaultPageSize = 50;

    public static void MapAuditEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/audit", async (BackOfficeDbContext db, int? page, int? pageSize, string? actorType) =>
            {
                var size = Math.Clamp(pageSize ?? DefaultPageSize, 1, 200);
                var current = Math.Max(page ?? 1, 1);

                var query = db.AuditEvents.AsNoTracking();
                if (!string.IsNullOrWhiteSpace(actorType))
                {
                    var type = actorType.Trim().ToLowerInvariant();
                    if (!AuditActorTypes.All.Contains(type))
                        return Results.Problem(title: "Actor type must be staff, service or system.",
                            statusCode: StatusCodes.Status400BadRequest);
                    query = query.Where(e => e.ActorType == type);
                }

                var total = await query.CountAsync();
                var items = await query
                    .OrderByDescending(e => e.Id)
                    .Skip((current - 1) * size)
                    .Take(size)
                    .Select(e => new AuditEventDto(e.Id, e.ActorType, e.ActorId, e.ActorName, e.Action, e.Target,
                        e.Detail, e.Ip, e.Status, e.OccurredUtc))
                    .ToListAsync();

                return Results.Ok(new AuditPage(current, size, total, items));
            })
            .WithTags("Audit log")
            .RequireAuthorization(Perms.Policy(Perms.AuditView));

        // The tamper check: the last result, and a fresh walk of the whole chain.
        app.MapGet("/api/audit/chain", (AuditChain chain, CancellationToken ct) => chain.StateAsync(ct))
            .WithTags("Audit log").RequireAuthorization(Perms.Policy(Perms.AuditView));
        app.MapPost("/api/audit/chain/verify", async (AuditChain chain, AuditLog audit, System.Security.Claims.ClaimsPrincipal user,
                CancellationToken ct) =>
            {
                var report = await chain.VerifyAsync(alert: true, ct);
                await audit.WriteStaffAsync(user, AuditChain.ActionVerify, "Audit log",
                    report.Intact ? AuditStatus.Success : AuditStatus.Failure,
                    report.Intact
                        ? $"Tamper check: chain intact ({report.CheckedRows} rows)."
                        : $"Tamper check: broken at row {report.FirstBrokenEventId?.ToString() ?? "(end)"}. {report.FirstBrokenReason}");
                return Results.Ok(report);
            })
            .WithTags("Audit log").RequireAuthorization(Perms.Policy(Perms.AuditView));
    }
}
