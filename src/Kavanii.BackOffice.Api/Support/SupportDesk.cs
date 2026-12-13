using System.Text.Json;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Kavanii.BackOffice.Api.Security;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>A staff member acting on the desk.</summary>
public sealed record AgentRef(Guid Id, string Name);

/// <summary>
/// The support desk's rules in one place: numbering, adding messages and files, status changes (with the SLA clock),
/// automatic assignment, chats, and queuing what has to go out (ticket events to Kavanii, emails to customers) through
/// the outbox.
/// </summary>
public sealed class SupportDesk(BackOfficeDbContext db, TimeProvider clock, SupportLive live, SupportOutboxSignal signal,
    IOptionsMonitor<EmailOptions> email, IConfiguration configuration, AuditLog audit)
{
    public const long FirstNumber = 1001;
    public static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(2);

    /// <summary>A resolved ticket the customer hasn't answered in this long closes on its own.</summary>
    public static readonly TimeSpan ConfirmationWindow = TimeSpan.FromDays(7);

    internal static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    private static readonly Lazy<TimeZoneInfo> Sydney = new(() => SupportHours.Parse(SupportHours.Default).Zone);

    private SlaEngine? _sla;

    public BackOfficeDbContext Db => db;

    /// <summary>Tells the agent consoles that something changed.</summary>
    public SupportLive Live => live;

    public IConfiguration Configuration => configuration;

    public DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>The SLA engine, counting business time in <c>Support:BusinessHours</c> (else <c>Support:Hours</c>).</summary>
    public SlaEngine Sla => _sla ??= new SlaEngine(db, SlaClock.BusinessHours(configuration));

    public AssignmentEngine Assignment => new(db, Now);

    /// <summary>The triage behind the suggestion card. Keyword rules unless another <see cref="ITicketTriage"/> is given.</summary>
    public ITicketTriage Triage { get; set; } = new KeywordTicketTriage();

    // ---------- Tickets ----------

    /// <summary>
    /// Saves a new ticket with its first message and files: gives it the next reference for its year, works out its SLA
    /// due times, then runs the assignment rules (not for imported tickets, which are history).
    /// </summary>
    public async Task<SupportTicket> CreateAsync(SupportTicket ticket, SupportMessage? first, IReadOnlyList<CheckedFile> files,
        CancellationToken ct)
    {
        var now = Now;
        if (ticket.CreatedUtc == default) ticket.CreatedUtc = now;
        if (ticket.UpdatedUtc == default) ticket.UpdatedUtc = ticket.CreatedUtc;
        var imported = ticket.Source == TicketSources.Imported;
        // A ticket raised in Kavanii or by email gets its priority from the AI now, once, so the customer is told it and
        // the reply time straight away. Not sure (or the AI couldn't answer): an agent sets it, so the ticket goes to the
        // least busy one. With the AI switched off, nothing changes: the keyword rules and assignment rules work it.
        var unsure = false;
        TriageSuggestion? triaged = null;
        if (!imported && Triage.AiOn && TicketAutoReview.Looks(ticket) && TicketStatuses.IsActive(ticket.Status) &&
            ticket.PrioritySource is null && ticket.AssigneeId is null)
        {
            triaged = await PrioritiseAsync(ticket, first?.Text, now, ct);
            unsure = ticket.PriorityCheckNeeded;
        }
        // An email that isn't a support request (marketing, spam, automated mail) is marked as junk: nobody is told,
        // nobody is assigned and no SLA runs. Staff change the status if it's real.
        var junk = imported ? null : JunkVerdict(ticket, triaged);
        if (junk is not null)
        {
            ticket.Status = TicketStatuses.Junk;
            ticket.AutoReview = TicketAutoReviewStates.Junk;
            ticket.ResolvedUtc = ticket.SolvedUtc = ticket.ClosedUtc = now;
            unsure = false;
        }
        if (TicketStatuses.IsActive(ticket.Status) && !imported) await Sla.ComputeAsync(ticket, ct);
        // Tickets raised in Kavanii or by email get the automatic first look (an answer from the knowledge base, or a
        // person) instead of the rules straight away. Chats, calls and imports already have someone on them, or are history.
        var review = !imported && !unsure && TicketAutoReview.On(configuration) && TicketAutoReview.Looks(ticket) &&
                     TicketStatuses.IsActive(ticket.Status) && ticket.AssigneeId is null;
        if (review) ticket.AutoReview = TicketAutoReviewStates.Pending;
        if (TicketStatuses.IsPaused(ticket.Status)) SlaEngine.Pause(ticket, ticket.CreatedUtc);

        var format = configuration[TicketNumbers.FormatKey];
        var year = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(ticket.CreatedUtc, DateTimeKind.Utc), Sydney.Value).Year;
        for (var attempt = 0; ; attempt++)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            ticket.Number = ((await db.SupportTickets.MaxAsync(t => (long?)t.Number, ct)) ?? FirstNumber - 1) + 1;
            ticket.Reference = await NextReferenceAsync(format, year, ct);
            db.SupportTickets.Add(ticket);
            try
            {
                await db.SaveChangesAsync(ct);
                if (first is not null) await AddMessageCoreAsync(ticket, first, files, ct);
                await tx.CommitAsync(ct);
                break;
            }
            catch (DbUpdateException)
            {
                await tx.RollbackAsync(ct);
                foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList())
                    entry.State = EntityState.Detached;
                if (first is not null) first.Id = 0;
                // The same idempotency key saved by a parallel call: the caller returns that ticket. Otherwise someone
                // else took the number at the same moment, so try the next one.
                if (attempt >= 4 || await KeyTakenAsync(ticket, ct)) throw;
            }
        }

        if (junk is { } j)
        {
            await AddSystemMessageAsync(ticket, Cut($"Marked as junk ({JunkKinds.Label(j.Kind)}). {j.Why} Nothing was sent " +
                "to the sender and nobody was assigned. If it's a real request, change the status.", 2000), false, ct);
            await audit.WriteAsync(AuditActorTypes.System, triaged?.Source == PrioritySources.Ai ? "ai" : "rules",
                "Junk check", SupportAuditActions.Junk, Target(ticket), AuditStatus.Success, Cut(j.Why, 500));
        }
        if (review) signal.Kick();
        else if (unsure)
            await HandToPersonAsync(ticket, first?.Text, "The AI wasn't sure how urgent it is, so an agent sets the priority.",
                null, reopened: false, ct, leastBusyOnly: true);
        else if (!imported && TicketStatuses.IsActive(ticket.Status) && ticket.AssigneeId is null)
            await AssignNewAsync(ticket, first?.Text, ct);
        await live.ChangedAsync(LiveKinds.Ticket, ticket.Id, TicketLiveEvents.Created);
        return ticket;
    }

    /// <summary>The next reference for the year: KAV-2026-000001, KAV-2026-000002, ... (the format is configurable).</summary>
    private async Task<string> NextReferenceAsync(string? format, int year, CancellationToken ct)
    {
        var (before, _, _) = TicketNumbers.Pattern(format, year);
        var latest = await db.SupportTickets.AsNoTracking()
            .Where(t => t.Reference != null && t.Reference.StartsWith(before))
            .OrderByDescending(t => t.Reference!.Length).ThenByDescending(t => t.Reference)
            .Select(t => t.Reference).Take(20).ToListAsync(ct);
        var last = latest.Select(r => TicketNumbers.SequenceOf(r, format, year)).Max() ?? 0;
        return TicketNumbers.Render(format, year, last + 1);
    }

    /// <summary>True when the failure was the idempotency key (the caller then returns the existing ticket).</summary>
    private async Task<bool> KeyTakenAsync(SupportTicket ticket, CancellationToken ct) =>
        ticket.IdempotencyKey is not null && await db.SupportTickets.AsNoTracking()
            .AnyAsync(t => t.PracticeId == ticket.PracticeId && t.IdempotencyKey == ticket.IdempotencyKey && t.Id != ticket.Id, ct);

    private async Task AddMessageCoreAsync(SupportTicket ticket, SupportMessage message, IReadOnlyList<CheckedFile> files,
        CancellationToken ct)
    {
        message.TicketId = ticket.Id;
        if (message.CreatedUtc == default) message.CreatedUtc = Now;
        // Every message goes through here, so this is the one place "the customer wrote" is recorded (for NEW REPLY).
        if (message.From == MessageFrom.Customer && message.Visibility == MessageVisibility.Public &&
            ticket.Source != TicketSources.Imported &&
            (ticket.LastCustomerActivityUtc is null || ticket.LastCustomerActivityUtc < message.CreatedUtc))
            ticket.LastCustomerActivityUtc = message.CreatedUtc;
        db.SupportMessages.Add(message);
        await db.SaveChangesAsync(ct);
        foreach (var f in files)
            db.SupportAttachments.Add(new SupportAttachment
            {
                TicketId = ticket.Id, MessageId = message.Id, FileName = f.FileName, ContentType = f.ContentType,
                SizeBytes = f.Content.Length, Content = f.Content, CreatedUtc = message.CreatedUtc,
            });
        if (files.Count > 0) await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A message from the customer (Kavanii, chat or email). Reopens a resolved or pending-customer ticket (status
    /// Reopened; Kavanii sees it open again) and starts the SLA clock again. Nothing goes back to Kavanii: the person
    /// wrote it.
    /// </summary>
    public async Task<SupportMessage> AddCustomerMessageAsync(SupportTicket ticket, string text, string author, string channel,
        IReadOnlyList<CheckedFile> files, string? idempotencyKey, string? emailMessageId, CancellationToken ct,
        string? fromEmail = null)
    {
        var message = new SupportMessage
        {
            Visibility = MessageVisibility.Public, From = MessageFrom.Customer, AuthorName = author, Text = text,
            Channel = channel, IdempotencyKey = idempotencyKey, EmailMessageId = emailMessageId, FromEmail = fromEmail,
        };
        var wasSolved = TicketStatuses.IsSolved(ticket.Status);
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await AddMessageCoreAsync(ticket, message, files, ct);
            if (wasSolved || ticket.Status is TicketStatuses.PendingCustomer or TicketStatuses.Pending)
            {
                await ApplyStatusAsync(ticket, TicketStatuses.Reopened, message.CreatedUtc, ct);
                if (wasSolved) ticket.ReopenedCount++;
            }
            ticket.UpdatedUtc = message.CreatedUtc;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        // The automatic answer didn't do it: a person takes it from here (no second automatic try).
        if (wasSolved && ticket.AutoReview == TicketAutoReviewStates.Answered && ticket.AssigneeId is null &&
            TicketAutoReview.On(configuration))
            await HandToPersonAsync(ticket, text, "The customer replied to the automatic answer, so it needs a person.", null,
                reopened: true, ct);
        await live.ChangedAsync(LiveKinds.Ticket, ticket.Id, TicketLiveEvents.CustomerReply);
        return message;
    }

    /// <summary>A line the desk adds itself (a chat joined or ended, an import note).</summary>
    public async Task<SupportMessage> AddSystemMessageAsync(SupportTicket ticket, string text, bool isPublic, CancellationToken ct)
    {
        var message = new SupportMessage
        {
            Visibility = isPublic ? MessageVisibility.Public : MessageVisibility.Internal, From = MessageFrom.System,
            AuthorName = "Kavanii support", Text = text, Channel = MessageChannels.System,
        };
        await AddMessageCoreAsync(ticket, message, [], ct);
        return message;
    }

    /// <summary>
    /// An agent's public reply or internal note. A public reply is emailed to the requester and told to the Kavanii person;
    /// during a live chat it's a chat message instead (no email). The first public reply stops the response SLA clock.
    /// An optional status is set at the same time.
    /// </summary>
    public async Task<SupportMessage> AddAgentMessageAsync(SupportTicket ticket, AgentRef agent, string text, bool isInternal,
        string? newStatus, CancellationToken ct, bool replyAll = false)
    {
        var now = Now;
        var message = new SupportMessage
        {
            Visibility = isInternal ? MessageVisibility.Internal : MessageVisibility.Public, From = MessageFrom.Support,
            StaffId = agent.Id, AuthorName = agent.Name, Text = text, Channel = MessageChannels.Agent, CreatedUtc = now,
        };

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await AddMessageCoreAsync(ticket, message, [], ct);
            var kavaniiBefore = TicketStatuses.ForKavanii(ticket.Status);
            var statusChanged = newStatus is not null && newStatus != ticket.Status;
            if (statusChanged) await ApplyStatusAsync(ticket, newStatus!, now, ct);
            ticket.UpdatedUtc = now;
            if (!isInternal)
            {
                ticket.FirstResponseUtc ??= now;
                if (ticket.AssigneeId is null) SetAssignee(ticket, agent.Id, null);
            }

            if (!isInternal)
            {
                var chat = await db.SupportChats.FirstOrDefaultAsync(c => c.TicketId == ticket.Id && c.State != ChatStates.Ended, ct);
                if (chat is not null)
                {
                    chat.UpdatedUtc = now;
                    EnqueueEvent(ticket, TicketEventTypes.ChatMessage, chat, message, now);
                }
                else
                {
                    EnqueueEvent(ticket, TicketEventTypes.Replied, null, message, now);
                    EnqueueEmail(ticket, message, now, replyAll);
                }
            }
            else if (statusChanged && TicketStatuses.ForKavanii(ticket.Status) != kavaniiBefore)
            {
                EnqueueEvent(ticket, TicketEventTypes.Status, null, null, now);
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        signal.Kick();
        await live.ChangedAsync(LiveKinds.Ticket, ticket.Id);
        return message;
    }

    /// <summary>
    /// Changes the status. Kavanii is told only when what it sees (open, pending, solved, closed) changes. Setting
    /// Reopened on a resolved or closed ticket counts a reopen. Returns false when it was already that status.
    /// </summary>
    public async Task<bool> SetStatusAsync(SupportTicket ticket, string status, CancellationToken ct)
    {
        if (ticket.Status == status) return false;
        var now = Now;
        var before = ticket.Status;
        await ApplyStatusAsync(ticket, status, now, ct);
        if (status == TicketStatuses.Reopened && (TicketStatuses.IsSolved(before) || TicketStatuses.IsClosed(before)))
            ticket.ReopenedCount++;
        // Taken out of Junk: it's a real request, so its reply and resolve times start now it's being worked.
        if (before == TicketStatuses.Junk && TicketStatuses.IsActive(status)) await Sla.ComputeAsync(ticket, ct);
        ticket.UpdatedUtc = now;
        if (TicketStatuses.ForKavanii(before) != TicketStatuses.ForKavanii(status))
            EnqueueEvent(ticket, TicketEventTypes.Status, null, null, now);
        await db.SaveChangesAsync(ct);
        signal.Kick();
        await live.ChangedAsync(LiveKinds.Ticket, ticket.Id, TicketLiveEvents.ForStatus(status));
        return true;
    }

    /// <summary>
    /// Sets the status and what goes with it: the SLA clock stops in Pending customer and Pending third party and starts
    /// again after; resolved and closed times are set or cleared; a closed ticket can be rated. Doesn't save.
    /// </summary>
    public async Task ApplyStatusAsync(SupportTicket ticket, string status, DateTime now, CancellationToken ct)
    {
        var before = ticket.Status;
        ticket.Status = status;

        if (TicketStatuses.IsPaused(status)) SlaEngine.Pause(ticket, now);
        else if (ticket.SlaPausedUtc is not null) await Sla.ResumeAsync(ticket, now, ct);

        var wasDone = TicketStatuses.IsSolved(before) || TicketStatuses.IsClosed(before);
        if (TicketStatuses.IsSolved(status))
        {
            ticket.ResolvedUtc = wasDone ? ticket.ResolvedUtc ?? ticket.SolvedUtc ?? now : now;
            ticket.SolvedUtc = ticket.ResolvedUtc;
            ticket.ClosedUtc = null;
        }
        else if (TicketStatuses.IsClosed(status))
        {
            ticket.ResolvedUtc = wasDone ? ticket.ResolvedUtc ?? ticket.SolvedUtc ?? now : now;
            ticket.SolvedUtc ??= ticket.ResolvedUtc;
            ticket.ClosedUtc = now;
            if (status == TicketStatuses.Closed) ticket.CsatInvitedUtc ??= now;
        }
        else
        {
            ticket.ResolvedUtc = null;
            ticket.SolvedUtc = null;
            ticket.ClosedUtc = null;
            if (status == TicketStatuses.New && ticket.AssigneeId is not null) ticket.Status = TicketStatuses.Assigned;
        }
    }

    /// <summary>Gives the ticket an owner (or none): a New ticket becomes Assigned, an Assigned one with nobody New. Doesn't save.</summary>
    public static void SetAssignee(SupportTicket ticket, Guid? staffId, string? team)
    {
        ticket.AssigneeId = staffId;
        if (team is not null) ticket.AssignedTeam = team;
        if (staffId is not null && ticket.Status == TicketStatuses.New) ticket.Status = TicketStatuses.Assigned;
        else if (staffId is null && ticket.Status == TicketStatuses.Assigned) ticket.Status = TicketStatuses.New;
    }

    // ---------- Assignment, escalation, duplicates, confirmation ----------

    /// <summary>The triage suggestion for a ticket (from its subject and first customer message).</summary>
    public async Task<TriageSuggestion> SuggestAsync(SupportTicket t, string? firstText, CancellationToken ct)
    {
        firstText ??= await db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == t.Id && m.From == MessageFrom.Customer).OrderBy(m => m.Id).Select(m => m.Text)
            .FirstOrDefaultAsync(ct);
        var categories = await db.Set<SupportCategory>().AsNoTracking().ToListAsync(ct);
        return Triage.Suggest(t.Subject, firstText, t.Source == TicketSources.Kavanii ? t.Impact : null, categories);
    }

    /// <summary>The junk check on new email tickets is on (<c>Support:Junk:Enabled</c>, default on).</summary>
    public bool JunkCheckOn => configuration.GetValue("Support:Junk:Enabled", true);

    /// <summary>How sure the AI must be before it marks an email as junk (<c>Support:Junk:MinConfidence</c>, default 0.8).</summary>
    public double JunkMinConfidence => Math.Clamp(configuration.GetValue("Support:Junk:MinConfidence", 0.8), 0, 1);

    /// <summary>
    /// Whether a new email ticket is junk, and why: the AI's reading when it's sure enough, else (only when the AI didn't
    /// read it) bulk mail with an unsubscribe header. Null for anything else, and for tickets raised in Kavanii, by chat or
    /// by phone, which are always real.
    /// </summary>
    public (string Kind, string Why)? JunkVerdict(SupportTicket ticket, TriageSuggestion? triaged)
    {
        if (!JunkCheckOn || ticket.Source != TicketSources.Email || !TicketStatuses.IsActive(ticket.Status) ||
            ticket.AssigneeId is not null) return null;
        if (triaged is { Source: PrioritySources.Ai })
        {
            if (triaged.Junk is not { } kind || triaged.JunkConfidence < JunkMinConfidence) return null;
            var why = triaged.JunkReason is { Length: > 0 } r ? r.TrimEnd('.') + "." : "";
            return (kind, $"The AI read it as {JunkKinds.Label(kind)} ({Math.Round(triaged.JunkConfidence * 100)}% sure). {why}".Trim());
        }
        return ticket.BulkMail
            ? (JunkKinds.Marketing, "It came as bulk mail (it has an unsubscribe header), not from someone asking for help.")
            : null;
    }

    /// <summary>The lowest AI confidence that sets a priority without an agent checking it (<c>Support:AiPriority:MinConfidence</c>).</summary>
    public double PriorityMinConfidence => Math.Clamp(configuration.GetValue("Support:AiPriority:MinConfidence", 0.6), 0, 1);

    /// <summary>
    /// Sets a new ticket's priority, severity and (when the AI is sure) category from the AI, once. When the AI wasn't
    /// sure or couldn't be asked, the keyword rules' priority stands for now and an agent is to set it
    /// (<see cref="SupportTicket.PriorityCheckNeeded"/>). Returns the suggestion. Doesn't save.
    /// </summary>
    public async Task<TriageSuggestion> PrioritiseAsync(SupportTicket ticket, string? firstText, DateTime now, CancellationToken ct)
    {
        var categories = await db.Set<SupportCategory>().AsNoTracking().ToListAsync(ct);
        var s = await Triage.TriageAsync(ticket.Subject, firstText, ticket.Source == TicketSources.Kavanii ? ticket.Impact : null,
            categories, ct);
        var sure = s.Source == PrioritySources.Ai && s.Confidence >= PriorityMinConfidence;
        ticket.Severity = s.Severity;
        ticket.Priority = s.Priority;
        if (sure && ticket.DeskCategory is null && categories.Any(c => c.Key == s.Category)) ticket.DeskCategory = s.Category;
        ticket.PrioritySource = s.Source;
        ticket.PriorityConfidence = s.Source == PrioritySources.Ai ? s.Confidence : null;
        var reasons = s.Reasons.Select(r => r.StartsWith("AI: ", StringComparison.Ordinal) ? r[4..] : r)
            .Where(r => r.Length > 0).Take(3).ToList();
        ticket.PriorityReasons = reasons.Count == 0 ? null : Cut(string.Join("\n", reasons), 1000);
        ticket.PrioritySetUtc = now;
        ticket.PriorityCheckNeeded = !sure;
        return s;
    }

    /// <summary>The priority already set on the ticket, as a suggestion (so the first look doesn't ask the AI again).</summary>
    public static TriageSuggestion? Stored(SupportTicket t) => t.PrioritySource is null
        ? null
        : new TriageSuggestion(t.DeskCategory ?? "other", t.DeskCategory ?? "Other", t.Severity, t.Priority,
            t.PriorityConfidence ?? 0, Lines(t.PriorityReasons), t.PrioritySource);

    /// <summary>Stored reasons, one a line.</summary>
    public static string[] Lines(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Runs the assignment rules on a new ticket and records the decision. Rules about category use the suggested
    /// category while the ticket has none.
    /// </summary>
    /// <param name="leastBusyFallback">When no rule finds anyone, give it to the least busy available agent instead of
    /// leaving it in the Unassigned queue (the automatic first look does this).</param>
    /// <param name="leastBusyOnly">Skip the rules: the least busy available agent (the AI wasn't sure of the priority).</param>
    public async Task<AssignmentDecision> AssignNewAsync(SupportTicket ticket, string? firstText, CancellationToken ct,
        TriageSuggestion? suggestion = null, bool leastBusyFallback = false, bool leastBusyOnly = false)
    {
        var engine = Assignment;
        AssignmentOutcome outcome;
        if (leastBusyOnly)
        {
            outcome = await engine.LeastBusyAsync("The AI wasn't sure of the priority", ct);
        }
        else
        {
            if (ticket.DeskCategory is null) suggestion ??= await SuggestAsync(ticket, firstText, ct);
            else suggestion = null;
            outcome = await engine.DecideAsync(ticket, ct, category: suggestion?.Category);
            if (outcome.StaffId is null && leastBusyFallback) outcome = await engine.LeastBusyAsync(outcome.Reason, ct);
        }
        var decision = engine.Record(ticket, outcome, AssignmentKinds.Auto);
        if (outcome.StaffId is { } staffId) SetAssignee(ticket, staffId, outcome.Team);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditActorTypes.System, "assignment", "Assignment rules", SupportAuditActions.AutoAssign,
            Target(ticket), AuditStatus.Success,
            outcome.StaffId is null ? "Left in the Unassigned queue." : $"Assigned to {outcome.StaffName}.");
        return decision;
    }

    /// <summary>
    /// The automatic first look answered from the knowledge base: the answer goes to the customer (email and Kavanii) from
    /// the automated assistant, and the ticket waits in Customer confirmation. A reply reopens it for a person; no reply
    /// closes it after 7 days. Doesn't count as support's first response.
    /// </summary>
    public async Task<SupportMessage> AutoAnswerAsync(SupportTicket ticket, string text, string note, CancellationToken ct)
    {
        var now = Now;
        var message = new SupportMessage
        {
            Visibility = MessageVisibility.Public, From = MessageFrom.System, AuthorName = ChatAssistant.Name, Text = text,
            Channel = MessageChannels.Ai, CreatedUtc = now,
        };
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await AddMessageCoreAsync(ticket, message, [], ct);
            await AddSystemMessageAsync(ticket, Cut("Answered automatically from the knowledge base. " + note, 2000), false, ct);
            await ApplyStatusAsync(ticket, TicketStatuses.CustomerConfirmation, now, ct);
            ticket.AutoReview = TicketAutoReviewStates.Answered;
            ticket.UpdatedUtc = now;
            EnqueueEvent(ticket, TicketEventTypes.Replied, null, message, now);
            EnqueueEmail(ticket, message, now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        signal.Kick();
        await audit.WriteAsync(AuditActorTypes.System, "ai", ChatAssistant.Name, SupportAuditActions.AutoAnswer, Target(ticket),
            AuditStatus.Success, Cut(note, 500));
        await live.ChangedAsync(LiveKinds.Ticket, ticket.Id);
        return message;
    }

    /// <summary>
    /// Gives the ticket to a person: the assignment rules, else the least busy available agent. The customer is told who
    /// has it and that they'll hear back as soon as possible; staff see why it wasn't answered automatically.
    /// </summary>
    public async Task<AssignmentDecision> HandToPersonAsync(SupportTicket ticket, string? firstText, string why,
        TriageSuggestion? suggestion, bool reopened, CancellationToken ct, bool leastBusyOnly = false)
    {
        var decision = await AssignNewAsync(ticket, firstText, ct, suggestion, leastBusyFallback: true, leastBusyOnly: leastBusyOnly);
        var now = Now;
        var who = decision.ChosenName is { Length: > 0 } name ? FirstName(name) : null;
        var text = (reopened, who) switch
        {
            (true, not null) => $"Thanks for letting us know. Your ticket {ticket.NumberText} is now with {who} from our " +
                                "support team, who will get back to you as soon as possible.",
            (true, null) => $"Thanks for letting us know. Your ticket {ticket.NumberText} is now with our support team, and " +
                            "someone will get back to you as soon as possible.",
            (false, not null) => $"Thanks for contacting Kavanii support. Your ticket {ticket.NumberText} has been assigned " +
                                 $"to {who} from our support team, who will get back to you as soon as possible.",
            _ => $"Thanks for contacting Kavanii support. We've received your ticket {ticket.NumberText} and someone from " +
                 "our support team will get back to you as soon as possible.",
        };
        var message = new SupportMessage
        {
            Visibility = MessageVisibility.Public, From = MessageFrom.System, AuthorName = "Kavanii support", Text = text,
            Channel = MessageChannels.System, CreatedUtc = now,
        };
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await AddSystemMessageAsync(ticket, Cut($"Not answered automatically: {why} {decision.Reason}", 2000), false, ct);
            await AddMessageCoreAsync(ticket, message, [], ct);
            ticket.AutoReview = TicketAutoReviewStates.Assigned;
            ticket.UpdatedUtc = now;
            EnqueueEvent(ticket, TicketEventTypes.Replied, null, message, now);
            EnqueueEmail(ticket, message, now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        signal.Kick();
        await live.ChangedAsync(LiveKinds.Ticket, ticket.Id, TicketLiveEvents.Assigned);
        return decision;
    }

    /// <summary>
    /// Tickets owned by someone on leave (or no longer active) go back through the rules, never to that person; with
    /// nobody available they go to the Unassigned queue. Returns how many moved.
    /// </summary>
    public async Task<int> ReassignFromLeaveAsync(CancellationToken ct, Guid? onlyStaffId = null)
    {
        var now = Now;
        var away = await db.Set<StaffAvailability>().AsNoTracking()
            .Where(a => a.OnLeaveUntilUtc != null && a.OnLeaveUntilUtc > now)
            .Select(a => new { a.StaffId, a.OnLeaveUntilUtc }).ToListAsync(ct);
        var inactive = await db.StaffUsers.AsNoTracking().Where(s => !s.IsActive).Select(s => s.Id).ToListAsync(ct);
        var ids = away.Select(a => a.StaffId).Concat(inactive).Distinct().ToList();
        if (onlyStaffId is { } only) ids = ids.Where(i => i == only).ToList();
        if (ids.Count == 0) return 0;

        var tickets = await db.SupportTickets
            .Where(t => t.AssigneeId != null && ids.Contains(t.AssigneeId.Value) && TicketStatuses.Active.Contains(t.Status))
            .OrderBy(t => t.CreatedUtc).Take(200).ToListAsync(ct);
        var names = await db.StaffUsers.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var moved = 0;
        foreach (var t in tickets)
        {
            var owner = t.AssigneeId!.Value;
            var until = away.FirstOrDefault(a => a.StaffId == owner)?.OnLeaveUntilUtc;
            var why = until is { } u ? $"{names.GetValueOrDefault(owner, "The owner")} is on leave until {u:yyyy-MM-dd}. "
                : $"{names.GetValueOrDefault(owner, "The owner")} is no longer active. ";
            var engine = Assignment;
            var category = t.DeskCategory ?? (await SuggestAsync(t, null, ct)).Category;
            var outcome = await engine.DecideAsync(t, ct, category: category, exclude: owner);
            engine.Record(t, outcome with { Reason = Cut(why + outcome.Reason, 500) }, AssignmentKinds.Leave);
            SetAssignee(t, outcome.StaffId, outcome.Team);
            t.UpdatedUtc = now;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(AuditActorTypes.System, "assignment", "Assignment rules", SupportAuditActions.AutoAssign,
                Target(t), AuditStatus.Success,
                outcome.StaffId is null ? "Owner away: moved to the Unassigned queue." : $"Owner away: reassigned to {outcome.StaffName}.");
            await live.ChangedAsync(LiveKinds.Ticket, t.Id, TicketLiveEvents.Assigned);
            moved++;
        }
        return moved;
    }

    /// <summary>Escalates to a team lead (status Escalated). Kavanii still sees it open.</summary>
    public async Task<AssignmentOutcome> EscalateAsync(SupportTicket ticket, AgentRef agent, string? note, CancellationToken ct)
    {
        var now = Now;
        var engine = Assignment;
        var outcome = await engine.TeamLeadAsync(ticket, ct);
        var kavaniiBefore = TicketStatuses.ForKavanii(ticket.Status);
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await ApplyStatusAsync(ticket, TicketStatuses.Escalated, now, ct);
            engine.Record(ticket, outcome with { Reason = Cut($"Escalated by {agent.Name}. " + outcome.Reason, 500) },
                AssignmentKinds.Escalation);
            if (outcome.StaffId is { } lead) SetAssignee(ticket, lead, outcome.Team);
            ticket.UpdatedUtc = now;
            if (!string.IsNullOrWhiteSpace(note))
                await AddMessageCoreAsync(ticket, new SupportMessage
                {
                    Visibility = MessageVisibility.Internal, From = MessageFrom.Support, StaffId = agent.Id,
                    AuthorName = agent.Name, Text = "Escalated: " + note.Trim(), Channel = MessageChannels.Agent, CreatedUtc = now,
                }, [], ct);
            if (TicketStatuses.ForKavanii(ticket.Status) != kavaniiBefore)
                EnqueueEvent(ticket, TicketEventTypes.Status, null, null, now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        signal.Kick();
        await live.ChangedAsync(LiveKinds.Ticket, ticket.Id, TicketLiveEvents.Escalated);
        return outcome;
    }

    /// <summary>Marks the ticket a duplicate of another (status Duplicate; Kavanii sees it closed).</summary>
    public async Task MarkDuplicateAsync(SupportTicket ticket, SupportTicket original, AgentRef agent, CancellationToken ct)
    {
        var now = Now;
        var kavaniiBefore = TicketStatuses.ForKavanii(ticket.Status);
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            ticket.DuplicateOfId = original.Id;
            var link = await db.Set<TicketLink>().FirstOrDefaultAsync(l => l.TicketId == ticket.Id && l.RelatedTicketId == original.Id, ct);
            if (link is null)
                db.Set<TicketLink>().Add(new TicketLink
                {
                    TicketId = ticket.Id, RelatedTicketId = original.Id, Kind = TicketLinkKinds.Duplicate,
                    CreatedBy = agent.Name, CreatedUtc = now,
                });
            else link.Kind = TicketLinkKinds.Duplicate;
            await ApplyStatusAsync(ticket, TicketStatuses.Duplicate, now, ct);
            ticket.UpdatedUtc = now;
            await AddSystemMessageAsync(ticket, $"Marked as a duplicate of {original.NumberText} by {agent.Name}.", false, ct);
            if (TicketStatuses.ForKavanii(ticket.Status) != kavaniiBefore)
                EnqueueEvent(ticket, TicketEventTypes.Status, null, null, now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        signal.Kick();
        await live.ChangedAsync(LiveKinds.Ticket, ticket.Id);
    }

    /// <summary>The customer confirmed in Kavanii that a solved ticket is fixed: it closes. Returns false when not solved.</summary>
    public async Task<bool> ConfirmByCustomerAsync(SupportTicket ticket, CancellationToken ct)
    {
        if (!TicketStatuses.IsSolved(ticket.Status)) return false;
        var now = Now;
        await ApplyStatusAsync(ticket, TicketStatuses.Closed, now, ct);
        ticket.UpdatedUtc = now;
        await AddSystemMessageAsync(ticket, "The customer confirmed in Kavanii that this is fixed, so the ticket closed.", false, ct);
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, ticket.Id, TicketLiveEvents.Resolved);
        return true;
    }

    /// <summary>
    /// Closes tickets that have sat in Resolved or Customer confirmation for 7 days with no reply from the customer (a
    /// reply would have reopened them). Kavanii is told (solved to closed). Run by the support background loop.
    /// </summary>
    public async Task<int> AutoCloseConfirmedAsync(CancellationToken ct)
    {
        var now = Now;
        var cutoff = now - ConfirmationWindow;
        var due = await db.SupportTickets
            .Where(t => (t.Status == TicketStatuses.Resolved || t.Status == TicketStatuses.CustomerConfirmation ||
                         t.Status == TicketStatuses.Solved) &&
                        (t.ResolvedUtc ?? t.SolvedUtc ?? t.UpdatedUtc) <= cutoff)
            .OrderBy(t => t.ResolvedUtc).Take(200).ToListAsync(ct);
        foreach (var t in due)
        {
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                await ApplyStatusAsync(t, TicketStatuses.Closed, now, ct);
                t.UpdatedUtc = now;
                await AddSystemMessageAsync(t,
                    "Closed automatically: no reply from the customer within 7 days of the ticket being resolved.", false, ct);
                EnqueueEvent(t, TicketEventTypes.Status, null, null, now);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            await audit.WriteAsync(AuditActorTypes.System, "support", "Support desk", SupportAuditActions.AutoClose, Target(t),
                AuditStatus.Success, "Closed after 7 days in Resolved or Customer confirmation with no reply.");
            await live.ChangedAsync(LiveKinds.Ticket, t.Id, TicketLiveEvents.Resolved);
        }
        if (due.Count > 0) signal.Kick();
        return due.Count;
    }

    public const string ChatAutoCloseKey = "Support:ChatAutoCloseMinutes";
    public const int DefaultChatAutoCloseMinutes = 120;

    /// <summary>
    /// Ends open chats (with the assistant, waiting for a person, or taken by one) when nothing has been written in them,
    /// internal notes included, for
    /// <c>Support:ChatAutoCloseMinutes</c> (default 120; 0 turns it off). The ticket stays open, so support can still reply by email.
    /// </summary>
    public async Task<int> AutoCloseIdleChatsAsync(CancellationToken ct)
    {
        var minutes = configuration.GetValue(ChatAutoCloseKey, DefaultChatAutoCloseMinutes);
        if (minutes <= 0) return 0;
        var cutoff = Now.AddMinutes(-minutes);
        var due = await db.SupportChats
            .Where(c => (c.State == ChatStates.Waiting || c.State == ChatStates.Active) && c.UpdatedUtc <= cutoff &&
                        !db.SupportMessages.Any(m => m.TicketId == c.TicketId && m.CreatedUtc > cutoff))
            .OrderBy(c => c.UpdatedUtc).Take(100).ToListAsync(ct);
        var idle = minutes % 60 == 0 ? $"{minutes / 60} hour{(minutes == 60 ? "" : "s")}" : $"{minutes} minutes";
        var closed = 0;
        foreach (var chat in due)
        {
            if (await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == chat.TicketId, ct) is not { } ticket) continue;
            await EndChatAsync(chat, ticket, MessageFrom.System, ct,
                $"This chat closed after {idle} with no new messages. Kavanii support can still reply on this ticket, " +
                "and you're welcome to start a new chat any time.");
            await audit.WriteAsync(AuditActorTypes.System, "support", "Support desk", SupportAuditActions.ChatEnd, Target(ticket),
                AuditStatus.Success, $"Chat ended automatically: {idle} with no new messages" + (chat.AgentName is { } who ? $" (it was with {who})." : "."));
            closed++;
        }
        return closed;
    }

    internal static string Target(SupportTicket t) => $"{t.NumberText} ({t.Id})";

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";

    // ---------- Chats ----------

    public async Task<SupportChat> AcceptChatAsync(SupportChat chat, SupportTicket ticket, AgentRef agent, CancellationToken ct)
    {
        var now = Now;
        chat.State = ChatStates.Active;
        chat.AgentId = agent.Id;
        chat.AgentName = FirstName(agent.Name);
        chat.AcceptedUtc = now;
        chat.UpdatedUtc = now;
        ticket.AssigneeId ??= agent.Id;
        ticket.UpdatedUtc = now;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var joined = await AddSystemMessageAsync(ticket, $"{chat.AgentName} from Kavanii support joined the chat.", true, ct);
            EnqueueEvent(ticket, TicketEventTypes.ChatAccepted, chat, joined, now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        signal.Kick();
        await live.ChangedAsync(LiveKinds.Chat, chat.Id);
        return chat;
    }

    /// <summary>Ends a chat (either side). The ticket stays as it is for support to finish.</summary>
    public async Task<SupportChat> EndChatAsync(SupportChat chat, SupportTicket ticket, string endedBy, CancellationToken ct,
        string? message = null)
    {
        if (chat.State == ChatStates.Ended) return chat;
        var now = Now;
        chat.State = ChatStates.Ended;
        chat.EndedUtc = now;
        chat.EndedBy = endedBy;
        chat.UpdatedUtc = now;
        ticket.UpdatedUtc = now;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var line = await AddSystemMessageAsync(ticket, message ?? (endedBy == MessageFrom.Customer
                ? "The chat was ended. Support can still reply on this ticket."
                : "Kavanii support ended the chat. You can still reply on this ticket."), true, ct);
            EnqueueEvent(ticket, TicketEventTypes.ChatEnded, chat, line, now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        signal.Kick();
        await live.ChangedAsync(LiveKinds.Chat, chat.Id);
        return chat;
    }

    /// <summary>The text without "I'm Kavanii's assistant (automated)." wherever it appears.</summary>
    public static string WithoutIntro(string text)
    {
        var cut = text.Replace(KnowledgeChatAgent.Intro + " ", "", StringComparison.Ordinal)
            .Replace(KnowledgeChatAgent.Intro, "", StringComparison.Ordinal).Trim();
        return cut.Length > 0 ? char.ToUpperInvariant(cut[0]) + cut[1..] : text;
    }

    /// <summary>
    /// A public chat message from the automated assistant (shown to the customer as "Kavanii's assistant (automated)").
    /// Kavanii is told as for any chat message; it never counts as support's first reply.
    /// </summary>
    public async Task<SupportMessage> AddAssistantMessageAsync(SupportTicket ticket, SupportChat chat, string text,
        CancellationToken ct)
    {
        var now = Now;
        // The assistant says it's automated once, in its first message; every bubble is already labelled as automated.
        if (text.Contains(KnowledgeChatAgent.Intro, StringComparison.Ordinal) &&
            await db.SupportMessages.AnyAsync(m => m.TicketId == ticket.Id && m.Channel == MessageChannels.Ai, ct))
            text = WithoutIntro(text);
        var message = new SupportMessage
        {
            Visibility = MessageVisibility.Public, From = MessageFrom.System, AuthorName = ChatAssistant.Name, Text = text,
            Channel = MessageChannels.Ai, CreatedUtc = now,
        };
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await AddMessageCoreAsync(ticket, message, [], ct);
            chat.UpdatedUtc = now;
            ticket.UpdatedUtc = now;
            EnqueueEvent(ticket, TicketEventTypes.ChatMessage, chat, message, now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        signal.Kick();
        await live.ChangedAsync(LiveKinds.Chat, chat.Id);
        return message;
    }

    /// <summary>An agent's chat message with files (PNG, JPG or PDF), sent like any chat message.</summary>
    public async Task<SupportMessage> AddAgentFilesAsync(SupportTicket ticket, SupportChat chat, AgentRef agent, string text,
        IReadOnlyList<CheckedFile> files, CancellationToken ct)
    {
        var now = Now;
        var message = new SupportMessage
        {
            Visibility = MessageVisibility.Public, From = MessageFrom.Support, StaffId = agent.Id, AuthorName = agent.Name,
            Text = text, Channel = MessageChannels.Agent, CreatedUtc = now,
        };
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await AddMessageCoreAsync(ticket, message, files, ct);
            ticket.FirstResponseUtc ??= now;
            ticket.UpdatedUtc = now;
            chat.UpdatedUtc = now;
            EnqueueEvent(ticket, TicketEventTypes.ChatMessage, chat, message, now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        signal.Kick();
        await live.ChangedAsync(LiveKinds.Ticket, ticket.Id);
        return message;
    }

    // ---------- Availability ----------

    public SupportHours Hours => SupportHours.From(configuration);

    public async Task<AvailabilityDto> AvailabilityAsync(CancellationToken ct)
    {
        var now = Now;
        var hours = Hours;
        var online = await OnlineAgentIdsAsync(now, ct);
        var within = hours.IsOpen(now);
        return new AvailabilityDto(within && online.Count > 0, online.Count, within, hours.ToDto(), hours.NextOpenUtc(now));
    }

    public async Task<List<Guid>> OnlineAgentIdsAsync(DateTime now, CancellationToken ct)
    {
        var since = now - OnlineWindow;
        return await (from p in db.SupportAgentPresence.AsNoTracking()
                      join s in db.StaffUsers.AsNoTracking().Where(Perms.Any(Perms.TicketsEdit))
                          on p.StaffUserId equals s.Id
                      where p.Status == AgentStatuses.Available && p.LastSeenUtc >= since && s.IsActive
                      select p.StaffUserId).ToListAsync(ct);
    }

    // ---------- Outbox ----------

    /// <summary>Queues a ticket event for the Kavanii person who raised the ticket. Nothing for tickets not from Kavanii.</summary>
    public void EnqueueEvent(SupportTicket ticket, string type, SupportChat? chat, SupportMessage? message, DateTime now)
    {
        if (ticket.PracticeId is not { } practiceId || ticket.KavaniiUserId is not { } userId) return;
        var eventId = Guid.NewGuid();
        var payload = new TicketEventPayload(eventId, type, userId, ticket.Id, ticket.NumberText, TicketStatuses.ForKavanii(ticket.Status), chat?.Id,
            chat?.AgentName, message is null ? null : ForKavanii(message, []), now);
        db.SupportOutbox.Add(new SupportOutbox
        {
            Kind = OutboxKinds.TicketEvent, EventId = eventId, PracticeId = practiceId, TicketId = ticket.Id,
            PayloadJson = JsonSerializer.Serialize(payload, PayloadJson), NextAttemptUtc = now, CreatedUtc = now,
        });
    }

    /// <summary>
    /// Queues the email of a public reply to the requester, threaded on the last email they sent. With
    /// <paramref name="replyAll"/> the ticket's secondary contacts are copied in.
    /// </summary>
    public void EnqueueEmail(SupportTicket ticket, SupportMessage message, DateTime now, bool replyAll = false)
    {
        if (!SupportText.LooksLikeEmail(ticket.RequesterEmail)) return;
        var options = email.CurrentValue;
        var messageId = $"<kav-{ticket.Number}-{message.Id}-{Guid.NewGuid():N}@{options.MessageIdDomain}>";
        message.EmailMessageId = messageId;
        var lastInbound = db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == ticket.Id && m.Channel == MessageChannels.Email && m.EmailMessageId != null)
            .OrderByDescending(m => m.Id).Select(m => m.EmailMessageId).FirstOrDefault();
        var text = message.Text.TrimEnd() + "\n\n" +
                   (message.From == MessageFrom.Support ? $"{FirstName(message.AuthorName)}, Kavanii support"
                       : message.AuthorName == "Kavanii support" ? "Kavanii support" : $"{message.AuthorName}, Kavanii support") +
                   "\n\n" +
                   $"Ticket {ticket.NumberText}. Reply to this email to add to your ticket, or see it in Kavanii under " +
                   "Support, My support tickets.\nPlease don't include patient names or health details.";
        var cc = replyAll
            ? SupportText.SplitList(ticket.CcEmails).Where(e => e != ticket.RequesterEmail).ToList()
            : [];
        var outbound = new OutboundEmail(ticket.RequesterEmail!, ticket.RequesterName,
            $"[{ticket.NumberText}] {ticket.Subject}", text, messageId, lastInbound, cc.Count > 0 ? cc : null);
        db.SupportOutbox.Add(new SupportOutbox
        {
            Kind = OutboxKinds.Email, PracticeId = ticket.PracticeId, TicketId = ticket.Id,
            PayloadJson = JsonSerializer.Serialize(outbound, PayloadJson), NextAttemptUtc = now, CreatedUtc = now,
        });
    }

    // ---------- Shapes ----------

    public static string FirstName(string? name)
    {
        var n = (name ?? "").Trim();
        var space = n.IndexOf(' ');
        return n.Length == 0 ? "Kavanii support" : space > 0 ? n[..space] : n;
    }

    /// <summary>A message as Kavanii shows it: support staff by first name only.</summary>
    public static MessageDto ForKavanii(SupportMessage m, IEnumerable<SupportAttachment> attachments) =>
        new(m.Id, m.From,
            m.From == MessageFrom.Support ? $"{FirstName(m.AuthorName)} from Kavanii support" : m.AuthorName,
            m.Text, m.CreatedUtc,
            attachments.Where(a => a.MessageId == m.Id)
                .Select(a => new AttachmentDto(a.Id, a.FileName, a.ContentType, a.SizeBytes)).ToList());

    /// <summary>Public messages of the ticket (oldest first) with their attachments' details (not content).</summary>
    public async Task<List<MessageDto>> PublicMessagesAsync(Guid ticketId, long after, CancellationToken ct)
    {
        var messages = await db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == ticketId && m.Visibility == MessageVisibility.Public && m.Id > after)
            .OrderBy(m => m.Id).ToListAsync(ct);
        var ids = messages.Select(m => m.Id).ToList();
        var files = await AttachmentInfoAsync(ticketId, ids, ct);
        return messages.Select(m => ForKavanii(m, files)).ToList();
    }

    /// <summary>Attachment rows without their content.</summary>
    public async Task<List<SupportAttachment>> AttachmentInfoAsync(Guid ticketId, List<long> messageIds, CancellationToken ct) =>
        await db.SupportAttachments.AsNoTracking()
            .Where(a => a.TicketId == ticketId && messageIds.Contains(a.MessageId))
            .Select(a => new SupportAttachment
            {
                Id = a.Id, TicketId = a.TicketId, MessageId = a.MessageId, FileName = a.FileName,
                ContentType = a.ContentType, SizeBytes = a.SizeBytes, CreatedUtc = a.CreatedUtc,
            })
            .ToListAsync(ct);

    /// <summary>The priority Kavanii shows: null until one is set.</summary>
    public static string? KavaniiPriority(SupportTicket t) => t.Priority == TicketPriorities.None ? null : t.Priority;

    /// <summary>When the customer can expect the first reply: the response target, while nobody has replied and the clock runs.</summary>
    public static DateTime? ReplyBy(SupportTicket t) =>
        t.FirstResponseUtc is null && t.SlaPausedUtc is null && TicketStatuses.IsActive(t.Status) ? t.SlaResponseDueUtc : null;

    public static TicketDto Row(SupportTicket t, Guid viewer, Guid? chatId) => new()
    {
        Id = t.Id, Number = t.NumberText, Subject = t.Subject, Status = TicketStatuses.ForKavanii(t.Status), Source = TicketSources.ForKavanii(t.Source),
        Category = t.Category, Impact = t.Impact, Priority = KavaniiPriority(t), ReplyByUtc = ReplyBy(t),
            RaisedBy = new RaisedByDto(t.KavaniiUserId, t.RequesterName),
        Mine = t.KavaniiUserId == viewer, ChatId = chatId, CreatedUtc = t.CreatedUtc, UpdatedUtc = t.UpdatedUtc,
    };

    public async Task<TicketDetailDto> DetailForKavaniiAsync(SupportTicket t, Guid viewer, CancellationToken ct)
    {
        var messages = await PublicMessagesAsync(t.Id, 0, ct);
        var chatId = await db.SupportChats.AsNoTracking().Where(c => c.TicketId == t.Id).Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync(ct);
        return new TicketDetailDto
        {
            Id = t.Id, Number = t.NumberText, Subject = t.Subject, Status = TicketStatuses.ForKavanii(t.Status), Source = TicketSources.ForKavanii(t.Source),
            Category = t.Category, Impact = t.Impact, Priority = KavaniiPriority(t), ReplyByUtc = ReplyBy(t),
            RaisedBy = new RaisedByDto(t.KavaniiUserId, t.RequesterName),
            Mine = t.KavaniiUserId == viewer, ChatId = chatId, CreatedUtc = t.CreatedUtc, UpdatedUtc = t.UpdatedUtc,
            Description = messages.FirstOrDefault(m => m.From == MessageFrom.Customer)?.Text,
            Messages = messages, CanReply = !TicketStatuses.IsClosed(t.Status),
        };
    }

    public async Task<ChatDto> ChatForKavaniiAsync(SupportChat chat, SupportTicket ticket, long after, CancellationToken ct) =>
        new(chat.Id, ticket.Id, ticket.NumberText, chat.State, chat.AgentName, chat.StartedUtc, chat.EndedUtc,
            new RaisedByDto(ticket.KavaniiUserId, ticket.RequesterName), await PublicMessagesAsync(ticket.Id, after, ct));
}

/// <summary>Wakes the outbox sender straight after something is queued, so chat messages reach Kavanii in a moment.</summary>
public sealed class SupportOutboxSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Kick()
    {
        if (_signal.CurrentCount == 0)
        {
            try { _signal.Release(); } catch (SemaphoreFullException) { }
        }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);
}
