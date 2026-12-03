using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.ContactCentre;

public static class SalesCallSteps
{
    public const string Permission = "permission";
    public const string Q1 = "q1";
    public const string Q2 = "q2";
    public const string Q3 = "q3";
    public const string Demo = "demo";
    public const string End = "end";
}

/// <summary>
/// The conversational AI sales agent, as Twilio webhooks under <c>/webhooks/twilio/sales</c> (signed like the others).
/// It says it's an AI calling for Kavanii and why, and asks permission to go on; "stop calling" (or 2) records Do Not
/// Call on the lead straight away; "a person" (or 0) hands over to the sales queue; otherwise it asks three qualifying
/// questions and offers a demo, booking it into the lead. It never discusses patients or changes accounts or billing.
/// Its words come from <see cref="SalesCallScript"/> (signed off by an admin); AI is used only to read the demo time
/// from what the person said, through the Australian-hosted route.
/// </summary>
public static partial class SalesCallAgent
{
    public const int MaxTurns = 12;
    private const string Path = ContactCentreWebhooks.Prefix + "/sales";

    /// <summary>Mapped inside the Twilio webhook group, so the signature check applies.</summary>
    public static void MapSalesCallWebhooks(this RouteGroupBuilder twilio)
    {
        twilio.MapPost("/sales/start", Start);
        twilio.MapPost("/sales/turn", Turn);
    }

    private static IResult Xml(Twiml twiml) => twiml.ToResult();

    private static string F(IFormCollection form, string key) => form[key].ToString();

    private static XElement Gather(ContactCentreService cc, CallRecord call, int turn, string say) =>
        new("Gather", new XAttribute("input", "speech dtmf"), new XAttribute("numDigits", 1),
            new XAttribute("language", Twiml.Language), new XAttribute("speechTimeout", "auto"), new XAttribute("timeout", 7),
            new XAttribute("method", "POST"), new XAttribute("action", cc.CallUrl($"{Path}/turn", call.Id, $"turn={turn}")),
            Twiml.SayElement(say));

    private static Twiml Ask(ContactCentreService cc, CallRecord call, int turn, string say, Twiml? into = null) =>
        (into ?? new Twiml()).Add(Gather(cc, call, turn, say))
            .Say("Sorry, I didn't hear anything. Thanks for your time. Goodbye.").Hangup();

    private static async Task<SalesCallTarget?> TargetAsync(ContactCentreService cc, CallRecord call, CancellationToken ct) =>
        await cc.Db.Set<SalesCallTarget>().FirstOrDefaultAsync(t => t.LastCallId == call.Id, ct);

    /// <summary>Why this call must not go on (sign-off revoked, emergency stop, switch off), or null.</summary>
    private static async Task<string?> StopReasonAsync(ContactCentreService cc, CancellationToken ct)
    {
        if (!cc.Options.AiOutboundEnabled) return "Outbound AI calling is switched off.";
        var (_, locked) = await SalesCallRules.SignOffAsync(cc.Db, ct);
        if (locked is not null) return locked;
        return await Automation.StoppedAsync(cc.Db, AutomationStops.Outbound, ct);
    }

    private static async Task<IResult> Start(HttpRequest request, string? call, ContactCentreService cc, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null) return Xml(new Twiml().Hangup());
        var t = await TargetAsync(cc, c, ct);
        var stop = t is null ? "No campaign lead for this call." : await StopReasonAsync(cc, ct);
        if (t is null || stop is not null)
        {
            cc.AddEvent(c, "ai", "sales-stopped", stop);
            await cc.Db.SaveChangesAsync(ct);
            return Xml(new Twiml().Hangup());
        }
        c.State = CallStates.InProgress;
        c.AnsweredUtc ??= cc.Now;
        t.Step = SalesCallSteps.Permission;
        t.UpdatedUtc = cc.Now;
        cc.AddEvent(c, "ai", "sales-answered", null);
        await cc.Db.SaveChangesAsync(ct);
        var twiml = new Twiml();
        if (cc.Twilio.RecordCalls) twiml.Say(cc.RecordingNotice);
        return Xml(Ask(cc, c, 1, SalesCallScript.Opening, twiml));
    }

    private static async Task<IResult> Turn(HttpRequest request, string? call, int? turn, ContactCentreService cc,
        AuditLog audit, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var c = await cc.FindAsync(call, F(form, "CallSid"), ct);
        if (c is null) return Xml(new Twiml().Hangup());
        var t = await TargetAsync(cc, c, ct);
        if (t is null) return Xml(new Twiml().Hangup());
        var n = Math.Max(turn ?? 1, 1);
        var digit = F(form, "Digits").Trim();
        var heard = PatientDataMask.Mask((F(form, "SpeechResult") ?? "").Trim(), out _);
        if (heard.Length > 500) heard = heard[..500];
        var lead = await cc.Db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == t.LeadId, ct);

        // Opting out comes first, whatever else is going on, even if calling has just been stopped.
        if (digit == "2" || OptOut().IsMatch(heard))
        {
            await OptOutAsync(cc, c, t, lead, ct);
            return await FinishAsync(ct, cc, c, t, n, heard, "opt-out", SalesCallScript.OptOut, SalesCallOutcomes.OptedOut, "Asked not to be called.");
        }
        if (await StopReasonAsync(cc, ct) is { } stop)
            return await FinishAsync(ct, cc, c, t, n, heard, "end", "Sorry, I have to end the call here. Thanks for your time. Goodbye.",
                SalesCallOutcomes.Ended, stop);
        if (digit == "0" || WantsPerson().IsMatch(heard))
        {
            Log(cc, c, n, heard, SalesCallScript.HandOff, "handoff", "Asked for a person.");
            t.Outcome = SalesCallOutcomes.HandedOff;
            t.Step = SalesCallSteps.End;
            t.UpdatedUtc = cc.Now;
            c.Handler = CallHandlers.Person;
            cc.AddEvent(c, "ai", "sales-handoff", "Asked for a person.");
            await cc.Db.SaveChangesAsync(ct);
            return Results.Content(await cc.ToPersonTwimlAsync(c, SalesCallScript.HandOff, ct), "application/xml");
        }
        if (n > MaxTurns)
            return await FinishAsync(ct, cc, c, t, n, heard, "end", SalesCallScript.NoDemo,
                t.Step is SalesCallSteps.Permission ? SalesCallOutcomes.Ended : SalesCallOutcomes.Interested, "Turn limit.");

        var step = t.Step ?? SalesCallSteps.Permission;
        if (PatientInfo().IsMatch(heard))
            return await Reask(cc, c, t, n, heard, SalesCallScript.NoPatientInfo + " " + Question(step), "Patient information mentioned.", ct);
        if (AccountChange().IsMatch(heard))
            return await Reask(cc, c, t, n, heard,
                SalesCallScript.NoBilling + " Say a person to be put through, or " + Question(step), "Account or billing change asked for.", ct);

        switch (step)
        {
            case SalesCallSteps.Permission:
                if (digit == "1" || Yes().IsMatch(heard))
                    return await Next(cc, c, t, n, heard, SalesCallSteps.Q1, SalesCallScript.Questions[0], ct);
                if (No().IsMatch(heard) || NotInterested().IsMatch(heard))
                    return await FinishAsync(ct, cc, c, t, n, heard, "end", SalesCallScript.Declined, SalesCallOutcomes.NotInterested,
                        "Didn't want to continue.");
                return await Reask(cc, c, t, n, heard, "Sorry, is it okay to continue? Please say yes or no.", "Unclear.", ct);

            case SalesCallSteps.Q1 or SalesCallSteps.Q2 or SalesCallSteps.Q3:
                if (NotInterested().IsMatch(heard))
                    return await FinishAsync(ct, cc, c, t, n, heard, "end", SalesCallScript.Declined, SalesCallOutcomes.NotInterested,
                        "Not interested.");
                if (heard.Length == 0) return await Reask(cc, c, t, n, heard, Question(step), "No answer.", ct);
                var label = step switch { SalesCallSteps.Q1 => "Practice", SalesCallSteps.Q2 => "Uses now", _ => "Wants" };
                t.Answers = ContactCentreService.Cut(((t.Answers is { Length: > 0 } a ? a + "\n" : "") + $"{label}: {heard}"), 3000);
                return step switch
                {
                    SalesCallSteps.Q1 => await Next(cc, c, t, n, heard, SalesCallSteps.Q2, SalesCallScript.Questions[1], ct),
                    SalesCallSteps.Q2 => await Next(cc, c, t, n, heard, SalesCallSteps.Q3, SalesCallScript.Questions[2], ct),
                    _ => await Next(cc, c, t, n, heard, SalesCallSteps.Demo, SalesCallScript.DemoOffer, ct),
                };

            case SalesCallSteps.Demo:
                if (NotInterested().IsMatch(heard))
                    return await FinishAsync(ct, cc, c, t, n, heard, "end", SalesCallScript.Declined, SalesCallOutcomes.NotInterested,
                        "Not interested.");
                if (No().IsMatch(heard))
                    return await FinishAsync(ct, cc, c, t, n, heard, "end", SalesCallScript.NoDemo, SalesCallOutcomes.Interested,
                        "Didn't want a demo now.");
                if (lead is null)
                    return await FinishAsync(ct, cc, c, t, n, heard, "end", SalesCallScript.NoDemo, SalesCallOutcomes.Interested, "Lead missing.");
                var zone = SalesCallRules.ZoneForState(lead.State) ?? OutboundAiGate.ZonesFor(c.To, null)[0];
                var at = await DemoTimeAsync(cc, heard, zone, ct);
                if (at is null)
                    return await Reask(cc, c, t, n, heard, SalesCallScript.DemoAgain, "No usable demo time.", ct,
                        giveUpAfter: 2, giveUp: () => FinishAsync(ct, cc, c, t, n, heard, "end", SalesCallScript.NoDemo,
                            SalesCallOutcomes.Interested, "Couldn't agree a demo time."));
                var when = await BookDemoAsync(cc, audit, lead, at.Value, zone, ct);
                return await FinishAsync(ct, cc, c, t, n, heard, "book", SalesCallScript.Booked(when), SalesCallOutcomes.DemoBooked,
                    $"Demo booked for {at.Value:yyyy-MM-dd HH:mm} UTC.");

            default:
                return Xml(new Twiml().Say("Thanks for your time. Goodbye.").Hangup());
        }
    }

    private static string Question(string step) => step switch
    {
        SalesCallSteps.Q1 => SalesCallScript.Questions[0],
        SalesCallSteps.Q2 => SalesCallScript.Questions[1],
        SalesCallSteps.Q3 => SalesCallScript.Questions[2],
        SalesCallSteps.Demo => SalesCallScript.DemoAgain,
        _ => "Is it okay to continue?",
    };

    private static void Log(ContactCentreService cc, CallRecord c, int n, string heard, string said, string action, string reason) =>
        cc.Db.Set<CallAiTurn>().Add(new CallAiTurn
        {
            CallId = c.Id, Turn = n, CallerText = ContactCentreService.Cut(heard, 2000), AgentText = ContactCentreService.Cut(said, 2000),
            Action = action, Reason = ContactCentreService.Cut(reason, 200), OccurredUtc = cc.Now,
        });

    private static async Task<IResult> Next(ContactCentreService cc, CallRecord c, SalesCallTarget t, int n, string heard,
        string step, string say, CancellationToken ct)
    {
        Log(cc, c, n, heard, say, "continue", $"To {step}.");
        t.Step = step;
        t.UpdatedUtc = cc.Now;
        await cc.Db.SaveChangesAsync(ct);
        return Xml(Ask(cc, c, n + 1, say));
    }

    private static async Task<IResult> Reask(ContactCentreService cc, CallRecord c, SalesCallTarget t, int n, string heard,
        string say, string reason, CancellationToken ct, int giveUpAfter = 3, Func<Task<IResult>>? giveUp = null)
    {
        var tries = await cc.Db.Set<CallAiTurn>().CountAsync(x => x.CallId == c.Id && x.Action == "reask", ct);
        if (tries >= giveUpAfter)
            return giveUp is not null ? await giveUp() : await FinishAsync(ct, cc, c, t, n, heard, "end", SalesCallScript.NoDemo,
                t.Step is SalesCallSteps.Permission ? SalesCallOutcomes.Ended : SalesCallOutcomes.Interested, reason);
        Log(cc, c, n, heard, say, "reask", reason);
        await cc.Db.SaveChangesAsync(ct);
        return Xml(Ask(cc, c, n + 1, say));
    }

    /// <summary>Ends the conversation with an outcome; the summary follows once the call has ended (SalesCallRunner).</summary>
    private static async Task<IResult> FinishAsync(CancellationToken ct, ContactCentreService cc, CallRecord c, SalesCallTarget t, int n, string heard, string action,
        string say, string outcome, string reason)
    {
        Log(cc, c, n, heard, say, action, reason);
        t.Outcome = outcome;
        t.Step = SalesCallSteps.End;
        t.State = SalesTargetStates.Done;
        t.UpdatedUtc = cc.Now;
        c.Outcome = outcome == SalesCallOutcomes.OptedOut ? CallOutcomes.WrongNumber : CallOutcomes.Answered;
        cc.AddEvent(c, "ai", "sales-" + outcome, reason);
        await cc.Db.SaveChangesAsync(ct);
        return Xml(new Twiml().Say(say).Hangup());
    }

    /// <summary>Do Not Call on the lead and on the number, and no more attempts in any campaign.</summary>
    private static async Task OptOutAsync(ContactCentreService cc, CallRecord c, SalesCallTarget t, Lead? lead,
        CancellationToken ct)
    {
        var now = cc.Now;
        var digits = Customers.PhoneNumbers.Normalise(c.To) ?? "";
        if (lead is not null)
        {
            lead.DoNotCall = true;
            lead.CallConsent = false;
            lead.UpdatedUtc = now;
            cc.Db.Set<LeadEvent>().Add(new LeadEvent
            {
                LeadId = lead.Id, Kind = SalesCallRunner.LeadEventKind, Code = "do-not-call",
                Detail = "Asked not to be called again during an AI sales call. Do Not Call recorded.",
                CreatedBy = SalesCallRunner.By, OccurredUtc = now,
            });
        }
        if (digits.Length > 0)
        {
            var row = await cc.Db.Set<CallConsent>().FirstOrDefaultAsync(x => x.PhoneDigits == digits, ct);
            if (row is null) cc.Db.Set<CallConsent>().Add(row = new CallConsent { PhoneDigits = digits });
            row.DoNotCall = true;
            row.Consent = false;
            row.ConsentUtc = null;
            row.UpdatedBy = "AI sales call (asked not to be called)";
            row.UpdatedUtc = now;
        }
        var others = await cc.Db.Set<SalesCallTarget>()
            .Where(x => x.LeadId == t.LeadId && x.Id != t.Id && (x.State == SalesTargetStates.Pending)).ToListAsync(ct);
        foreach (var o in others)
        {
            o.State = SalesTargetStates.Blocked;
            o.BlockedReason = "Asked not to be called (Do Not Call).";
            o.UpdatedUtc = now;
        }
        await cc.Db.SaveChangesAsync(ct);
    }

    // ---------- The demo ----------

    private const string DemoSchema = """
        {"type":"object","properties":{"local":{"type":["string","null"],"description":"yyyy-MM-ddTHH:mm in the person's time zone, or null"}},"required":["local"],"additionalProperties":false}
        """;

    /// <summary>The demo time the person asked for, in UTC: a weekday 8am to 6pm their time, 2 hours to 60 days ahead.</summary>
    public static async Task<DateTime?> DemoTimeAsync(ContactCentreService cc, string heard, string zone, CancellationToken ct)
    {
        if (heard.Length == 0 || SupportHours.FindZone(zone) is not { } tz) return null;
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(cc.Now, tz);
        var result = await cc.Ai.CompleteAsync(new AiRequest(SalesCallRunner.AiPurpose,
            "You read a demo booking time from what a person said on a phone call. It is now " +
            $"{localNow:dddd d MMMM yyyy HH:mm} in their time zone ({zone}). Answer only JSON {{\"local\":\"yyyy-MM-ddTHH:mm\"}} " +
            "for the next matching date and time in their time zone, or {\"local\":null} when they didn't give both a day and a time.",
            [new AiMessage("user", heard)], MaxTokens: 60, CustomerSensitive: true, JsonSchema: DemoSchema), ct);
        if (!result.Ok) return null;
        string? local;
        try
        {
            using var doc = JsonDocument.Parse(Strip(result.Text));
            local = doc.RootElement.TryGetProperty("local", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
        }
        catch (JsonException) { return null; }
        if (!DateTime.TryParseExact(local, ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var at)) return null;
        if (at.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || at.Hour < 8 || at.Hour >= 18) return null;
        if (SalesCallRules.Holidays(cc.Options.PublicHolidays, cc.Now).Contains(DateOnly.FromDateTime(at))) return null;
        DateTime utc;
        try { utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(at, DateTimeKind.Unspecified), tz); }
        catch (ArgumentException) { return null; }
        if (utc < cc.Now.AddHours(2) || utc > cc.Now.AddDays(60)) return null;
        return utc;
    }

    private static string Strip(string text)
    {
        var s = text.Trim();
        if (!s.StartsWith("```", StringComparison.Ordinal)) return s;
        var start = s.IndexOf('\n');
        var end = s.LastIndexOf("```", StringComparison.Ordinal);
        return start > 0 && end > start ? s[(start + 1)..end] : s;
    }

    /// <summary>Books the demo into the lead like Pipeline's Schedule demo. Returns how to say the time.</summary>
    private static async Task<string> BookDemoAsync(ContactCentreService cc, AuditLog audit, Lead lead, DateTime atUtc,
        string zone, CancellationToken ct)
    {
        var now = cc.Now;
        var old = lead.Status;
        lead.DemoAtUtc = atUtc;
        lead.DemoCompletedUtc = null;
        lead.Status = Marketing.LeadStatuses.DemoBooked;
        lead.NextAction = "Run the demo (booked by the AI sales call)";
        lead.NextActionDueUtc = atUtc;
        lead.LastContactedUtc = now;
        lead.UpdatedUtc = now;
        MarketingEndpoints.AddStatusEvent(cc.Db, lead, old, Marketing.LeadStatuses.DemoBooked, SalesCallRunner.By, now,
            $"{old} -> {Marketing.LeadStatuses.DemoBooked} (demo booked by the AI sales call)");
        await MarketingEndpoints.RescoreAsync(cc.Db, lead, ct);
        await cc.Db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditActorTypes.System, null, SalesCallRunner.By, MarketingAuditActions.LeadStatus,
            $"lead {lead.Id}", AuditStatus.Success, $"{old} -> {Marketing.LeadStatuses.DemoBooked}: demo {atUtc:yyyy-MM-dd HH:mm} UTC");
        var tz = SupportHours.FindZone(zone)!;
        var local = TimeZoneInfo.ConvertTimeFromUtc(atUtc, tz);
        var city = zone.Split('/').Last().Replace('_', ' ');
        return $"{local.ToString("dddd d MMMM 'at' h:mm tt", CultureInfo.GetCultureInfo("en-AU"))} {city} time";
    }

    // ---------- What people say ----------

    [GeneratedRegex(@"\b(stop\s+calling|don'?t\s+(call|ring)|do\s+not\s+(call|ring)|never\s+call|no\s+more\s+calls|remove\s+(me|us|my\s+number|our\s+number|this\s+number)|take\s+(me|us|my\s+number|our\s+number)\s+off|unsubscribe|leave\s+(me|us)\s+alone|opt\s*out)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex OptOut();

    [GeneratedRegex(@"\b(a\s+person|a\s+human|real\s+person|real\s+human|operator|representative|(talk|speak)\s+(to|with)\s+(someone|somebody|a\s+person|your\s+team|the\s+team|a\s+human|sales))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex WantsPerson();

    [GeneratedRegex(@"^\W*(yes|yeah|yep|yup|sure|ok|okay|go\s+ahead|alright|all\s+right|fine|of\s+course|certainly|please\s+do|no\s+worries|go\s+on|that'?s\s+fine)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex Yes();

    [GeneratedRegex(@"^\W*(no|nope|nah|not\s+now|not\s+really|no\s+thanks|no\s+thank\s+you|i'?m\s+busy|bad\s+time)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex No();

    [GeneratedRegex(@"\b(not\s+interested|no\s+interest|we'?re\s+happy\s+with\s+what\s+we\s+have)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex NotInterested();

    [GeneratedRegex(@"\b(medicare\s+(number|card)|date\s+of\s+birth|patient'?s\s+(name|details|record|file|notes|history)|ihi\s+number|(look\s+up|check|find)\s+(a|my|our|the)\s+patient)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex PatientInfo();

    [GeneratedRegex(@"\b(cancel|refund|change|update|upgrade|downgrade|close)\s+(my|our|the)\s+(plan|subscription|billing|card|payment|account|invoice)\b|\b(card\s+number|take\s+(a\s+)?payment)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex AccountChange();
}
