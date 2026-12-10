using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;

namespace Kavanii.BackOffice.Api.Infrastructure;

/// <summary>
/// Anti-forgery for the staff app: every state-changing call under /api (not the service API /api/v1) must carry
/// <c>X-Requested-With: backoffice</c>. A cross-site form can't set it, and the SameSite=Strict cookie isn't sent
/// cross-site anyway.
/// </summary>
public sealed class RequireBackOfficeHeaderMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Requested-With";
    public const string HeaderValue = "backoffice";

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        // Website visit beacons (navigator.sendBeacon) can't send custom headers; that endpoint checks the origin itself.
        var isStaffApi = path.StartsWithSegments("/api") && !path.StartsWithSegments("/api/v1") &&
                         !path.StartsWithSegments(Visitors.VisitorEndpoints.Path);
        var isSafe = HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method) ||
                     HttpMethods.IsOptions(context.Request.Method);

        if (isStaffApi && !isSafe &&
            !string.Equals(context.Request.Headers[HeaderName], HeaderValue, StringComparison.Ordinal))
        {
            await Results.Problem(
                    title: "This request was blocked because it didn't come from the Back Office app.",
                    statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}

/// <summary>
/// Writes one audit row per authenticated service API call (/api/v1/*): client id, method, path, status. Never bodies.
/// Calls without a valid token aren't audited (anyone can make them, so a flood would bury real entries); they're
/// logged as a warning instead, at most once per IP a minute.
/// </summary>
public sealed class ServiceCallAuditMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, AuditLog audit, RepeatedFailureGate failures)
    {
        // The public routes (/api/v1/public/*) need no token, so they are neither audited nor warned about.
        if (!context.Request.Path.StartsWithSegments("/api/v1") || context.Request.Path.StartsWithSegments("/api/v1/public"))
        {
            await next(context);
            return;
        }

        var failed = false;
        try
        {
            await next(context);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            // context.User is set by the authorisation step when the bearer token was valid.
            var clientId = context.User.Identity?.IsAuthenticated == true
                ? context.User.FindFirst("sub")?.Value
                : null;
            var status = failed ? StatusCodes.Status500InternalServerError : context.Response.StatusCode;
            if (clientId is null)
                failures.Warn("service-call", context.Connection.RemoteIpAddress?.ToString(),
                    $"service call without a valid token ({context.Request.Method} {context.Request.Path} {status})");
            else
                await audit.WriteAsync(AuditActorTypes.Service, clientId, clientId,
                    "service.call", $"{context.Request.Method} {context.Request.Path}", status.ToString());
        }
    }
}

public sealed class SecurityHeadersMiddleware(RequestDelegate next, IHostEnvironment env)
{
    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        if (!env.IsDevelopment())
        {
            // Swagger UI (Development only) needs inline scripts, so the policy is applied outside Development.
            headers.ContentSecurityPolicy =
                "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; " +
                "frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
        }
        return next(context);
    }
}
