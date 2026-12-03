namespace Kavanii.BackOffice.Api.Customers;

public sealed record StaffRefDto(Guid Id, string Name);

public sealed record CustomerRowDto(Guid Id, Guid PracticeId, long? OrgNumber, string OrgNumberText, string Name,
    string? Specialty, string? PlanCode, string? PlanName, string Status, Guid? AccountManagerId,
    string? AccountManagerName, int OpenTickets);

/// <param name="StatusCounts">How many customers of each status match the other filters (search, specialty, manager).</param>
public sealed record CustomerPageDto(IReadOnlyList<CustomerRowDto> Items, int Total, int Page, int PageSize,
    IReadOnlyDictionary<string, int>? StatusCounts = null);

public sealed record CustomerOptionsDto(IReadOnlyList<StaffRefDto> Managers, IReadOnlyList<string> Specialties,
    IReadOnlyList<ContactRoleDto> ContactRoles);

public sealed record ContactRoleDto(string Value, string Label);

public sealed record ContactDto(Guid Id, string Name, string? Email, string? Phone, string Role, string RoleLabel,
    bool IsPrimary, string? Notes, DateTime CreatedUtc, DateTime UpdatedUtc, bool IsArchived);

public sealed record NoteDto(Guid Id, Guid StaffId, string StaffName, string Text, DateTime CreatedUtc);

public sealed record SubscriptionSummaryDto(string Status, string? PlanCode, string? PlanName, string Interval, int Places,
    long PriceExGstCents, DateTime? CurrentPeriodEndUtc, bool CancelAtPeriodEnd, string? PaymentMethodLabel,
    bool HasStripeSubscription, string BillingLink);

public sealed record TrialSummaryDto(string Status, bool OnTrial, DateTime? TrialStartedUtc, DateTime? TrialEndsUtc,
    int? DaysLeft, StaffRefDto? SalesRep, int? OnboardingPercent, DateTime? LastActiveUtc);

public sealed record TicketBriefDto(Guid Id, string Number, string Subject, string Status, DateTime CreatedUtc,
    DateTime UpdatedUtc, string Link);

public sealed record SupportSummaryDto(int OpenTickets, int TotalTickets, TicketBriefDto? LastTicket,
    IReadOnlyList<TicketBriefDto> Recent, string Link);

/// <summary>Kind: ticket, billing, note, contact, profile or activity.</summary>
public sealed record TimelineItemDto(string Kind, DateTime WhenUtc, string Title, string? Detail, string? By, string? Link);

public sealed record CustomerDetailDto(
    Guid Id,
    Guid PracticeId,
    long? OrgNumber,
    string OrgNumberText,
    string Name,
    string? Specialty,
    int? Locations,
    string Status,
    string? PlanCode,
    string? PlanName,
    string Interval,
    int Places,
    DateTime CustomerSinceUtc,
    StaffRefDto? AccountManager,
    StaffRefDto? SalesRep,
    ContactDto? Owner,
    ContactDto? PrimaryContact,
    IReadOnlyList<ContactDto> Contacts,
    SubscriptionSummaryDto Subscription,
    TrialSummaryDto Trial,
    SupportSummaryDto Support,
    IReadOnlyList<TimelineItemDto> Timeline);

public sealed record LookupMatchDto(Guid Id, long? OrgNumber, string OrgNumberText, string Name, string? PlanCode,
    string? PlanName, string Status, int OpenTickets, string ContactName, string ContactRole);

public sealed record ContactRequest(string? Name, string? Email, string? Phone, string? Role, bool? IsPrimary, string? Notes);

public sealed record NoteRequest(string? Text);

public sealed record ProfileRequest(string? Specialty, int? Locations, Guid? AccountManagerId);
