namespace Kavanii.BackOffice.Api.Support;

// ---------- Contract 6 (what Kavanii sees) ----------

public sealed record RaisedByDto(Guid? UserId, string? Name);

public sealed record AttachmentDto(Guid Id, string FileName, string ContentType, int Size);

public sealed record MessageDto(long Id, string From, string Author, string Text, DateTime CreatedUtc,
    IReadOnlyList<AttachmentDto> Attachments);

public class TicketDto
{
    public Guid Id { get; init; }
    public string Number { get; init; } = "";
    public string Subject { get; init; } = "";
    public string Status { get; init; } = "";
    public string Source { get; init; } = "";
    public string? Category { get; init; }
    public string? Impact { get; init; }
    /// <summary>low, medium, high or urgent; null until it's set.</summary>
    public string? Priority { get; init; }
    /// <summary>When the customer can expect support's first reply (the response target). Null once replied, or while paused.</summary>
    public DateTime? ReplyByUtc { get; init; }
    public RaisedByDto RaisedBy { get; init; } = new(null, null);
    public bool Mine { get; init; }
    public Guid? ChatId { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime UpdatedUtc { get; init; }
}

public sealed class TicketDetailDto : TicketDto
{
    public string? Description { get; init; }
    public IReadOnlyList<MessageDto> Messages { get; init; } = [];
    public bool CanReply { get; init; }
}

public sealed record TicketPageDto(int Page, int PageSize, int Total, IReadOnlyList<TicketDto> Items);

public sealed record ChatDto(Guid ChatId, Guid TicketId, string Number, string State, string? AgentName,
    DateTime StartedUtc, DateTime? EndedUtc, RaisedByDto RaisedBy, IReadOnlyList<MessageDto> Messages);

public sealed record ChatStartDto(string Mode, ChatDto? Chat, TicketDetailDto Ticket);

public sealed record AvailabilityDto(bool Available, int AgentsOnline, bool WithinHours, SupportHoursDto Hours,
    DateTime? NextOpenUtc);

/// <summary>Body of POST {kavanii}/service/v1/practices/{id}/ticket-events (contract 6.4).</summary>
public sealed record TicketEventPayload(Guid EventId, string Type, Guid UserId, Guid TicketId, string Number,
    string Status, Guid? ChatId, string? AgentName, MessageDto? Message, DateTime OccurredUtc);

// ---------- Requests from Kavanii ----------

public sealed record CreateTicketRequest(string? Subject, string? Description, string? Category, string? Impact,
    string? Name, string? Email, string? PracticeName, string? Route, string? Module, string? AppVersion,
    string? Browser, List<AttachmentInput>? Attachments);

public sealed record CustomerReplyRequest(string? Text, string? Name, List<AttachmentInput>? Attachments);

public sealed record StartChatRequest(string? Text, string? Name, string? Email, string? PracticeName, string? Route,
    string? Module, bool? LeaveMessage);

public sealed record ChatMessageRequest(string? Text, string? Name);

// ---------- Staff screens ----------

public sealed record StaffAttachmentDto(Guid Id, string FileName, string ContentType, int Size);

public sealed record StaffMessageDto(long Id, string Visibility, string From, string Author, string Text,
    string Channel, DateTime CreatedUtc, IReadOnlyList<StaffAttachmentDto> Attachments);

public sealed record StaffChatDto(Guid Id, string State, Guid? AgentId, string? AgentName, DateTime StartedUtc,
    DateTime? AcceptedUtc, DateTime? EndedUtc, string? EndedBy);

public sealed record StaffTicketRowDto(Guid Id, string Number, string Subject, string Status, string Source,
    Guid? PracticeId, string? PracticeName, string? RequesterName, string? RequesterEmail, Guid? AssigneeId,
    string? AssigneeName, string? ChatState, DateTime CreatedUtc, DateTime UpdatedUtc, string Priority,
    string Severity, string? DeskCategory, string? AssignedTeam, SlaDto Sla, PriorityInfoDto? PriorityInfo = null,
    string? Unread = null, DateTime? LastCustomerUtc = null);

/// <summary>Who set the priority (ai, rules or agent), how sure the AI was, why, and whether an agent is to set it.</summary>
public sealed record PriorityInfoDto(string? Source, double? Confidence, IReadOnlyList<string> Reasons, bool CheckNeeded,
    DateTime? SetUtc)
{
    public static PriorityInfoDto Of(SupportTicket t) => new(t.PrioritySource, t.PriorityConfidence,
        SupportDesk.Lines(t.PriorityReasons), t.PriorityCheckNeeded, t.PrioritySetUtc);
}

public sealed record StaffTicketDetailDto(Guid Id, string Number, string Subject, string Status, string Source,
    Guid? PracticeId, string? PracticeName, string? RequesterName, string? RequesterEmail, Guid? KavaniiUserId,
    Guid? AssigneeId, string? AssigneeName, string? Category, string? Impact, string? Route, string? Module,
    string? AppVersion, string? Browser, string? ExternalRef, DateTime CreatedUtc, DateTime UpdatedUtc,
    DateTime? SolvedUtc, DateTime? ClosedUtc, StaffChatDto? Chat, IReadOnlyList<StaffMessageDto> Messages,
    bool CanEmailRequester, string Priority, string? Classification, IReadOnlyList<string> Tags, string? Phone,
    string? ProductName, IReadOnlyList<string> CcEmails, string? Resolution, string? ResolutionBy, DateTime? ResolutionUtc,
    int TimeMinutes,
    // Service desk (phase 2)
    string Severity, string? DeskCategory, string? DeskCategoryName, string Environment, string? AssignedTeam, SlaDto Sla,
    DateTime? ResolvedUtc, int ReopenedCount, string KavaniiStatus, TicketRefDto? DuplicateOf,
    IReadOnlyList<TicketLinkDto> Links, IReadOnlyList<WorkItemDto> WorkItems, int? CsatScore, string? CsatComment,
    DateTime? CsatUtc, bool CanBeRated, TriageSuggestionDto? Suggestion, PriorityInfoDto? PriorityInfo = null);

public sealed record TicketRefDto(Guid Id, string Number, string Subject, string Status);

public sealed record TicketLinkDto(Guid Id, string Kind, string Direction, TicketRefDto Ticket, string? CreatedBy,
    DateTime CreatedUtc);

public sealed record WorkItemDto(Guid Id, string Ref, string? Title, string? Url, string? Status, string? Release,
    DateTime UpdatedUtc);

public sealed record StaffTicketPageDto(int Page, int PageSize, int Total, IReadOnlyList<StaffTicketRowDto> Items);

public sealed record AgentDto(Guid Id, string Name, string Role, string Status, bool Online, DateTime? LastSeenUtc);

public sealed record PresenceDto(string Status, bool Online, AvailabilityDto Availability);

public sealed record StaffChatRowDto(Guid Id, Guid TicketId, string Number, string Subject, string State,
    Guid? PracticeId, string? PracticeName, string? RequesterName, Guid? AgentId, string? AgentName,
    DateTime StartedUtc, DateTime? AcceptedUtc, DateTime? EndedUtc, DateTime LastActivityUtc, string? LastMessage);

/// <summary><see cref="ReplyAll"/> copies the ticket's secondary contacts (CCs) on the email.</summary>
public sealed record StaffReplyRequest(string? Text, bool? Internal, string? Status, bool? ReplyAll = null);

/// <summary>
/// Edits the ticket's properties. Every field is optional: null leaves it as it is. Empty text (or an empty list) clears it.
/// </summary>
public sealed record TicketPropertiesRequest(string? Subject, string? Priority, string? Classification,
    List<string>? Tags, string? Phone, string? ProductName, List<string>? CcEmails, string? RequesterName,
    string? RequesterEmail, string? Severity = null, string? DeskCategory = null, string? Module = null,
    string? Environment = null, string? AssignedTeam = null, string? PriorityReason = null);

public sealed record ResolutionRequest(string? Text);

public sealed record TimeEntryRequest(int? Minutes, string? Note, DateOnly? WorkDate);

public sealed record TimeEntryDto(Guid Id, Guid StaffId, string StaffName, int Minutes, string? Note, DateTime WorkDateUtc,
    DateTime CreatedUtc);

public sealed record TicketHistoryDto(long Id, string? ActorName, string ActorType, string Action, string? Detail,
    DateTime OccurredUtc);

public sealed record MacroRequest(string? Name, string? Text, string? SetStatus, bool? IsActive);

public sealed record MacroDto(Guid Id, string Name, string Text, string? SetStatus, bool IsActive, DateTime UpdatedUtc);

public sealed record AssignRequest(Guid? StaffId);

public sealed record StatusRequest(string? Status);

public sealed record LinkPracticeRequest(Guid? PracticeId);

public sealed record PresenceRequest(string? Status);

public sealed record StaffChatMessageRequest(string? Text);

public sealed record PracticeOptionDto(Guid PracticeId, string Name);

/// <summary>Kavanii's customer satisfaction rating (contract 6.2).</summary>
public sealed record RatingRequest(int? Score, string? Comment);
