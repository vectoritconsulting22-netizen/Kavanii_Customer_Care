using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.ContactCentre;

/// <summary>
/// One phone call (inbound to the support or sales line, or outbound from a staff member's browser). Numbers are kept in
/// E.164. Twilio keeps any recording: only its SID and address are stored here, never the audio. The transcript is kept
/// only when Twilio:Transcribe is on.
/// </summary>
public sealed class CallRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>CA... Unique. Null for a click-to-call until the browser's call reaches Twilio.</summary>
    public string? TwilioCallSid { get; set; }

    /// <summary>The staff member's browser leg that took the call from the queue (recordings arrive on it).</summary>
    public string? AgentCallSid { get; set; }

    /// <summary>inbound or outbound.</summary>
    public string Direction { get; set; } = CallDirections.Inbound;

    public string From { get; set; } = "";

    public string To { get; set; } = "";

    /// <summary>The customer (billing account) matched by number or chosen by staff. A number match is not identity.</summary>
    public Guid? AccountId { get; set; }

    /// <summary>A lead's reference from the Marketing module, for click-to-call from a lead.</summary>
    public string? LeadRef { get; set; }

    /// <summary>customer, trial or lead (what the click-to-call was made from).</summary>
    public string? RelatedType { get; set; }

    public string? RelatedId { get; set; }

    /// <summary>The staff member who took or made the call.</summary>
    public Guid? StaffId { get; set; }

    public string? StaffName { get; set; }

    /// <summary>support or sales.</summary>
    public string Queue { get; set; } = CallQueues.Support;

    /// <summary>One of <see cref="CallStates"/>.</summary>
    public string State { get; set; } = CallStates.Ringing;

    /// <summary>ai while the AI phone agent has it, else person.</summary>
    public string Handler { get; set; } = CallHandlers.Person;

    /// <summary>On hold: the caller waits in the call's own hold queue until the agent takes it back.</summary>
    public bool OnHold { get; set; }

    public DateTime StartedUtc { get; set; }

    public DateTime? AnsweredUtc { get; set; }

    public DateTime? EndedUtc { get; set; }

    public int? DurationSeconds { get; set; }

    /// <summary>One of <see cref="CallOutcomes"/>, set by staff after the call.</summary>
    public string? Outcome { get; set; }

    public string? Notes { get; set; }

    public string? RecordingSid { get; set; }

    /// <summary>Twilio's address for the recording (staff open it in Twilio; the Back Office never downloads it).</summary>
    public string? RecordingUrl { get; set; }

    public string? TranscriptText { get; set; }

    public string? AiSummary { get; set; }

    public Guid? TicketId { get; set; }

    /// <summary>The caller passed Verify caller on this call (name, ABN digits when available, and the emailed code).</summary>
    public bool Verified { get; set; }

    public string? VerifiedBy { get; set; }

    /// <summary>A staff member has seen this missed call (it leaves the "missed" notification).</summary>
    public DateTime? MissedSeenUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>One webhook or staff action on a call (status changes, queue results, transfers). No audio, no speech.</summary>
public sealed class CallEvent
{
    public long Id { get; set; }

    public Guid CallId { get; set; }

    /// <summary>status, queue, dial, recording, transcript, transfer, hold, outcome, ticket, sms, verify, ai.</summary>
    public string Kind { get; set; } = "";

    /// <summary>Twilio's status or result (for example "ringing", "completed", "bridged").</summary>
    public string? Status { get; set; }

    public string? Detail { get; set; }

    public DateTime OccurredUtc { get; set; }
}

/// <summary>One turn of the AI phone agent: what Twilio heard, what the agent said and did. Never audio.</summary>
public sealed class CallAiTurn
{
    public long Id { get; set; }

    public Guid CallId { get; set; }

    public int Turn { get; set; }

    public string CallerText { get; set; } = "";

    public string AgentText { get; set; } = "";

    /// <summary>answer, transfer, ticket, callback, status, status-refused or end.</summary>
    public string Action { get; set; } = "";

    public string? Reason { get; set; }

    public DateTime OccurredUtc { get; set; }
}

/// <summary>Verify caller on a call: the checks passed and the emailed code (HMAC only, never the code).</summary>
public sealed class CallVerification
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CallId { get; set; }

    public Guid AccountId { get; set; }

    public bool NameConfirmed { get; set; }

    public bool AbnConfirmed { get; set; }

    /// <summary>Kavanii had no ABN (or isn't connected), so that check was skipped.</summary>
    public bool AbnUnavailable { get; set; }

    public string? CodeHash { get; set; }

    public DateTime? CodeExpiresUtc { get; set; }

    public int CodeTries { get; set; }

    public bool CodeConfirmed { get; set; }

    /// <summary>Where the code went, masked (a**@example.com).</summary>
    public string? CodeSentToMasked { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>An SMS from the contact centre (the ticket reference after a call). Only made when Twilio is connected.</summary>
public sealed class CallSms
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CallId { get; set; }

    public Guid? TicketId { get; set; }

    public string To { get; set; } = "";

    public string Body { get; set; } = "";

    /// <summary>queued, sent or failed.</summary>
    public string State { get; set; } = "queued";

    public string? MessageSid { get; set; }

    public string? Error { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime? SentUtc { get; set; }
}

/// <summary>
/// Consent to be called, and the Do Not Call flag, per phone number, for outbound AI calls. The Marketing module's leads
/// carry their own consent; an <see cref="IOutboundConsentSource"/> may read those instead.
/// </summary>
public sealed class CallConsent
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>National digits (<see cref="Customers.PhoneNumbers.Normalise"/>). Unique.</summary>
    public string PhoneDigits { get; set; } = "";

    public bool Consent { get; set; }

    public DateTime? ConsentUtc { get; set; }

    /// <summary>Where consent was given (web form, call, email).</summary>
    public string? ConsentSource { get; set; }

    /// <summary>On the Do Not Call Register, or asked not to be called.</summary>
    public bool DoNotCall { get; set; }

    public string UpdatedBy { get; set; } = "";

    public DateTime UpdatedUtc { get; set; }
}

public static class CallDirections
{
    public const string Inbound = "inbound";
    public const string Outbound = "outbound";
}

public static class CallHandlers
{
    public const string Person = "person";
    public const string Ai = "ai";
}

public static class CallStates
{
    public const string Ringing = "ringing";
    public const string Queued = "queued";
    public const string InProgress = "in-progress";
    public const string Completed = "completed";
    public const string Missed = "missed";
    public const string Voicemail = "voicemail";
    public const string Failed = "failed";

    public static readonly string[] All = [Ringing, Queued, InProgress, Completed, Missed, Voicemail, Failed];

    public static readonly string[] Live = [Ringing, Queued, InProgress];

    public static bool IsFinal(string s) => s is Completed or Missed or Voicemail or Failed;
}

public static class CallOutcomes
{
    public const string Answered = "answered";
    public const string Voicemail = "voicemail";
    public const string NoAnswer = "no-answer";
    public const string WrongNumber = "wrong-number";
    public const string FollowUp = "follow-up";

    public static readonly string[] All = [Answered, Voicemail, NoAnswer, WrongNumber, FollowUp];

    public static bool IsValid(string? v) => v is not null && All.Contains(v);
}

public static class CallRelatedTypes
{
    public const string Customer = "customer";
    public const string Trial = "trial";
    public const string Lead = "lead";

    public static bool IsValid(string? v) => v is Customer or Trial or Lead;
}

/// <summary>Audit actions. Those with an ORG target show on the Customer 360 timeline.</summary>
public static class CallAuditActions
{
    public const string Answered = "call.answered";
    public const string Missed = "call.missed";
    public const string Ticket = "call.ticket";
    public const string Verified = "call.verified";
    public const string Outbound = "call.outbound";
    public const string Outcome = "call.outcome";
    public const string Transfer = "call.transfer";
    public const string Token = "call.token";
    public const string Webhook = "call.webhook";
    public const string AiOutbound = "call.ai-outbound";
    public const string Consent = "call.consent";
}

internal sealed class CallRecordConfiguration : IEntityTypeConfiguration<CallRecord>
{
    public void Configure(EntityTypeBuilder<CallRecord> e)
    {
        e.ToTable("CallRecord");
        e.HasKey(x => x.Id);
        e.Property(x => x.TwilioCallSid).HasMaxLength(64);
        e.HasIndex(x => x.TwilioCallSid).IsUnique();
        e.Property(x => x.AgentCallSid).HasMaxLength(64);
        e.HasIndex(x => x.AgentCallSid);
        e.Property(x => x.Direction).HasMaxLength(10).IsRequired();
        e.Property(x => x.From).HasMaxLength(40).IsRequired();
        e.Property(x => x.To).HasMaxLength(40).IsRequired();
        e.Property(x => x.LeadRef).HasMaxLength(100);
        e.Property(x => x.RelatedType).HasMaxLength(20);
        e.Property(x => x.RelatedId).HasMaxLength(100);
        e.Property(x => x.StaffName).HasMaxLength(200);
        e.Property(x => x.Queue).HasMaxLength(40).IsRequired();
        e.Property(x => x.State).HasMaxLength(20).IsRequired();
        e.Property(x => x.Handler).HasMaxLength(10).IsRequired();
        e.Property(x => x.Outcome).HasMaxLength(20);
        e.Property(x => x.Notes).HasMaxLength(4000);
        e.Property(x => x.RecordingSid).HasMaxLength(64);
        e.Property(x => x.RecordingUrl).HasMaxLength(500);
        e.Property(x => x.TranscriptText).HasMaxLength(20000);
        e.Property(x => x.AiSummary).HasMaxLength(4000);
        e.Property(x => x.VerifiedBy).HasMaxLength(200);
        e.HasIndex(x => x.StartedUtc);
        e.HasIndex(x => new { x.State, x.StartedUtc });
        e.HasIndex(x => x.AccountId);
        e.HasIndex(x => x.StaffId);
    }
}

internal sealed class CallEventConfiguration : IEntityTypeConfiguration<CallEvent>
{
    public void Configure(EntityTypeBuilder<CallEvent> e)
    {
        e.ToTable("CallEvent");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.Status).HasMaxLength(40);
        e.Property(x => x.Detail).HasMaxLength(500);
        e.HasIndex(x => new { x.CallId, x.Id });
        e.HasOne<CallRecord>().WithMany().HasForeignKey(x => x.CallId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CallAiTurnConfiguration : IEntityTypeConfiguration<CallAiTurn>
{
    public void Configure(EntityTypeBuilder<CallAiTurn> e)
    {
        e.ToTable("CallAiTurn");
        e.HasKey(x => x.Id);
        e.Property(x => x.CallerText).HasMaxLength(2000).IsRequired();
        e.Property(x => x.AgentText).HasMaxLength(2000).IsRequired();
        e.Property(x => x.Action).HasMaxLength(20).IsRequired();
        e.Property(x => x.Reason).HasMaxLength(200);
        e.HasIndex(x => new { x.CallId, x.Turn });
        e.HasOne<CallRecord>().WithMany().HasForeignKey(x => x.CallId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CallVerificationConfiguration : IEntityTypeConfiguration<CallVerification>
{
    public void Configure(EntityTypeBuilder<CallVerification> e)
    {
        e.ToTable("CallVerification");
        e.HasKey(x => x.Id);
        e.Property(x => x.CodeHash).HasMaxLength(64);
        e.Property(x => x.CodeSentToMasked).HasMaxLength(256);
        e.HasIndex(x => new { x.CallId, x.AccountId }).IsUnique();
        e.HasOne<CallRecord>().WithMany().HasForeignKey(x => x.CallId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CallSmsConfiguration : IEntityTypeConfiguration<CallSms>
{
    public void Configure(EntityTypeBuilder<CallSms> e)
    {
        e.ToTable("CallSms");
        e.HasKey(x => x.Id);
        e.Property(x => x.To).HasMaxLength(40).IsRequired();
        e.Property(x => x.Body).HasMaxLength(500).IsRequired();
        e.Property(x => x.State).HasMaxLength(10).IsRequired();
        e.Property(x => x.MessageSid).HasMaxLength(64);
        e.Property(x => x.Error).HasMaxLength(300);
        e.HasIndex(x => x.CallId);
        e.HasOne<CallRecord>().WithMany().HasForeignKey(x => x.CallId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CallConsentConfiguration : IEntityTypeConfiguration<CallConsent>
{
    public void Configure(EntityTypeBuilder<CallConsent> e)
    {
        e.ToTable("CallConsent");
        e.HasKey(x => x.Id);
        e.Property(x => x.PhoneDigits).HasMaxLength(20).IsRequired();
        e.HasIndex(x => x.PhoneDigits).IsUnique();
        e.Property(x => x.ConsentSource).HasMaxLength(200);
        e.Property(x => x.UpdatedBy).HasMaxLength(200).IsRequired();
    }
}
