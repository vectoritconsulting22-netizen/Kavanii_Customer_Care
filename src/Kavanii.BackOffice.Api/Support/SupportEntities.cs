namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// A support ticket: raised in Kavanii, by chat, by email or phone, or imported from the old help desk. Never deleted. Its reference
/// (KAV-2026-000123, or KAV-1001 for tickets made before the yearly format) is what staff and customers quote.
/// </summary>
public sealed class SupportTicket
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Unique internal number. Tickets made before the yearly format were shown as KAV-{Number}.</summary>
    public long Number { get; set; }

    /// <summary>
    /// What staff and customers quote: KAV-{yyyy}-{000000} (per-year sequence, <see cref="TicketNumbers"/>) for new
    /// tickets, KAV-{Number} for older ones. Unique.
    /// </summary>
    public string? Reference { get; set; }

    public string Subject { get; set; } = "";

    /// <summary>One of <see cref="TicketStatuses"/>.</summary>
    public string Status { get; set; } = TicketStatuses.New;

    /// <summary>One of <see cref="TicketSources"/>.</summary>
    public string Source { get; set; } = TicketSources.Kavanii;

    /// <summary>Kavanii's practice id. Null for an email from someone not yet linked to a practice.</summary>
    public Guid? PracticeId { get; set; }

    public string? PracticeName { get; set; }

    /// <summary>The Kavanii person who raised it (from Kavanii's call), for "own tickets" and ticket events.</summary>
    public Guid? KavaniiUserId { get; set; }

    public string? RequesterName { get; set; }

    /// <summary>Where public replies are emailed. Lower case.</summary>
    public string? RequesterEmail { get; set; }

    public string? Category { get; set; }

    public string? Impact { get; set; }

    /// <summary>The Back Office staff member working it.</summary>
    public Guid? AssigneeId { get; set; }

    /// <summary>For tickets imported from the old help desk: import:{its ticket number}. Unique.</summary>
    public string? ExternalRef { get; set; }

    /// <summary>Kavanii's Idempotency-Key for the call that created it. Unique per practice.</summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>Page pattern in Kavanii (never ids or query strings), area, version and browser.</summary>
    public string? Route { get; set; }

    public string? Module { get; set; }

    public string? AppVersion { get; set; }

    public string? Browser { get; set; }

    /// <summary>One of <see cref="TicketPriorities"/>. "none" until someone sets it.</summary>
    public string Priority { get; set; } = TicketPriorities.None;

    /// <summary>
    /// Who set <see cref="Priority"/> and <see cref="Severity"/>: one of <see cref="PrioritySources"/>, or null when nobody
    /// has (older tickets, chats, imports). The AI sets it once, when a ticket arrives; after that it's the agent's.
    /// </summary>
    public string? PrioritySource { get; set; }

    /// <summary>How sure the AI was, 0 to 1 (null when the rules or an agent set it).</summary>
    public double? PriorityConfidence { get; set; }

    /// <summary>Why, one reason a line (the AI's, the rules', or the agent's own words). Null when none were given.</summary>
    public string? PriorityReasons { get; set; }

    public DateTime? PrioritySetUtc { get; set; }

    /// <summary>
    /// The AI wasn't sure of the priority (or couldn't be asked), so an agent was given the ticket to set it. Cleared when
    /// an agent sets the priority or severity.
    /// </summary>
    public bool PriorityCheckNeeded { get; set; }

    /// <summary>One of <see cref="TicketClassifications"/>, or null.</summary>
    public string? Classification { get; set; }

    /// <summary>Staff tags, lower case, comma separated (for example "login,sms"). Null when there are none.</summary>
    public string? Tags { get; set; }

    /// <summary>The requester's phone number, as staff typed it.</summary>
    public string? Phone { get; set; }

    /// <summary>The part of Kavanii it's about (for example "Appointments").</summary>
    public string? ProductName { get; set; }

    /// <summary>Secondary contacts copied on public replies ("Reply all"). Lower case, comma separated.</summary>
    public string? CcEmails { get; set; }

    /// <summary>How the problem was solved, for staff (never sent to the customer).</summary>
    public string? Resolution { get; set; }

    public string? ResolutionBy { get; set; }

    public DateTime? ResolutionUtc { get; set; }

    public DateTime CreatedUtc { get; set; }

    /// <summary>Last activity of any kind (for sorting).</summary>
    public DateTime UpdatedUtc { get; set; }

    /// <summary>
    /// When the customer last wrote (the first message, then each reply, by any channel). An agent who read the ticket
    /// before this sees it as a new reply (<see cref="TicketReads"/>).
    /// </summary>
    public DateTime? LastCustomerActivityUtc { get; set; }

    public DateTime? SolvedUtc { get; set; }

    public DateTime? ClosedUtc { get; set; }

    // ---------- Service desk (phase 2) ----------

    /// <summary>s1 (critical) to s4 (minor). Sets the SLA targets.</summary>
    public string Severity { get; set; } = TicketSeverities.S3;

    /// <summary>The desk's own category (a key from SupportCategory), separate from Kavanii's <see cref="Category"/>.</summary>
    public string? DeskCategory { get; set; }

    /// <summary>production, staging or training.</summary>
    public string Environment { get; set; } = TicketEnvironments.Production;

    /// <summary>The team working it (from the assignment rule, or set by staff).</summary>
    public string? AssignedTeam { get; set; }

    public DateTime? SlaResponseDueUtc { get; set; }

    public DateTime? SlaResolveDueUtc { get; set; }

    /// <summary>The first public reply from staff.</summary>
    public DateTime? FirstResponseUtc { get; set; }

    /// <summary>Set while the SLA clock is stopped (Pending customer or Pending third party).</summary>
    public DateTime? SlaPausedUtc { get; set; }

    /// <summary>SLA minutes spent paused so far (in the policy's clock: business or 24x7 minutes).</summary>
    public int SlaPausedMinutes { get; set; }

    /// <summary>When it was resolved (Resolved, Customer confirmation or Closed). Cleared when it reopens.</summary>
    public DateTime? ResolvedUtc { get; set; }

    public int ReopenedCount { get; set; }

    /// <summary>The ticket this one duplicates (status Duplicate).</summary>
    public Guid? DuplicateOfId { get; set; }

    /// <summary>Customer satisfaction, 1 to 5, given once the ticket is solved or closed.</summary>
    public int? CsatScore { get; set; }

    public string? CsatComment { get; set; }

    public DateTime? CsatUtc { get; set; }

    /// <summary>When the ticket first closed, so the customer can be asked to rate it.</summary>
    public DateTime? CsatInvitedUtc { get; set; }

    /// <summary>
    /// Where the automatic first look at a new ticket is (<see cref="TicketAutoReviewStates"/>): waiting, answered from
    /// the knowledge base, or given to a person. Null for tickets it doesn't look at (chats, phone, imports, staff-made).
    /// </summary>
    public string? AutoReview { get; set; }

    /// <summary>
    /// Set by the email intake (not stored): the message came as bulk mail (it has a List-Unsubscribe header), which the
    /// junk check on new tickets takes as a sign of marketing.
    /// </summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool BulkMail { get; set; }

    /// <summary>Set when staff accepted or dismissed the triage suggestion (the card is then hidden).</summary>
    public DateTime? TriageReviewedUtc { get; set; }

    public string NumberText => Reference ?? TicketNumbers.Format(Number);
}

/// <summary>Time a staff member spent on a ticket.</summary>
public sealed class SupportTimeEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TicketId { get; set; }

    public Guid StaffId { get; set; }

    public string StaffName { get; set; } = "";

    public int Minutes { get; set; }

    public string? Note { get; set; }

    /// <summary>The day the work was done (UTC midnight of that day).</summary>
    public DateTime WorkDateUtc { get; set; }

    public DateTime CreatedUtc { get; set; }
}

/// <summary>A saved reply ("macro"): text dropped into the reply box, and optionally a status to set with it.</summary>
public sealed class SupportMacro
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "";

    /// <summary>May use {{requester.name}}, {{requester.firstName}}, {{ticket.number}}, {{ticket.subject}}, {{agent.name}}.</summary>
    public string Text { get; set; } = "";

    /// <summary>A status the reply sets, or null to leave it.</summary>
    public string? SetStatus { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public static class TicketPriorities
{
    public const string None = "none";
    public const string Low = "low";
    public const string Medium = "medium";
    public const string High = "high";
    public const string Urgent = "urgent";

    public static readonly string[] All = [None, Low, Medium, High, Urgent];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);
}

public static class TicketClassifications
{
    public static readonly string[] All = ["question", "problem", "feature", "billing", "other"];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);
}

/// <summary>One message on a ticket: a public message (customer or support), an internal note, or a system line.</summary>
public sealed class SupportMessage
{
    /// <summary>Only goes up, so Kavanii's chat polling can ask for messages "after" one it has.</summary>
    public long Id { get; set; }

    public Guid TicketId { get; set; }

    /// <summary>public or internal. Internal notes never leave the Back Office.</summary>
    public string Visibility { get; set; } = MessageVisibility.Public;

    /// <summary>customer, support or system.</summary>
    public string From { get; set; } = MessageFrom.Customer;

    /// <summary>The staff member, for support messages and notes.</summary>
    public Guid? StaffId { get; set; }

    public string AuthorName { get; set; } = "";

    public string Text { get; set; } = "";

    /// <summary>How it arrived: kavanii, chat, email, agent, import or system.</summary>
    public string Channel { get; set; } = MessageChannels.Kavanii;

    /// <summary>The email's Message-ID (received, or the one the desk sent), for threading and duplicates.</summary>
    public string? EmailMessageId { get; set; }

    /// <summary>For an email from the customer: the sender's address, lower case. Only these addresses (and the
    /// requester's) can add to the ticket by email.</summary>
    public string? FromEmail { get; set; }

    /// <summary>Kavanii's Idempotency-Key for the call that added it. Unique per ticket.</summary>
    public string? IdempotencyKey { get; set; }

    public DateTime CreatedUtc { get; set; }
}

/// <summary>A PNG, JPG or PDF on a message. Checked by file signature when it arrived.</summary>
public sealed class SupportAttachment
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TicketId { get; set; }

    public long MessageId { get; set; }

    public string FileName { get; set; } = "";

    public string ContentType { get; set; } = "";

    public int SizeBytes { get; set; }

    public byte[] Content { get; set; } = [];

    public DateTime CreatedUtc { get; set; }
}

/// <summary>A live chat. Its messages are the ticket's messages; the ticket outlives the chat.</summary>
public sealed class SupportChat
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TicketId { get; set; }

    public Guid PracticeId { get; set; }

    public Guid KavaniiUserId { get; set; }

    /// <summary>waiting, active or ended.</summary>
    public string State { get; set; } = ChatStates.Waiting;

    public Guid? AgentId { get; set; }

    public string? AgentName { get; set; }

    public DateTime StartedUtc { get; set; }

    public DateTime? AcceptedUtc { get; set; }

    public DateTime? EndedUtc { get; set; }

    /// <summary>customer or support.</summary>
    public string? EndedBy { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>Whether a Support or Admin staff member is taking chats. Online = Available with a check-in in the last 2 minutes.</summary>
public sealed class SupportAgentPresence
{
    public Guid StaffUserId { get; set; }

    /// <summary>available or away.</summary>
    public string Status { get; set; } = AgentStatuses.Away;

    public DateTime LastSeenUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// Work to deliver: a ticket event to Kavanii (contract 6.4) or an email to a customer. Retried with a growing wait until
/// it's delivered, refused (a 4xx from Kavanii) or two days old.
/// </summary>
public sealed class SupportOutbox
{
    public long Id { get; set; }

    /// <summary>ticket-event or email.</summary>
    public string Kind { get; set; } = "";

    /// <summary>The event id sent to Kavanii (also unique for emails).</summary>
    public Guid EventId { get; set; } = Guid.NewGuid();

    public Guid? PracticeId { get; set; }

    public Guid? TicketId { get; set; }

    public string PayloadJson { get; set; } = "";

    public int Attempts { get; set; }

    public DateTime NextAttemptUtc { get; set; }

    public string? LastError { get; set; }

    public DateTime? LastAttemptUtc { get; set; }

    public DateTime? SentUtc { get; set; }

    /// <summary>Set when it won't be tried again (refused, or too old).</summary>
    public DateTime? GaveUpUtc { get; set; }

    public DateTime CreatedUtc { get; set; }
}

public static class TicketStatuses
{
    public const string New = "new";
    public const string Assigned = "assigned";
    public const string Acknowledged = "acknowledged";
    public const string InProgress = "in-progress";
    public const string PendingCustomer = "pending-customer";
    public const string PendingTechnical = "pending-technical";
    public const string PendingThirdParty = "pending-third-party";
    public const string Resolved = "resolved";
    public const string CustomerConfirmation = "customer-confirmation";
    public const string Closed = "closed";
    public const string Reopened = "reopened";
    public const string Escalated = "escalated";
    public const string Duplicate = "duplicate";

    /// <summary>
    /// Not a support request: marketing, spam or automated mail. Set by the automatic check on new email tickets (or by
    /// staff); nothing is sent to the sender and nobody is assigned. Staff change the status if it's real.
    /// </summary>
    public const string Junk = "junk";

    /// <summary>
    /// The statuses before the service desk: what Kavanii still knows (contract 6), and what old rows hold until the
    /// upgrade (<see cref="SupportDataUpgrade"/>) has run.
    /// </summary>
    public const string Open = "open";
    public const string Pending = "pending";
    public const string Solved = "solved";

    /// <summary>Every status staff can set, in the order the status list shows them.</summary>
    public static readonly string[] All =
    [
        New, Assigned, Acknowledged, InProgress, PendingCustomer, PendingTechnical, PendingThirdParty, Resolved,
        CustomerConfirmation, Closed, Reopened, Escalated, Duplicate, Junk,
    ];

    /// <summary>Kavanii's four (contract 6): open, pending, solved, closed.</summary>
    public static readonly string[] KavaniiStatuses = [Open, Pending, Solved, Closed];

    /// <summary>
    /// Still being worked (support or the customer owes a move), including the old open and pending. Usable in queries:
    /// <c>TicketStatuses.Active.Contains(t.Status)</c>.
    /// </summary>
    public static readonly string[] Active =
    [
        New, Assigned, Acknowledged, InProgress, PendingCustomer, PendingTechnical, PendingThirdParty, Reopened, Escalated,
        Open, Pending,
    ];

    /// <summary>Active and not paused: the SLA clock is running.</summary>
    public static readonly string[] SlaRunning =
        [New, Assigned, Acknowledged, InProgress, PendingTechnical, Reopened, Escalated, Open];

    /// <summary>Finished from support's side: resolved, waiting for the customer to confirm, closed or a duplicate.</summary>
    public static readonly string[] Finished = [Resolved, CustomerConfirmation, Closed, Duplicate, Junk, Solved];

    /// <summary>The SLA clock stops in these.</summary>
    public static readonly string[] SlaPaused = [PendingCustomer, PendingThirdParty, Pending];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);

    public static bool IsActive(string status) => Active.Contains(status);

    public static bool IsPaused(string status) => SlaPaused.Contains(status);

    /// <summary>Resolved or waiting for the customer to confirm (Kavanii shows "solved").</summary>
    public static bool IsSolved(string status) => status is Resolved or CustomerConfirmation or Solved;

    /// <summary>Final: the customer can't reply (closed, a duplicate or junk). A new email starts a new ticket.</summary>
    public static bool IsClosed(string status) => status is Closed or Duplicate or Junk;

    /// <summary>
    /// The one place the desk's statuses become Kavanii's four (contract 6). Everything sent to Kavanii (ticket events and
    /// the service API's ticket DTOs) goes through here.
    /// </summary>
    public static string ForKavanii(string status) => status switch
    {
        PendingCustomer or Pending => Pending,
        Resolved or CustomerConfirmation or Solved => Solved,
        Closed or Duplicate or Junk => Closed,
        // new, assigned, acknowledged, in-progress, pending-technical, pending-third-party, escalated, reopened, open
        _ => Open,
    };

    /// <summary>The desk statuses (old values too) that Kavanii sees as <paramref name="kavaniiStatus"/>.</summary>
    public static string[] FromKavanii(string kavaniiStatus) => kavaniiStatus switch
    {
        Open => [New, Assigned, Acknowledged, InProgress, PendingTechnical, PendingThirdParty, Escalated, Reopened, Open],
        Pending => [PendingCustomer, Pending],
        Solved => [Resolved, CustomerConfirmation, Solved],
        Closed => [Closed, Duplicate, Junk],
        _ => [],
    };

    /// <summary>
    /// Reads what staff (or an older screen or macro) sent: a desk status, or one of the old four (open becomes In
    /// progress, pending becomes Pending customer, solved becomes Resolved). Null when it isn't a status.
    /// </summary>
    public static string? Read(string? value)
    {
        var v = (value ?? "").Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');
        return v switch
        {
            Open => InProgress,
            Pending => PendingCustomer,
            Solved => Resolved,
            _ => IsValid(v) ? v : null,
        };
    }

    /// <summary>How an old row's status reads now (open: In progress when someone has it, else New).</summary>
    public static string Upgrade(string status, bool assigned) => status switch
    {
        Open => assigned ? InProgress : New,
        Pending => PendingCustomer,
        Solved => Resolved,
        _ => status,
    };

    /// <summary>Plain words for staff screens, emails and the audit log.</summary>
    public static string Label(string status) => status switch
    {
        New => "New",
        Assigned => "Assigned",
        Acknowledged => "Acknowledged",
        InProgress => "In progress",
        PendingCustomer => "Pending customer",
        PendingTechnical => "Pending technical team",
        PendingThirdParty => "Pending third party",
        Resolved => "Resolved",
        CustomerConfirmation => "Customer confirmation",
        Closed => "Closed",
        Reopened => "Reopened",
        Escalated => "Escalated",
        Duplicate => "Duplicate",
        Open => "Open",
        Pending => "Awaiting your reply",
        Solved => "Solved",
        _ => status,
    };
}

public static class TicketSeverities
{
    public const string S1 = "s1";
    public const string S2 = "s2";
    public const string S3 = "s3";
    public const string S4 = "s4";

    public static readonly string[] All = [S1, S2, S3, S4];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);

    public static string? Read(string? value)
    {
        var v = (value ?? "").Trim().ToLowerInvariant();
        return IsValid(v) ? v : null;
    }

    /// <summary>Kavanii's impact (critical, high, medium, low) as a starting severity.</summary>
    public static string FromImpact(string? impact) => impact switch
    {
        "critical" => S1,
        "high" => S2,
        "low" => S4,
        _ => S3,
    };

    public static string Label(string severity) => severity.ToUpperInvariant();

    /// <summary>The priority that usually goes with a severity.</summary>
    public static string Priority(string severity) => severity switch
    {
        S1 => TicketPriorities.Urgent,
        S2 => TicketPriorities.High,
        S3 => TicketPriorities.Medium,
        _ => TicketPriorities.Low,
    };
}

/// <summary>Who set a ticket's priority (<see cref="SupportTicket.PrioritySource"/>).</summary>
public static class PrioritySources
{
    /// <summary>The AI, when the ticket arrived.</summary>
    public const string Ai = "ai";

    /// <summary>The keyword rules, because the AI couldn't be asked or didn't answer in time.</summary>
    public const string Rules = "rules";

    /// <summary>A person on the desk.</summary>
    public const string Agent = "agent";
}

public static class TicketEnvironments
{
    public const string Production = "production";
    public const string Staging = "staging";
    public const string Training = "training";

    public static readonly string[] All = [Production, Staging, Training];
}

/// <summary>Who may own (be assigned) a ticket: the support desk and the technical team.</summary>
public static class TicketOwners
{
    /// <summary>Who can own a ticket: staff who work the desk or the technical workspace.</summary>
    public static readonly string[] Permissions =
        [global::Kavanii.BackOffice.Api.Security.Perms.TicketsEdit, global::Kavanii.BackOffice.Api.Security.Perms.TechnicalUse];

    public static System.Linq.Expressions.Expression<Func<global::Kavanii.BackOffice.Api.Data.StaffUser, bool>> Filter =>
        global::Kavanii.BackOffice.Api.Security.Perms.Any(Permissions);

    public static bool CanOwn(global::Kavanii.BackOffice.Api.Data.StaffUser staff) =>
        global::Kavanii.BackOffice.Api.Security.Perms.Can(staff, Permissions);

    public const string Rule = "Choose an active staff member who works the support desk or the technical workspace.";
}

public static class TicketSources
{
    public const string Kavanii = "kavanii";
    public const string Chat = "chat";
    public const string Email = "email";
    /// <summary>Brought across from the old help desk (no longer done; these tickets are kept as they are).</summary>
    public const string Imported = "import";

    /// <summary>A chat started by a visitor on Kavanii's website (anonymous until staff link it to a customer).</summary>
    public const string WebChat = "web-chat";

    /// <summary>Made from a phone call in the contact centre (by staff, or by the AI phone agent).</summary>
    public const string Phone = "phone";

    public static readonly string[] All = [Kavanii, Chat, Email, Imported, WebChat, Phone];

    /// <summary>
    /// The source as Kavanii knows it (contract 6.1: kavanii, chat, email, import). A website chat linked to a
    /// practice shows there as a chat; a phone ticket is a conversation with support, so it shows as a chat too.
    /// </summary>
    public static string ForKavanii(string source) => source is WebChat or Phone ? Chat : source;
}

public static class MessageVisibility
{
    public const string Public = "public";
    public const string Internal = "internal";
}

public static class MessageFrom
{
    public const string Customer = "customer";
    public const string Support = "support";
    public const string System = "system";
}

public static class MessageChannels
{
    public const string Kavanii = "kavanii";
    public const string Chat = "chat";
    public const string Email = "email";
    public const string Agent = "agent";
    /// <summary>Brought across from the old help desk.</summary>
    public const string Imported = "import";
    public const string System = "system";

    /// <summary>Written by the automated chat assistant (<see cref="IChatAgent"/>).</summary>
    public const string Ai = "ai";
}

public static class ChatStates
{
    public const string Waiting = "waiting";
    public const string Active = "active";
    public const string Ended = "ended";
}

public static class AgentStatuses
{
    public const string Available = "available";
    public const string Away = "away";
}

public static class OutboxKinds
{
    public const string TicketEvent = "ticket-event";
    public const string Email = "email";
}

public static class TicketEventTypes
{
    public const string Replied = "ticket.replied";
    public const string Status = "ticket.status";
    public const string ChatAccepted = "chat.accepted";
    public const string ChatMessage = "chat.message";
    public const string ChatEnded = "chat.ended";
}

public static partial class TicketNumbers
{
    public const string Prefix = "KAV-";

    /// <summary>
    /// Where the format for new tickets is set. {yyyy} (or {yy}) is the year in Sydney and {000000} the sequence, which
    /// starts again at 1 each year.
    /// </summary>
    public const string FormatKey = "Support:TicketNumberFormat";

    public const string DefaultFormat = "KAV-{yyyy}-{000000}";

    /// <summary>The old shape, KAV-{Number}, kept by tickets made before the yearly format.</summary>
    public static string Format(long number) => Prefix + number;

    /// <summary>"KAV-123", "kav-123" or "123" to 123 (old numbers only; KAV-2026-000123 isn't one).</summary>
    public static long? Parse(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) t = t[Prefix.Length..];
        return long.TryParse(t, System.Globalization.NumberStyles.None, null, out var n) && n > 0 ? n : null;
    }

    /// <summary>The text before and after the sequence for one year, and the sequence's width.</summary>
    public static (string Before, int Width, string After) Pattern(string? format, int year)
    {
        var f = string.IsNullOrWhiteSpace(format) ? DefaultFormat : format.Trim();
        var m = SequenceToken().Match(f);
        if (!m.Success || f.Length > 40 || m.Groups[1].Value.Length > 12) return Pattern(DefaultFormat, year);
        string Fill(string part) => part.Replace("{yyyy}", year.ToString("0000")).Replace("{yy}", (year % 100).ToString("00"));
        return (Fill(f[..m.Index]), m.Groups[1].Value.Length, Fill(f[(m.Index + m.Length)..]));
    }

    /// <summary>KAV-2026-000123.</summary>
    public static string Render(string? format, int year, long sequence)
    {
        var (before, width, after) = Pattern(format, year);
        return before + sequence.ToString(new string('0', width)) + after;
    }

    /// <summary>The sequence in a reference made with this format and year, or null when it isn't one.</summary>
    public static long? SequenceOf(string? reference, string? format, int year)
    {
        var (before, _, after) = Pattern(format, year);
        if (reference is null || reference.Length <= before.Length + after.Length ||
            !reference.StartsWith(before, StringComparison.Ordinal) || !reference.EndsWith(after, StringComparison.Ordinal))
            return null;
        var digits = reference[before.Length..(reference.Length - after.Length)];
        return digits.All(char.IsAsciiDigit) && long.TryParse(digits, out var n) ? n : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\{(0+)\}")]
    private static partial System.Text.RegularExpressions.Regex SequenceToken();
}

public static class SupportAuditActions
{
    public const string Reply = "support.reply";
    public const string Note = "support.note";
    public const string Assign = "support.assign";
    public const string Status = "support.status";
    public const string LinkPractice = "support.link-practice";
    public const string Presence = "support.presence";
    public const string ChatAccept = "support.chat-accept";
    public const string ChatMessage = "support.chat-message";
    public const string ChatEnd = "support.chat-end";
    public const string ImportDryRun = "support.import-dry-run";
    public const string Import = "support.import";
    public const string EmailIn = "support.email-in";
    public const string Properties = "support.properties";
    public const string Resolution = "support.resolution";
    public const string TimeAdd = "support.time-add";
    public const string TimeRemove = "support.time-remove";
    public const string MacroSave = "support.macro-save";
    public const string Escalate = "support.escalate";
    public const string Duplicate = "support.duplicate";
    public const string AutoAnswer = "support.auto-answer";
    public const string Junk = "support.junk";
    public const string NotJunk = "support.not-junk";
    public const string ConvertToLead = "support.convert-to-lead";
    public const string TicketDeleted = "support.ticket-deleted";

    /// <summary>An agent marked every ticket as read for themselves (D7: the only read-state change audited).</summary>
    public const string ReadAll = "support.read-all";
    public const string Link = "support.link";
    public const string WorkItem = "support.work-item";
    public const string Triage = "support.triage";
    public const string Csat = "support.csat";
    public const string AutoAssign = "support.auto-assign";
    public const string AutoClose = "support.auto-close";
    public const string RuleSave = "support.rule-save";
    public const string TeamSave = "support.team-save";
    public const string SlaSave = "support.sla-save";
    public const string CategorySave = "support.category-save";
    public const string ChatTransfer = "support.chat-transfer";
    public const string ChatHandover = "support.chat-handover";
    public const string Callback = "support.callback";
    public const string WebChatStart = "support.web-chat-start";
    public const string WebChatRating = "support.web-chat-rating";
}
