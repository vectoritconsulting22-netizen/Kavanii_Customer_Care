using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Kavanii.BackOffice.Api.Security;

/// <summary>Password rules for staff: the same for the create-staff command and a changed password.</summary>
public static class PasswordRules
{
    public const int MinimumLength = 12;
    public const int MaximumLength = 256;

    /// <summary>How long a temporary password from an Admin works for sign-in.</summary>
    public static readonly TimeSpan TemporaryLifetime = TimeSpan.FromHours(72);

    public const string TooShortMessage = "Choose a password of at least 12 characters.";
    public const string TooLongMessage = "Choose a password of up to 256 characters.";

    /// <summary>Null when the password is acceptable, otherwise a plain message.</summary>
    public static string? Check(string? password) =>
        string.IsNullOrEmpty(password) || password.Length < MinimumLength ? TooShortMessage
        : password.Length > MaximumLength ? TooLongMessage
        : null;
}

/// <summary>Marks an endpoint that still works while the person must change their temporary password.</summary>
public sealed class AllowDuringPasswordChangeAttribute : Attribute;

public static class PasswordChangeGate
{
    /// <summary>The 403 body's <c>code</c> the web app looks for to show the change-password form.</summary>
    public const string Code = "password_change_required";

    public const string Message = "Choose a new password before you carry on.";

    /// <summary>Set on the request by the staff session check when the person must change their password.</summary>
    internal const string ItemKey = "kbo.must-change-password";

    public static TBuilder AllowDuringPasswordChange<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new AllowDuringPasswordChangeAttribute());
}

/// <summary>
/// After the normal authorisation result: a signed-in staff member who must change their temporary password gets 403
/// <c>{ code: "password_change_required" }</c> on every endpoint except the few marked
/// <see cref="AllowDuringPasswordChangeAttribute"/> (me, change-password).
/// </summary>
public sealed class PasswordChangeAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Succeeded && context.Items.ContainsKey(PasswordChangeGate.ItemKey) &&
            context.GetEndpoint()?.Metadata.GetMetadata<AllowDuringPasswordChangeAttribute>() is null)
        {
            await Results.Problem(title: PasswordChangeGate.Message, statusCode: StatusCodes.Status403Forbidden,
                extensions: new Dictionary<string, object?> { ["code"] = PasswordChangeGate.Code }).ExecuteAsync(context);
            return;
        }
        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
