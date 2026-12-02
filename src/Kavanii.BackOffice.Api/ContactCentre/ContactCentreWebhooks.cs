using System.Xml.Linq;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Infrastructure;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.ContactCentre;

/// <summary>
/// Twilio's webhooks under <c>/webhooks/twilio</c>. Anonymous (Twilio can't sign in), outside <c>/api</c> so the staff
/// anti-forgery header doesn't apply, and each one checks X-Twilio-Signature against <c>Twilio:PublicBaseUrl</c> plus the
/// path and query: unsigned or wrongly signed requests get 403. With Twilio not configured they answer 503.
///
/// Twilio console set-up: the support (and sales) number's Voice URL is <c>/webhooks/twilio/voice</c> and its status
/// callback <c>/webhooks/twilio/status</c>; the TwiML App's Voice URL is <c>/webhooks/twilio/client</c> and its status
/// callback <c>/webhooks/twilio/status</c>. All POST.
/// </summary>
public static class ContactCentreWebhooks
{
    public const string Prefix = "/webhooks/twilio";

    public static void MapContactCentreWebhooks(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup(Prefix).WithTags("Contact centre: Twilio webhooks").AllowAnonymous()
            .WithMetadata(new RequestSizeLimitMetadata(64 * 1024))
            .AddEndpointFilter(SignedByTwilio);
        g.MapPost("/voice", Voice);
        g.MapPost("/voice/menu", Menu);
        g.MapPost("/voice/voicemail", Voicemail);
        g.MapPost("/queue/wait", QueueWait);
        g.MapPost("/queue/done", QueueDone);
        g.MapPost("/queue/answered", QueueAnswered);
        g.MapPost("/hold-wait", HoldWait);
        g.MapPost("/transfer/done", TransferDone);
        g.MapPost("/client", Client);
        g.MapPost("/dial/done", DialDone);
        g.MapPost("/status", Status);
        g.MapPost("/recording", Recording);
        g.MapPost("/transcription", Transcription);
        g.MapPost("/ai/start", AiStart);
        g.MapPost("/ai/turn", AiTurn);
        g.MapPost("/ai/handover", AiHandover);
        g.MapPost("/ai/outbound", AiOutbound);
        g.MapPost("/ai/outbound/choice", AiOutboundChoice);
    }

    private sealed class RequestSizeLimitMetadata(long max) : IRequestSizeLimitMetadata
    {
        public long? MaxRequestBodySize => max;
    }

    // ---------- Signature ----------

    private static async ValueTask<object?> SignedByTwilio(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var options = http.RequestServices.GetRequiredService<IOptionsMonitor<TwilioOptions>>().CurrentValue;
        if (!options.IsConfigured)
            return Results.Problem(title: "Twilio isn't connected on this server.", statusCode: StatusCodes.Status503ServiceUnavailable);
        if (!http.Request.HasFormContentType)
            return Results.Problem(title: "Expected a form post from Twilio.", statusCode: StatusCodes.Status400BadRequest);

        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        var url = options.PublicBaseUrl!.TrimEnd('/') + http.Request.Path + http.Request.QueryString;
        var pairs = form.SelectMany(kv => kv.Value.Select(v => new KeyValuePair<string, string>(kv.Key, v ?? "")));
        var signature = http.Request.Headers[TwilioSignature.Header].ToString();
        if (!TwilioSignature.IsValid(options.AuthToken, url, pairs, signature))
        {
            var ip = http.Connection.RemoteIpAddress?.ToString();
            var gate = http.RequestServices.GetRequiredService<RepeatedFailureGate>();
            if (gate.ShouldAudit("twilio-webhook", ip))
                await http.RequestServices.GetRequiredService<AuditLog>().WriteAsync(AuditActorTypes.Service, "twilio",
                    "Twilio webhook", CallAuditActions.Webhook, http.Request.Path, AuditStatus.Failure,
                    string.IsNullOrEmpty(signature) ? "Missing X-Twilio-Signature." : "Invalid X-Twilio-Signature.");
            else gate.Warn("twilio-webhook", ip, "a Twilio webhook with a missing or wrong signature");
            return Results.Problem(title: "The Twilio signature isn't valid.", statusCode: StatusCodes.Status403Forbidden);
        }
        return await next(context);
    }

    private static string F(IFormCollection form, string key) => form[key].ToString();

    private static IResult Xml(string twiml) => Results.Content(twiml, "application/xml");

    private static IResult Xml(Twiml twiml) => twiml.ToResult();

    private static IResult Empty() => Xml(new Twiml());

    // ---------- Inbound ----------

    private static async Task<IResult> Voice(HttpRequest request, ContactCentreService cc, AiPhoneAgent agent,
        CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var sid = F(form, "CallSid");
        if (sid.Length == 0) return Results.Problem(title: "CallSid is missing.", statusCode: 400);
        var call = await cc.EnsureInboundAsync(sid, F(form, "From"), F(form, "To"), ct);
        return Xml(await cc.InboundTwimlAsync(call, agent, ct));
    }

    private static async Task<IResult> Menu(HttpRequest request, string? call, ContactCentreService cc, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null) return Xml(new Twiml().Say("Sorry, something went wrong. Please call again.").Hangup());
        if (F(form, "Digits") == "1")
        {
            var (ticket, _) = await cc.CreateCallbackAsync(c, "Caller pressed 1 for a call-back.", ct);
            c.State = CallStates.Missed;
            c.EndedUtc ??= cc.Now;
            await cc.Db.SaveChangesAsync(ct);
            await cc.AuditSystemAsync(c, CallAuditActions.Missed, $"Call-back requested by phone from {E164.Display(c.From)}.", ct);
            return Xml(new Twiml().Say($"Thanks. We'll call you back on this number. Your ticket reference is " +
                                       $"{AiPhoneAgent.Spoken(ticket.NumberText)}. Goodbye.").Hangup());
        }
        var twiml = new Twiml();
        cc.VoicemailTwiml(c, twiml);
        return Xml(twiml);
    }

    /// <summary>The voicemail was recorded: the call is a voicemail (SID and address kept, never the audio).</summary>
    private static async Task<IResult> Voicemail(HttpRequest request, string? call, ContactCentreService cc, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null) return Xml(new Twiml().Hangup());
        if (F(form, "RecordingSid") is { Length: > 0 } rs)
        {
            c.RecordingSid = ContactCentreService.Cut(rs, 64);
            c.RecordingUrl = ContactCentreService.Cut(F(form, "RecordingUrl"), 500);
        }
        var wasFinal = CallStates.IsFinal(c.State);
        c.State = CallStates.Voicemail;
        c.EndedUtc ??= cc.Now;
        cc.AddEvent(c, "recording", "voicemail", "Voicemail left.");
        await cc.Db.SaveChangesAsync(ct);
        if (!wasFinal)
            await cc.AuditSystemAsync(c, CallAuditActions.Missed, $"Voicemail from {E164.Display(c.From)}.", ct);
        return Xml(new Twiml().Say("Thanks, we've got your message. Goodbye.").Hangup());
    }

    private static async Task<IResult> QueueWait(HttpRequest request, string? call, ContactCentreService cc, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var waited = int.TryParse(F(form, "QueueTime"), out var s) ? s : 0;
        if (waited >= Math.Max(30, cc.Options.QueueMaxWaitSeconds)) return Xml(new Twiml().Leave());
        var position = int.TryParse(F(form, "QueuePosition"), out var p) ? p : 0;
        var twiml = new Twiml();
        twiml.Say(position > 1
            ? $"You're number {position} in the queue. Thanks for waiting; we'll be with you as soon as we can."
            : "You're next. Thanks for waiting; we'll be with you as soon as we can.");
        return Xml(twiml.Pause(20));
    }

    /// <summary>The caller left the queue: bridged (the call happened), hung up (missed) or left after the wait.</summary>
    private static async Task<IResult> QueueDone(HttpRequest request, string? call, ContactCentreService cc, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null) return Xml(new Twiml().Hangup());
        var result = F(form, "QueueResult");
        cc.AddEvent(c, "queue", result, null);
        await cc.Db.SaveChangesAsync(ct);
        switch (result)
        {
            case "bridged":
            case "bridging-in-process":
                return Xml(new Twiml().Hangup());
            case "leave":
                var twiml = new Twiml();
                await cc.OutOfHoursAsync(c, twiml, "Sorry, everyone is still busy.", ct);
                return Xml(twiml);
            case "redirected":
                return Empty();
            default:
                if (!c.OnHold) await cc.MarkMissedAsync(c, result == "hangup" ? "The caller hung up while waiting." : $"Queue: {result}.", ct);
                return Xml(new Twiml().Hangup());
        }
    }

    /// <summary>A staff member took the call from the queue (the &lt;Queue url&gt; runs just before they're connected).</summary>
    private static async Task<IResult> QueueAnswered(HttpRequest request, string? staff, ContactCentreService cc,
        CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindBySidAsync(F(form, "CallSid"), ct);
        if (c is null) return Empty();
        var agentSid = F(form, "DequeingCallSid");
        if (agentSid.Length == 0) agentSid = F(form, "DequeueingCallSid");
        if (agentSid.Length > 0) c.AgentCallSid = ContactCentreService.Cut(agentSid, 64);
        var resumed = c.OnHold;
        c.OnHold = false;
        if (Guid.TryParse(staff, out var staffId) &&
            await cc.Db.StaffUsers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == staffId, ct) is { } person)
        {
            c.StaffId = person.Id;
            c.StaffName = person.Name;
        }
        c.State = CallStates.InProgress;
        c.Handler = CallHandlers.Person;
        var first = c.AnsweredUtc is null;
        c.AnsweredUtc ??= cc.Now;
        cc.AddEvent(c, resumed ? "hold" : "status", resumed ? "off" : "answered", $"Taken by {c.StaffName ?? "staff"}.");
        await cc.Db.SaveChangesAsync(ct);
        if (first)
            await cc.AuditSystemAsync(c, CallAuditActions.Answered,
                $"Call from {E164.Display(c.From)} answered by {c.StaffName ?? "staff"}.", ct);
        return Empty();
    }

    private static IResult HoldWait() =>
        Xml(new Twiml().Say("You're on hold. Please stay on the line.").Pause(30));

    /// <summary>After a transfer to a person: if they didn't pick up, back to the queue.</summary>
    private static async Task<IResult> TransferDone(HttpRequest request, string? call, ContactCentreService cc,
        CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null) return Xml(new Twiml().Hangup());
        var status = F(form, "DialCallStatus");
        cc.AddEvent(c, "transfer", status, null);
        await cc.Db.SaveChangesAsync(ct);
        if (status is "completed" or "answered") return Xml(new Twiml().Hangup());
        var twiml = new Twiml().Say("They're not available. I'll put you back in the queue.");
        await cc.EnqueueAsync(c, twiml, ct);
        return Xml(twiml);
    }

    // ---------- The browser softphone (TwiML App) ----------

    private static readonly StaffRole[] CallRoles =
        [StaffRole.Support, StaffRole.Sales, StaffRole.Admin, StaffRole.PlatformOwner];

    /// <summary>
    /// A call from a staff member's browser. "queue:support", "queue:sales" or "queue:hold_..." takes the next caller from
    /// that queue; a phone number (with CallRecordId from POST /api/calls/dial) dials out from the sales number.
    /// </summary>
    private static async Task<IResult> Client(HttpRequest request, ContactCentreService cc, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var staffId = TwilioAccessToken.StaffOf(F(form, "From"));
        var staff = staffId is { } sid
            ? await cc.Db.StaffUsers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sid && s.IsActive && CallRoles.Contains(s.Role), ct)
            : null;
        if (staff is null) return Xml(new Twiml().Say("This account can't make calls.").Hangup());

        var to = F(form, "To").Trim();
        var dial = new XElement("Dial", new XAttribute("timeout", 30));
        if (cc.Twilio.RecordCalls)
        {
            dial.Add(new XAttribute("record", "record-from-answer-dual"));
            dial.Add(new XAttribute("recordingStatusCallback", cc.Url(ContactCentreWebhooks.Prefix + "/recording")));
            dial.Add(new XAttribute("recordingStatusCallbackMethod", "POST"));
        }

        if (to.StartsWith("queue:", StringComparison.Ordinal))
        {
            var queue = to[6..];
            var holdOk = queue.StartsWith("hold_", StringComparison.Ordinal) && Guid.TryParseExact(queue[5..], "N", out var held) &&
                         await cc.Db.Set<CallRecord>().AnyAsync(c => c.Id == held && c.OnHold, ct);
            if (!CallQueues.IsValid(queue) && !holdOk) return Xml(new Twiml().Say("That queue isn't available.").Hangup());
            dial.Add(new XElement("Queue", new XAttribute("method", "POST"),
                new XAttribute("url", cc.Url($"{Prefix}/queue/answered?staff={staff.Id:N}")), queue));
            return Xml(new Twiml().Add(dial));
        }

        var e164 = E164.From(to);
        var record = Guid.TryParse(F(form, "CallRecordId"), out var recordId)
            ? await cc.Db.Set<CallRecord>().FirstOrDefaultAsync(c => c.Id == recordId && c.StaffId == staff.Id &&
                c.Direction == CallDirections.Outbound && c.TwilioCallSid == null, ct)
            : null;
        if (e164 is null || record is null || record.To != e164)
            return Xml(new Twiml().Say("Start the call from the Back Office so it can be recorded against the customer.").Hangup());

        record.TwilioCallSid = ContactCentreService.Cut(F(form, "CallSid"), 64);
        record.AgentCallSid = record.TwilioCallSid;
        cc.AddEvent(record, "dial", "dialling", null);
        await cc.Db.SaveChangesAsync(ct);
        dial.Add(new XAttribute("callerId", record.From));
        dial.Add(new XAttribute("action", cc.CallUrl($"{Prefix}/dial/done", record.Id)));
        dial.Add(new XAttribute("method", "POST"));
        dial.Add(new XElement("Number", e164));
        return Xml(new Twiml().Add(dial));
    }

    /// <summary>The outbound call ended (or wasn't answered).</summary>
    private static async Task<IResult> DialDone(HttpRequest request, string? call, ContactCentreService cc, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null) return Xml(new Twiml().Hangup());
        var status = F(form, "DialCallStatus");
        var seconds = int.TryParse(F(form, "DialCallDuration"), out var d) ? d : 0;
        cc.AddEvent(c, "dial", status, null);
        if (status is "completed" or "answered" && seconds > 0)
        {
            c.State = CallStates.Completed;
            c.AnsweredUtc ??= cc.Now.AddSeconds(-seconds);
            c.DurationSeconds = seconds;
        }
        else
        {
            c.State = status == "failed" ? CallStates.Failed : CallStates.Completed;
            c.Outcome ??= CallOutcomes.NoAnswer;
        }
        c.EndedUtc ??= cc.Now;
        await cc.Db.SaveChangesAsync(ct);
        return Xml(new Twiml().Hangup());
    }

    // ---------- Status, recordings, transcripts ----------

    private static async Task<IResult> Status(HttpRequest request, ContactCentreService cc, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindBySidAsync(F(form, "CallSid"), ct);
        if (c is null) return Results.NoContent();
        var status = F(form, "CallStatus");
        cc.AddEvent(c, "status", status, null);
        if (status is "completed" or "busy" or "no-answer" or "canceled" or "failed")
        {
            c.EndedUtc ??= cc.Now;
            if (int.TryParse(F(form, "CallDuration"), out var seconds) && c.TwilioCallSid == F(form, "CallSid"))
                c.DurationSeconds ??= c.AnsweredUtc is { } answered ? (int)Math.Max(0, (cc.Now - answered).TotalSeconds) : seconds;
            await cc.Db.SaveChangesAsync(ct);
            if (c.Direction == CallDirections.Inbound && c.TwilioCallSid == F(form, "CallSid"))
            {
                if (c.State == CallStates.InProgress)
                {
                    c.State = CallStates.Completed;
                    c.OnHold = false;
                    await cc.Db.SaveChangesAsync(ct);
                }
                else if (c.State is CallStates.Ringing or CallStates.Queued)
                    await cc.MarkMissedAsync(c, "The caller hung up before anyone answered.", ct);
            }
            else if (c.Direction == CallDirections.Outbound && !CallStates.IsFinal(c.State))
            {
                c.State = status == "failed" ? CallStates.Failed : CallStates.Completed;
                if (status is "busy" or "no-answer" or "canceled") c.Outcome ??= CallOutcomes.NoAnswer;
                await cc.Db.SaveChangesAsync(ct);
            }
        }
        else
        {
            await cc.Db.SaveChangesAsync(ct);
        }
        return Results.NoContent();
    }

    /// <summary>A recording finished. Only its SID and Twilio address are kept (Twilio holds the audio).</summary>
    private static async Task<IResult> Recording(HttpRequest request, string? call, ContactCentreService cc, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct) ?? await cc.FindBySidAsync(F(form, "CallSid"), ct);
        if (c is null || F(form, "RecordingStatus") is not ("completed" or "")) return Results.NoContent();
        c.RecordingSid = ContactCentreService.Cut(F(form, "RecordingSid"), 64);
        c.RecordingUrl = ContactCentreService.Cut(F(form, "RecordingUrl"), 500);
        cc.AddEvent(c, "recording", "completed", "Recording saved in Twilio.");
        await cc.Db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>A transcript (only kept when Twilio:Transcribe is on); then the AI summary when AI is configured.</summary>
    private static async Task<IResult> Transcription(HttpRequest request, string? call, ContactCentreService cc,
        CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null || F(form, "TranscriptionStatus") is "failed") return Results.NoContent();
        await cc.SaveTranscriptAsync(c, F(form, "TranscriptionText"), ct);
        return Results.NoContent();
    }

    // ---------- AI phone agent ----------

    private static async Task<IResult> AiStart(HttpRequest request, string? call, ContactCentreService cc, AiPhoneAgent agent,
        CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null) return Xml(new Twiml().Hangup());
        if (!cc.Ai.IsConfigured) return Xml(await cc.ToPersonTwimlAsync(c, "Please hold for our team.", ct));
        return Xml(await agent.StartAsync(c, ct));
    }

    private static async Task<IResult> AiTurn(HttpRequest request, string? call, int? turn, ContactCentreService cc,
        AiPhoneAgent agent, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null) return Xml(new Twiml().Hangup());
        if (!cc.Ai.IsConfigured) return Xml(await agent.HandOverAsync(c, "AI isn't connected.", null, ct));
        return Xml(await agent.TurnAsync(c, Math.Max(1, turn ?? 1), F(form, "SpeechResult"), ct));
    }

    private static async Task<IResult> AiHandover(HttpRequest request, string? call, string? reason, ContactCentreService cc,
        AiPhoneAgent agent, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null) return Xml(new Twiml().Hangup());
        return Xml(await agent.HandOverAsync(c, reason == "no-speech" ? "Nothing was heard." : "Handed over.", null, ct));
    }

    /// <summary>Outbound AI call script: says it's an AI first, offers a person or to stop calls.</summary>
    private static async Task<IResult> AiOutbound(HttpRequest request, string? call, ContactCentreService cc,
        CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null || !cc.Options.AiOutboundEnabled) return Xml(new Twiml().Hangup());
        c.State = CallStates.InProgress;
        c.AnsweredUtc ??= cc.Now;
        cc.AddEvent(c, "ai", "outbound-answered", null);
        await cc.Db.SaveChangesAsync(ct);
        var gather = new XElement("Gather", new XAttribute("input", "dtmf"), new XAttribute("numDigits", 1),
            new XAttribute("timeout", 8), new XAttribute("method", "POST"),
            new XAttribute("action", cc.CallUrl($"{Prefix}/ai/outbound/choice", c.Id)),
            Twiml.SayElement(OutboundAiGate.OpeningLine + " Press 1 to talk to someone from our team now. Press 2 if " +
                             "you'd rather we didn't call you again."));
        return Xml(new Twiml().Add(gather).Say("Thanks for your time. Goodbye.").Hangup());
    }

    private static async Task<IResult> AiOutboundChoice(HttpRequest request, string? call, ContactCentreService cc,
        CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null) return Xml(new Twiml().Hangup());
        var digit = F(form, "Digits");
        if (digit == "2")
        {
            var digits = Customers.PhoneNumbers.Normalise(c.To) ?? "";
            if (digits.Length > 0)
            {
                var row = await cc.Db.Set<CallConsent>().FirstOrDefaultAsync(x => x.PhoneDigits == digits, ct);
                if (row is null)
                {
                    row = new CallConsent { PhoneDigits = digits };
                    cc.Db.Set<CallConsent>().Add(row);
                }
                row.DoNotCall = true;
                row.Consent = false;
                row.ConsentUtc = null;
                row.UpdatedBy = "Outbound AI call (caller pressed 2)";
                row.UpdatedUtc = cc.Now;
            }
            c.Outcome = CallOutcomes.WrongNumber;
            cc.AddEvent(c, "ai", "do-not-call", "The person asked not to be called again.");
            await cc.Db.SaveChangesAsync(ct);
            return Xml(new Twiml().Say("Understood. We won't call you again. Goodbye.").Hangup());
        }
        if (digit == "1")
        {
            c.Handler = CallHandlers.Person;
            return Xml(await cc.ToPersonTwimlAsync(c, "Putting you through now.", ct));
        }
        return Xml(new Twiml().Say("Thanks for your time. Goodbye.").Hangup());
    }
}
