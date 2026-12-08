namespace Kavanii.BackOffice.Api.Security;

/// <summary>
/// Two separate authentication schemes. The staff scheme reads only the session cookie; the service scheme reads only
/// the Authorization header. They use different issuers, audiences and signing keys, so neither credential works on
/// the other side.
/// </summary>
public static class AuthSchemes
{
    public const string Staff = "StaffSession";
    public const string Service = "ServiceBearer";
}

public static class Policies
{
    public const string Staff = "Staff";
    public const string Admin = "Admin";
    public const string Billing = "Billing";
    public const string Support = "Support";
    public const string Service = "Service";

    // The staff policies below are permission checks (see Perms); the comments say which permission.

    /// <summary>billing.accounts:view.</summary>
    public const string BillingView = "BillingView";

    /// <summary>support.tickets:view. Acting on tickets is <see cref="Support"/> (support.tickets:edit).</summary>
    public const string SupportView = "SupportView";

    /// <summary>billing.prices:edit.</summary>
    public const string Pricing = "Pricing";

    /// <summary>customers.records:view.</summary>
    public const string CustomersView = "CustomersView";

    /// <summary>trials.trials:edit.</summary>
    public const string Trials = "Trials";

    /// <summary>Service API scopes for contract 5.2.</summary>
    public const string SubscriptionsRead = "subscriptions.read";
    public const string SubscriptionsWrite = "subscriptions.write";

    /// <summary>Service API scopes for contract 6.2 and 6.3.</summary>
    public const string TicketsWrite = "tickets.write";
    public const string ChatWrite = "chat.write";

    /// <summary>Service API scope for contract 11.1: the public website starts trials and checks emails.</summary>
    public const string TrialsCreate = "trials.create";
}

public static class Issuers
{
    public const string Staff = "kavanii-backoffice-staff";
    public const string Service = "kavanii-backoffice-service";
}

public static class ConfigKeys
{
    public const string SessionSigningKey = "Session:SigningKey";
    public const string ServiceSigningKey = "ServiceApi:SigningKey";
    public const string ServiceClients = "ServiceApi:Clients";
    public const string DataProtectionKeysPath = "DataProtection:KeysPath";
    public const string WebDevOrigin = "Web:DevOrigin";
    public const string AuthPermitsPerMinute = "RateLimiting:AuthPermitsPerMinute";
    public const string ServicePermitsPerMinute = "RateLimiting:ServicePermitsPerMinute";
    public const string DataProtectionCertificatePath = "DataProtection:CertificatePath";
    public const string DataProtectionCertificateBase64 = "DataProtection:CertificateBase64";
    public const string DataProtectionStore = "DataProtection:Store";
    public const string DataProtectionCertificatePassword = "DataProtection:CertificatePassword";
    public const string ForwardedKnownNetworks = "ForwardedHeaders:KnownNetworks";
    public const string ForwardedKnownProxies = "ForwardedHeaders:KnownProxies";
    public const string SmtpHost = "Email:Smtp:Host";
}

public static class StaffClaims
{
    public const string Subject = "sub";
    public const string Email = "email";
    public const string Name = "name";
    public const string Role = "role";
    public const string Stamp = "stamp";
}
