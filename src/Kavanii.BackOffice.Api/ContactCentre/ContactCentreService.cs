using System.Xml.Linq;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.ContactCentre;

/// <summary>An account with a business contact on the caller's number. A suggestion only: caller ID is never identity.</summary>
public sealed record CallerMatch(BillingAccount Account, CustomerContact Contact);

/// <summary>
/// The contact centre's rules: inbound routing (queue, out of hours, AI first), call state from Twilio's webhooks,
/// tickets and call-backs from calls, the ticket reference by SMS, AI call summaries, and Customer 360 timeline events.
/// </summary>
public sealed class ContactCentreService(BackOfficeDbContext db, SupportDesk desk, AuditLog audit, TimeProvider clock,
    IOptionsMonitor<TwilioOptions> twilio, IOptionsMonitor<ContactCentreOptions> options, ITwilioGateway gateway,
    IAiClient ai, IConfiguration configuration, ILogger<ContactCentreService> logger)
{
    public const string PhoneLine = "Phone line";
    public const string NotVerifiedNote = "Matched by number, not verified. Caller ID is never proof of identity.";

    public BackOfficeDbContext Db => db;
    public SupportDesk Desk => desk;
    public TwilioOptions Twilio => twilio.CurrentValue;
    public ContactCentreOptions Options => options.CurrentValue;
    public ITwilioGateway Gateway => gateway;
    public IAiClient Ai => ai;
    public DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>When people answer: ContactCentre:Hours, else Support:Hours.</summary>
    public SupportHours Hours =>
        SupportHours.TryParse(Options.Hours, out var h) ? h! : SupportHours.From(configuration);

    public bool IsOpen => Hours.IsOpen(Now);

    /// <summary>The AI phone agent answers first only when switched on and an AI provider is configured.</summary>
    public bool AiFirstActive => Options.AiFirst && ai.IsConfigured;

    public string Url(string pathAndQuery) => (Twilio.PublicBaseUrl ?? "").TrimEnd('/') + pathAndQuery;

    public string CallUrl(string path, Guid callId, string? extra = null) =>
        Url($"{path}?call={callId:N}{(extra is null ? "" : "&" + extra)}");

    // ---------- Calls ----------

    public Task<CallRecord?> FindBySidAsync(string? sid, CancellationToken ct) =>
        string.IsNullOrEmpty(sid)
            ? Task.FromResult<CallRecord?>(null)
            : db.Set<CallRecord>().FirstOrDefaultAsync(c => c.TwilioCallSid == sid || c.AgentCallSid == sid, ct);

    public async Task<CallRecord?> FindAsync(string? callParam, string? sid, CancellationToken ct)
    {
        if (Guid.TryParse(callParam, out var id))
        {
            var byId = await db.Set<CallRecord>().FirstOrDefaultAsync(c => c.Id == id, ct);
            if (byId is not null) return byId;
        }
        return string.IsNullOrEmpty(sid) ? null : await db.Set<CallRecord>().FirstOrDefaultAsync(c => c.TwilioCallSid == sid, ct);
    }

    /// <summary>Accounts with a business contact on this number (exact national digits). At most 20.</summary>
    public async Task<List<CallerMatch>> MatchAsync(string? phone, CancellationToken ct)
    {
        var digits = PhoneNumbers.Normalise(phone);
        if (digits is not { Length: >= CustomerEndpoints.MinLookupDigits }) return [];
        var rows = await db.Set<CustomerContact>().AsNoTracking()
            .Where(c => !c.IsArchived && c.PhoneDigits == digits)
            .Join(db.BillingAccounts.AsNoTracking(), c => c.AccountId, a => a.Id, (c, a) => new { c, a })
            .OrderBy(x => x.a.PracticeName).Take(20).ToListAsync(ct);
        return rows.Select(x => new CallerMatch(x.a, x.c)).ToList();
    }

    /// <summary>The call for this inbound webhook: found by CallSid, or made (ringing) and matched to a customer by number.</summary>
    public async Task<CallRecord> EnsureInboundAsync(string callSid, string from, string to, CancellationToken ct)
    {
        var call = await db.Set<CallRecord>().FirstOrDefaultAsync(c => c.TwilioCallSid == callSid, ct);
        if (call is not null) return call;
        var now = Now;
        var fromE164 = E164.From(from) ?? Cut(from, 40);
        var toE164 = E164.From(to) ?? Cut(to, 40);
        var sales = !string.IsNullOrWhiteSpace(Twilio.SalesNumber) && E164.From(Twilio.SalesNumber) == toE164;
        call = new CallRecord
        {
            TwilioCallSid = Cut(callSid, 64), Direction = CallDirections.Inbound, From = fromE164, To = toE164,
            Queue = sales ? CallQueues.Sales : CallQueues.Support, State = CallStates.Ringing, StartedUtc = now,
            UpdatedUtc = now,
        };
        // Only a single match is linked; several matches are shown on the screen pop for staff to choose.
        var matches = await MatchAsync(fromE164, ct);
        var accounts = matches.Select(m => m.Account.Id).Distinct().ToList();
        if (accounts.Count == 1) call.AccountId = accounts[0];
        db.Set<CallRecord>().Add(call);
        AddEvent(call, "status", "ringing", sales ? "Inbound to the sales line." : "Inbound to the support line.");
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Twilio retried the same webhook at the same moment: use the row the other request saved.
            db.ChangeTracker.Clear();
            return await db.Set<CallRecord>().FirstAsync(c => c.TwilioCallSid == callSid, ct);
        }
        return call;
    }

    public void AddEvent(CallRecord call, string kind, string? status, string? detail)
    {
        db.Set<CallEvent>().Add(new CallEvent
        {
            CallId = call.Id, Kind = kind, Status = status is null ? null : Cut(status, 40),
            Detail = detail is null ? null : Cut(detail, 500), OccurredUtc = Now,
        });
        call.UpdatedUtc = Now;
    }

    /// <summary>"ORG-000184 (account id)" so it shows on the Customer 360 timeline; else the call.</summary>
    public async Task<string> TargetAsync(CallRecord call, CancellationToken ct)
    {
        if (call.AccountId is { } id && await OrgNumberAssigner.EnsureAsync(db, id, ct) is not null)
        {
            var a = await db.BillingAccounts.AsNoTracking().FirstAsync(x => x.Id == id, ct);
            return CustomerEndpoints.Target(a);
        }
        return $"call {call.Id}";
    }

    public async Task AuditSystemAsync(CallRecord call, string action, string detail, CancellationToken ct) =>
        await audit.WriteAsync(AuditActorTypes.System, "contact-centre", PhoneLine, action, await TargetAsync(call, ct),
            AuditStatus.Success, detail);

    public async Task AuditStaffAsync(System.Security.Claims.ClaimsPrincipal user, CallRecord call, string action,
        string detail, CancellationToken ct) =>
        await audit.WriteStaffAsync(user, action, await TargetAsync(call, ct), AuditStatus.Success, detail);

    /// <summary>Marks a call missed (once) and puts it on the timeline.</summary>
    public async Task MarkMissedAsync(CallRecord call, string why, CancellationToken ct)
    {
        if (call.AnsweredUtc is not null || CallStates.IsFinal(call.State)) return;
        call.State = CallStates.Missed;
        call.EndedUtc ??= Now;
        AddEvent(call, "status", "missed", why);
        await db.SaveChangesAsync(ct);
        await AuditSystemAsync(call, CallAuditActions.Missed, $"Missed call from {E164.Display(call.From)}. {why}", ct);
    }

    // ---------- TwiML for inbound calls ----------

    public string RecordingNotice => "Calls may be recorded for quality and training.";

    /// <summary>What a new inbound call hears: the AI agent, the queue, or the out-of-hours menu.</summary>
    public async Task<string> InboundTwimlAsync(CallRecord call, AiPhoneAgent agent, CancellationToken ct)
    {
        if (AiFirstActive && call.Queue == CallQueues.Support)
            return await agent.StartAsync(call, ct);
        var twiml = new Twiml();
        if (Twilio.RecordCalls) twiml.Say(RecordingNotice);
        if (IsOpen)
        {
            twiml.Say(call.Queue == CallQueues.Sales
                ? "Thanks for calling Kavanii. Please hold and someone from our team will be with you shortly."
                : "Thanks for calling Kavanii support. Please hold and someone from our team will be with you shortly.");
            await EnqueueAsync(call, twiml, ct);
        }
        else
        {
            await OutOfHoursAsync(call, twiml, "Kavanii support is closed right now.", ct);
        }
        return twiml.ToString();
    }

    /// <summary>Adds &lt;Enqueue&gt; for the call's queue and marks it queued (agents take it in the browser).</summary>
    public async Task EnqueueAsync(CallRecord call, Twiml twiml, CancellationToken ct)
    {
        call.State = CallStates.Queued;
        call.Handler = CallHandlers.Person;
        AddEvent(call, "queue", "queued", $"Waiting in the {call.Queue} queue.");
        await db.SaveChangesAsync(ct);
        twiml.Enqueue(call.Queue, CallUrl("/webhooks/twilio/queue/done", call.Id), CallUrl("/webhooks/twilio/queue/wait", call.Id));
    }

    /// <summary>Press 1 for a call-back, or stay on the line to leave a voicemail.</summary>
    public async Task OutOfHoursAsync(CallRecord call, Twiml twiml, string opening, CancellationToken ct)
    {
        AddEvent(call, "status", call.State, "Offered a call-back or voicemail.");
        await db.SaveChangesAsync(ct);
        var gather = new XElement("Gather", new XAttribute("input", "dtmf"), new XAttribute("numDigits", 1),
            new XAttribute("timeout", 6), new XAttribute("method", "POST"),
            new XAttribute("action", CallUrl("/webhooks/twilio/voice/menu", call.Id)),
            Twiml.SayElement($"{opening} Our hours are {Hours.ToDto().Text}. Press 1 and we'll call you back on this " +
                             "number. Or stay on the line to leave a message after the tone."));
        twiml.Add(gather);
        VoicemailTwiml(call, twiml);
    }

    public void VoicemailTwiml(CallRecord call, Twiml twiml)
    {
        twiml.Say("Please leave your name, your practice and a short message after the tone. Please don't include " +
                  "any patient details.");
        var record = new XElement("Record", new XAttribute("maxLength", 180), new XAttribute("playBeep", "true"),
            new XAttribute("method", "POST"), new XAttribute("action", CallUrl("/webhooks/twilio/voice/voicemail", call.Id)),
            new XAttribute("recordingStatusCallback", CallUrl("/webhooks/twilio/recording", call.Id)),
            new XAttribute("recordingStatusCallbackMethod", "POST"));
        if (Twilio.Transcribe)
        {
            record.Add(new XAttribute("transcribe", "true"));
            record.Add(new XAttribute("transcribeCallback", CallUrl("/webhooks/twilio/transcription", call.Id)));
        }
        twiml.Add(record);
    }

    /// <summary>Where the AI agent or out-of-hours flow sends a caller who wants a person.</summary>
    public async Task<string> ToPersonTwimlAsync(CallRecord call, string say, CancellationToken ct)
    {
        var twiml = new Twiml().Say(say);
        if (IsOpen) await EnqueueAsync(call, twiml, ct);
        else await OutOfHoursAsync(call, twiml, "Our team isn't available right now.", ct);
        return twiml.ToString();
    }

    // ---------- Tickets, call-backs, SMS ----------

    /// <summary>
    /// A ticket for this call (source phone), run through the assignment rules. The matched customer is linked only when
    /// there is exactly one (or staff chose it). The first message is an internal note: staff wrote it, not the customer.
    /// </summary>
    public async Task<SupportTicket> CreateTicketAsync(CallRecord call, Guid? accountId, string subject, string text,
        string? module, AgentRef? agent, CancellationToken ct)
    {
        BillingAccount? account = null;
        if ((accountId ?? call.AccountId) is { } aid)
            account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == aid, ct);
        var phone = call.Direction == CallDirections.Inbound ? call.From : call.To;
        var contact = account is null
            ? null
            : (await MatchAsync(phone, ct)).FirstOrDefault(m => m.Account.Id == account.Id)?.Contact;

        var now = Now;
        var ticket = new SupportTicket
        {
            Subject = Cut(subject.Trim().Length == 0 ? $"Phone call from {E164.Display(phone)}" : subject.Trim(), 200),
            Source = TicketSources.Phone,
            PracticeId = account?.PracticeId,
            PracticeName = account?.PracticeName,
            RequesterName = contact?.Name,
            RequesterEmail = contact?.Email,
            Phone = E164.Display(phone),
            Module = module is null ? null : Cut(module, 100),
            ProductName = module is null ? null : Cut(module, 100),
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        var first = new SupportMessage
        {
            Visibility = MessageVisibility.Internal,
            From = agent is null ? MessageFrom.System : MessageFrom.Support,
            StaffId = agent?.Id,
            AuthorName = agent?.Name ?? PhoneLine,
            Text = PatientDataMask.Mask(text, out _),
            Channel = agent is null ? MessageChannels.System : MessageChannels.Agent,
            CreatedUtc = now,
        };
        await desk.CreateAsync(ticket, first, [], ct);
        if (account is not null) call.AccountId = account.Id;
        call.TicketId = ticket.Id;
        AddEvent(call, "ticket", null, $"Ticket {ticket.NumberText} made.");
        await db.SaveChangesAsync(ct);
        if (!string.IsNullOrWhiteSpace(call.AiSummary))
            await desk.AddSystemMessageAsync(ticket, "AI call summary (check before relying on it):\n" + call.AiSummary, false, ct);
        return ticket;
    }

    /// <summary>A "call me back" from the phone line: a ticket (if the call has none) and a call-back task.</summary>
    public async Task<(SupportTicket Ticket, CallbackRequest Callback)> CreateCallbackAsync(CallRecord call, string note,
        CancellationToken ct)
    {
        SupportTicket? ticket = call.TicketId is { } tid ? await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == tid, ct) : null;
        ticket ??= await CreateTicketAsync(call, null, $"Call-back request from {E164.Display(call.From)}",
            note + " " + NotVerifiedNote, null, null, ct);
        var name = ticket.RequesterName ?? "Caller";
        var callback = new CallbackRequest
        {
            TicketId = ticket.Id, PracticeId = ticket.PracticeId, Name = Cut(name, 200),
            Phone = Cut(E164.Display(call.From), 40), PreferredTime = "Next business hours",
            Note = Cut(PatientDataMask.Mask(note, out _), 1000), RequestedById = Guid.Empty, RequestedBy = PhoneLine,
            AssigneeId = ticket.AssigneeId, CreatedUtc = Now,
        };
        db.Set<CallbackRequest>().Add(callback);
        AddEvent(call, "callback", null, "Call-back requested.");
        await db.SaveChangesAsync(ct);
        await desk.AddSystemMessageAsync(ticket, "Call-back requested by phone.", false, ct);
        await audit.WriteAsync(AuditActorTypes.System, "contact-centre", PhoneLine, SupportAuditActions.Callback,
            SupportDesk.Target(ticket), AuditStatus.Success, "Call-back task created from a phone call.");
        return (ticket, callback);
    }

    /// <summary>
    /// Texts the ticket reference to the caller, only when Twilio is connected and the number is a mobile. The SMS row is
    /// queued first, then sent; a failure is kept on the row.
    /// </summary>
    public async Task<CallSms?> SendTicketSmsAsync(CallRecord call, SupportTicket ticket, CancellationToken ct)
    {
        if (!Twilio.IsConfigured) return null;
        var to = call.Direction == CallDirections.Inbound ? call.From : call.To;
        if (!IsMobile(to)) return null;
        var sms = new CallSms
        {
            CallId = call.Id, TicketId = ticket.Id, To = to, CreatedUtc = Now,
            Body = $"Kavanii support: your ticket reference is {ticket.NumberText}. Quote it if you call or email us. " +
                   "Please don't reply with patient details.",
        };
        db.Set<CallSms>().Add(sms);
        await db.SaveChangesAsync(ct);
        try
        {
            sms.MessageSid = Cut(await gateway.SendSmsAsync(sms.To, sms.Body, ct), 64);
            sms.State = "sent";
            sms.SentUtc = Now;
        }
        catch (TwilioException e)
        {
            sms.State = "failed";
            sms.Error = Cut(e.Message, 300);
        }
        AddEvent(call, "sms", sms.State, $"Ticket reference SMS {sms.State}.");
        await db.SaveChangesAsync(ct);
        return sms;
    }

    public static bool IsMobile(string? e164) => e164 is { Length: 12 } && e164.StartsWith("+614", StringComparison.Ordinal);

    // ---------- Recording, transcript, AI summary ----------

    public async Task SaveTranscriptAsync(CallRecord call, string transcript, CancellationToken ct)
    {
        if (!Twilio.Transcribe || string.IsNullOrWhiteSpace(transcript)) return;
        call.TranscriptText = Cut(PatientDataMask.Mask(transcript.Trim(), out _), 20000);
        AddEvent(call, "transcript", "completed", "Transcript received.");
        await db.SaveChangesAsync(ct);
        await SummariseAsync(call, ct);
    }

    /// <summary>
    /// AI call summary from the transcript (Purpose "call-summary", customer sensitive: Australian-hosted provider only).
    /// Saved on the call and as an internal note on its ticket. Without AI or a transcript, nothing happens.
    /// </summary>
    public async Task SummariseAsync(CallRecord call, CancellationToken ct)
    {
        if (!ai.IsConfigured || string.IsNullOrWhiteSpace(call.TranscriptText)) return;
        var result = await ai.CompleteAsync(new AiRequest("call-summary",
            "You summarise phone calls to Kavanii's support and sales team for staff. Write 2 to 5 short bullet points in " +
            "plain Australian English: what the caller needed, what was agreed, and any follow-up. Leave out any patient " +
            "names or health details if they appear. Don't add anything that isn't in the transcript.",
            [new AiMessage("user", "Transcript:\n" + call.TranscriptText)], MaxTokens: 600, CustomerSensitive: true), ct);
        if (!result.Ok || string.IsNullOrWhiteSpace(result.Text))
        {
            logger.LogInformation("No AI summary for call {CallId}: {Error}", call.Id, result.Error);
            return;
        }
        call.AiSummary = Cut(result.Text.Trim(), 4000);
        AddEvent(call, "ai", "summary", "AI summary saved.");
        await db.SaveChangesAsync(ct);
        if (call.TicketId is { } tid && await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == tid, ct) is { } ticket)
            await desk.AddSystemMessageAsync(ticket, "AI call summary (check before relying on it):\n" + call.AiSummary, false, ct);
    }

    public static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}
