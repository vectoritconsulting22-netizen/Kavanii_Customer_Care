namespace Kavanii.BackOffice.Api.ContactCentre;

public sealed record ContactCentreStatusDto(bool Configured, IReadOnlyList<string> Missing, string? SupportNumber,
    string? SalesNumber, bool RecordCalls, bool Transcribe, bool AiFirst, bool AiConfigured, bool AiOutboundEnabled,
    bool Open, string HoursText, string Identity, IReadOnlyList<string> Queues, bool CanUseAiOutbound);

public sealed record VoiceTokenDto(string Token, string Identity, DateTime ExpiresUtc, string? CallerId);

public sealed record CallRowDto(Guid Id, string Direction, string From, string FromDisplay, string To, string ToDisplay,
    string State, string Handler, bool OnHold, string Queue, string? Outcome, string? Notes, Guid? StaffId,
    string? StaffName, Guid? AccountId, string? CustomerName, string? OrgNumberText, string? MatchLabel,
    DateTime StartedUtc, DateTime? AnsweredUtc, DateTime? EndedUtc, int? DurationSeconds, Guid? TicketId,
    string? TicketRef, bool Verified, string? VerifiedBy, string? RecordingUrl, bool HasTranscript, string? AiSummary,
    string? RelatedType, string? RelatedId);

public sealed record CallPageDto(IReadOnlyList<CallRowDto> Items, int Total, int Page, int PageSize);

public sealed record QueueCountDto(string Name, int Waiting);

public sealed record LiveDto(bool Configured, IReadOnlyList<QueueCountDto> Queues, IReadOnlyList<CallRowDto> Incoming,
    IReadOnlyList<CallRowDto> Mine, IReadOnlyList<CallRowDto> Missed, int AgentsAvailable, string MyPresence);

public sealed record PopMatchDto(Guid AccountId, string OrgNumberText, string Name, string? PlanName, string Status,
    string? OwnerName, string? ContactName, string? ContactRole, string MatchLabel, bool Verified, string Link);

public sealed record PopTicketDto(Guid Id, string Reference, string Subject, string Status, string StatusLabel,
    string? Module, DateTime UpdatedUtc, string Link);

public sealed record PopIssueDto(Guid Id, string Title, string? Module, DateTime UpdatedUtc);

public sealed record PopInteractionDto(string Kind, DateTime WhenUtc, string Title, string? Detail, string? Link);

public sealed record AiTurnDto(int Turn, string CallerText, string AgentText, string Action, string? Reason, DateTime OccurredUtc);

public sealed record VerificationDto(Guid AccountId, bool NameConfirmed, bool AbnConfirmed, bool AbnUnavailable,
    bool CodeSent, string? CodeSentTo, DateTime? CodeExpiresUtc, int TriesLeft, bool CodeConfirmed, bool Verified);

public sealed record ScreenPopDto(CallRowDto Call, string MatchNote, IReadOnlyList<PopMatchDto> Matches,
    IReadOnlyList<PopTicketDto> OpenTickets, IReadOnlyList<PopIssueDto> KnownIssues, bool IssuesForTheirModules,
    IReadOnlyList<PopInteractionDto> LastInteractions, IReadOnlyList<AiTurnDto> AiTurns,
    IReadOnlyList<VerificationDto> Verifications);

public sealed record CallEventDto(string Kind, string? Status, string? Detail, DateTime OccurredUtc);

public sealed record CallSmsDto(string To, string State, string? Error, DateTime CreatedUtc);

public sealed record CallDetailDto(CallRowDto Call, IReadOnlyList<CallEventDto> Events, IReadOnlyList<AiTurnDto> AiTurns,
    IReadOnlyList<CallSmsDto> Sms, string? TranscriptText);

public sealed record CallbackRowDto(Guid Id, Guid TicketId, string? TicketRef, string Name, string Phone, string? PhoneE164,
    string? PreferredTime, string? Note, string RequestedBy, DateTime CreatedUtc, Guid? PracticeId);

public sealed record DialRequest(string? Phone, string? RelatedType, string? RelatedId);

public sealed record DialDto(Guid CallId, string To, string CallerId);

public sealed record OutcomeRequest(string? Outcome, string? Notes);

public sealed record TransferRequest(string? Queue, Guid? StaffId);

public sealed record HoldRequest(bool Hold);

public sealed record PresenceRequest(string? Status);

public sealed record VerifyRequest(Guid? AccountId, bool? NameOnAccount, string? AbnLast3);

public sealed record VerifyCodeBody(Guid? AccountId, string? Code);

public sealed record TicketFromCallRequest(Guid? AccountId, string? Module, string? Summary, bool? SendSms);

public sealed record TicketFromCallDto(Guid TicketId, string Reference, string? AssigneeName, string SmsState);

public sealed record AiOutboundRequest(string? Phone, string? RelatedType, string? RelatedId, string? TimeZone);

public sealed record ConsentRequest(string? Phone, bool Consent, string? Source, bool DoNotCall);

public sealed record ConsentDto(string Phone, bool Consent, DateTime? ConsentUtc, string? Source, bool DoNotCall);

public sealed record StaffOptionDto(Guid Id, string Name, string Role, bool Available);
