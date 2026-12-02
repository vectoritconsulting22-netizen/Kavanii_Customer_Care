using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Knowledge;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.ContactCentre;

/// <summary>What the agent decided on one turn.</summary>
public sealed record PhoneAgentStep(string Action, string Say, string? Reason, bool Resolved);

/// <summary>A published, AI-usable article or active known issue given to the model.</summary>
public sealed record PhoneKnowledge(Guid Id, string Title, string Body, bool KnownIssue, int Score);

/// <summary>
/// Phase 5 AI phone agent (inbound, <c>ContactCentre:AiFirst</c>). It says it's Kavanii's automated assistant, listens with
/// Twilio's &lt;Gather input="speech" language="en-AU"&gt;, and answers only from published, AI-usable knowledge base
/// articles and active known issues (their text goes in the prompt). It never invents features, never discusses patient
/// information and never makes billing or account changes. It can make a ticket, arrange a call-back and give the ticket
/// reference, and passes the call to a person when it isn't confident, when asked, after the turn limit, or for anything
/// urgent.
///
/// Caller ID is not identity: a ticket's status is said only when the caller gives the ticket reference AND the calling
/// number is one of that ticket's organisation's contacts (or the ticket's own phone). That rule is in code, not left to
/// the model. Every turn is logged as text (never audio).
/// </summary>
public sealed partial class AiPhoneAgent(ContactCentreService cc)
{
    public const string Intro = "Hi, you've reached Kavanii support. I'm Kavanii's AI assistant, an automated system.";
    public const int MaxArticles = 3;
    public const int MaxBodyChars = 3000;

    private const string HandoverSay =
        "I'll put you through to someone from Kavanii support now. They'll have a note of what you've said.";

    private const string AskAgain = "You can ask another question, or say \"person\" to talk to our team.";

    private Microsoft.EntityFrameworkCore.DbContext Db => cc.Db;

    // ---------- Entry ----------

    public async Task<string> StartAsync(CallRecord call, CancellationToken ct)
    {
        call.Handler = CallHandlers.Ai;
        call.State = CallStates.InProgress;
        cc.AddEvent(call, "ai", "start", "The AI phone agent answered.");
        await Db.SaveChangesAsync(ct);
        var twiml = new Twiml();
        var opening = Intro + (cc.Twilio.RecordCalls ? " " + cc.RecordingNotice : "") +
                      " I can answer questions from our help articles, log a ticket or arrange a call-back. Say \"person\" " +
                      "at any time to talk to our team. Please don't share any patient details. How can I help?";
        twiml.Add(Gather(call, 1, opening));
        await FallbackAsync(call, twiml, ct);
        return twiml.ToString();
    }

    private XElement Gather(CallRecord call, int turn, string say) =>
        new("Gather", new XAttribute("input", "speech"), new XAttribute("language", Twiml.Language),
            new XAttribute("speechTimeout", "auto"), new XAttribute("timeout", 6), new XAttribute("method", "POST"),
            new XAttribute("action", cc.CallUrl("/webhooks/twilio/ai/turn", call.Id, $"turn={turn}")),
            Twiml.SayElement(say));

    /// <summary>After a Gather with no speech: a person (or the out-of-hours menu).</summary>
    private async Task FallbackAsync(CallRecord call, Twiml twiml, CancellationToken ct)
    {
        twiml.Say("I didn't catch that.");
        twiml.Redirect(cc.CallUrl("/webhooks/twilio/ai/handover", call.Id, "reason=no-speech"));
        await Task.CompletedTask;
    }

    // ---------- Turns ----------

    /// <summary>Handles what Twilio heard on turn <paramref name="turn"/> and returns the TwiML to play next.</summary>
    public async Task<string> TurnAsync(CallRecord call, int turn, string? speech, CancellationToken ct)
    {
        // The reference is read before masking: "KAV 2026 000123" looks like a Medicare number to the mask.
        var raw = (speech ?? "").Trim();
        var reference = TicketReference(raw);
        var heard = PatientDataMask.Mask(reference is null ? raw : ReferenceShape().Replace(raw, "[ticket reference]"), out _);
        if (heard.Length > 2000) heard = heard[..2000];
        var step = await DecideAsync(call, turn, heard, reference, ct);
        if (reference is not null) heard += $" (ticket reference given: {reference})";

        Db.Set<CallAiTurn>().Add(new CallAiTurn
        {
            CallId = call.Id, Turn = turn, CallerText = heard, AgentText = ContactCentreService.Cut(step.Say, 2000),
            Action = step.Action, Reason = step.Reason is null ? null : ContactCentreService.Cut(step.Reason, 200),
            OccurredUtc = cc.Now,
        });
        await Db.SaveChangesAsync(ct);

        if (step.Action == "transfer") return await HandOverAsync(call, step.Reason ?? "The AI agent couldn't help.", step.Say, ct);
        var twiml = new Twiml();
        if (step.Action is "end" or "callback")
        {
            twiml.Say(step.Say).Hangup();
            call.State = CallStates.Completed;
            call.EndedUtc ??= cc.Now;
            await Db.SaveChangesAsync(ct);
            return twiml.ToString();
        }
        // A resolved turn doesn't count towards the limit; an unresolved one does.
        var next = step.Resolved ? turn : turn + 1;
        twiml.Add(Gather(call, next, step.Say));
        await FallbackAsync(call, twiml, ct);
        return twiml.ToString();
    }

    /// <summary>Puts the caller through to a person (queue) and leaves a note for staff.</summary>
    public async Task<string> HandOverAsync(CallRecord call, string reason, string? say, CancellationToken ct)
    {
        call.Handler = CallHandlers.Person;
        cc.AddEvent(call, "ai", "handover", "AI agent handed over: " + reason);
        await Db.SaveChangesAsync(ct);
        if (call.TicketId is { } tid && await cc.Db.SupportTickets.FirstOrDefaultAsync(t => t.Id == tid, ct) is { } ticket)
            await cc.Desk.AddSystemMessageAsync(ticket, $"AI phone agent handed over: needs a person. {reason}", false, ct);
        var text = say is null || say == HandoverSay ? HandoverSay : say + " " + HandoverSay;
        return await cc.ToPersonTwimlAsync(call, text, ct);
    }

    public async Task<PhoneAgentStep> DecideAsync(CallRecord call, int turn, string heard, string? reference,
        CancellationToken ct)
    {
        if (heard.Length == 0) return Transfer("Nothing was heard.");
        if (Callback().IsMatch(heard))
        {
            var (ticket, _) = await cc.CreateCallbackAsync(call, "Caller asked the AI phone agent for a call-back: " + heard, ct);
            return new("callback", $"No problem. I've arranged for our team to call you back on this number. Your ticket " +
                                   $"reference is {Spoken(ticket.NumberText)}. Thanks for calling Kavanii.", null, true);
        }
        if (WantsPerson().IsMatch(heard)) return Transfer("Asked for a person.");
        if (Urgent().IsMatch(heard)) return Transfer("Sounds urgent.");
        if (PatientWords().IsMatch(heard) || heard.Contains(PatientDataMask.Replacement, StringComparison.Ordinal))
            return Transfer("Mentions patient information.",
                "I can't help with anything about a patient, and please don't share patient details on this call.");
        if (BillingWords().IsMatch(heard))
            return Transfer("Billing or account change.",
                "Plans, payments and changes to your account need a person, so I can't make those changes.");

        if (reference is not null) return await StatusAsync(call, reference, ct);
        if (StatusWords().IsMatch(heard))
            return new("answer", "I can check a ticket if you tell me its reference. It starts with K A V. " + AskAgain,
                "Asked about a ticket without the reference.", false);

        if (MakeTicket().IsMatch(heard))
        {
            var ticket = call.TicketId is { } tid
                ? await cc.Db.SupportTickets.FirstAsync(t => t.Id == tid, ct)
                : await cc.CreateTicketAsync(call, null, "Phone call: " + Subject(heard),
                    "Logged by the AI phone agent from what the caller said: " + heard + " " +
                    ContactCentreService.NotVerifiedNote, null, null, ct);
            return new("ticket", $"I've logged that for our team. Your ticket reference is {Spoken(ticket.NumberText)}. " +
                                 "Someone will be in touch. " + AskAgain, null, true);
        }

        if (Thanks().IsMatch(heard) && heard.Length <= 80)
            return new("end", "Glad I could help. Thanks for calling Kavanii. Goodbye.", null, true);

        if (turn > Math.Max(1, cc.Options.AiMaxTurns)) return Transfer($"{cc.Options.AiMaxTurns} turns without resolution.");

        var knowledge = await RetrieveAsync(heard, ct);
        if (knowledge.Count == 0) return Transfer("No published article or known issue fits.");
        return await AnswerAsync(heard, knowledge, ct);
    }

    private static PhoneAgentStep Transfer(string reason, string? say = null) =>
        new("transfer", say ?? HandoverSay, reason, false);

    // ---------- Ticket status (reference AND number must match) ----------

    private async Task<PhoneAgentStep> StatusAsync(CallRecord call, string reference, CancellationToken ct)
    {
        var ticket = await cc.Db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(t => t.Reference == reference, ct);
        if (ticket is null && TicketNumbers.Parse(reference) is { } n)
            ticket = await cc.Db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(t => t.Number == n && t.Reference == null, ct);
        if (ticket is not null && await NumberMatchesTicketAsync(call.From, ticket, ct))
            return new("status", $"Ticket {Spoken(ticket.NumberText)} is {TicketStatuses.Label(ticket.Status).ToLowerInvariant()}. " +
                                 AskAgain, "Reference and number matched.", true);
        // Same words whether the ticket exists or not, so a caller can't probe for references.
        return new("status-refused",
            "I can't share ticket details on this call, because I can't match this phone number to that ticket. Our team " +
            "can help once they've checked who you are. " + AskAgain, "Reference given but the number didn't match.", false);
    }

    /// <summary>The caller's number is a contact of the ticket's organisation, or the phone on the ticket itself.</summary>
    public async Task<bool> NumberMatchesTicketAsync(string from, SupportTicket ticket, CancellationToken ct)
    {
        var digits = PhoneNumbers.Normalise(from);
        if (digits is not { Length: >= CustomerEndpoints.MinLookupDigits }) return false;
        if (PhoneNumbers.Normalise(ticket.Phone) == digits) return true;
        if (ticket.PracticeId is not { } practiceId) return false;
        var accountIds = cc.Db.BillingAccounts.Where(a => a.PracticeId == practiceId).Select(a => a.Id);
        return await cc.Db.Set<CustomerContact>().AnyAsync(c =>
            !c.IsArchived && c.PhoneDigits == digits && accountIds.Contains(c.AccountId), ct);
    }

    /// <summary>"KAV 2026 000123", "kav-2026-123", "K A V 1001" to the reference text. Null when none was said.</summary>
    public static string? TicketReference(string heard)
    {
        var m = ReferenceShape().Match(heard);
        if (!m.Success) return null;
        var digits = new string(m.Groups["n"].Value.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length >= 5 && (digits.StartsWith("20", StringComparison.Ordinal)))
            return $"KAV-{digits[..4]}-{long.Parse(digits[4..]):D6}";
        return digits.Length > 0 ? TicketNumbers.Prefix + long.Parse(digits) : null;
    }

    /// <summary>"KAV-2026-000123" read out as "K A V, 2 0 2 6, 0 0 0 1 2 3".</summary>
    public static string Spoken(string reference) =>
        string.Join(", ", reference.Split('-').Select(part => string.Join(' ', part.ToCharArray())));

    private static string Subject(string heard) => heard.Length <= 80 ? heard : heard[..80].TrimEnd() + "…";

    // ---------- Knowledge ----------

    /// <summary>Up to 3 published, AI-usable customer or public articles, and active known issues, that fit the words.</summary>
    public async Task<List<PhoneKnowledge>> RetrieveAsync(string text, CancellationToken ct)
    {
        var words = KnowledgeChatAgent.Words(text).ToHashSet();
        if (words.Count == 0) return [];
        string[] audiences = [KbAudiences.Public, KbAudiences.Customers];
        var rows = await (from a in cc.Db.Set<KbArticle>().AsNoTracking()
                          where a.UsableByAi && a.PublishedVersion != null && a.Status != KbStatuses.Archived &&
                                a.Kind != KbKinds.InternalProcedure && a.Kind != KbKinds.Sales &&
                                (audiences.Contains(a.Audience) ||
                                 (a.Kind == KbKinds.KnownIssue && a.IssueState == KbIssueStates.Active))
                          from v in cc.Db.Set<KbArticleVersion>().AsNoTracking()
                          where v.ArticleId == a.Id && v.Version == a.PublishedVersion
                          select new { Article = a, v.Title, v.Summary, v.Body })
            .Take(1000).ToListAsync(ct);

        var found = new List<PhoneKnowledge>();
        foreach (var row in rows.Where(r => KnowledgeEndpoints.AiUsable(r.Article)))
        {
            if (row.Article.Kind == KbKinds.KnownIssue && row.Article.IssueState != KbIssueStates.Active) continue;
            var title = row.Article.PublishedTitle ?? row.Title;
            var titleWords = KnowledgeChatAgent.Words(title + " " + row.Article.Module).ToHashSet();
            var tagWords = KnowledgeChatAgent.Words((row.Article.Tags ?? "").Replace(',', ' ')).ToHashSet();
            var bodyWords = KnowledgeChatAgent.Words((row.Summary ?? "") + " " + row.Body).ToHashSet();
            int score = 0;
            var strong = false;
            foreach (var w in words)
            {
                if (titleWords.Contains(w)) { score += 3; strong = true; }
                else if (tagWords.Contains(w)) { score += 2; strong = true; }
                else if (bodyWords.Contains(w)) score += 1;
            }
            if (!strong || score < 3) continue;
            var body = (row.Summary is { Length: > 0 } s ? s + "\n" : "") + row.Body;
            found.Add(new PhoneKnowledge(row.Article.Id, title,
                body.Length <= MaxBodyChars ? body : body[..MaxBodyChars], row.Article.Kind == KbKinds.KnownIssue, score));
        }
        return found.OrderByDescending(k => k.Score).Take(MaxArticles).ToList();
    }

    public const string AnswerSchema =
        """{"type":"object","properties":{"answer":{"type":"string"},"confident":{"type":"boolean"},"handover":{"type":"boolean"}},"required":["answer","confident","handover"],"additionalProperties":false}""";

    public static string SystemPrompt(IReadOnlyList<PhoneKnowledge> knowledge)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are Kavanii's AI phone assistant, an automated system answering a phone call to Kavanii support.");
        sb.AppendLine("Kavanii is practice management software for Australian allied health practices.");
        sb.AppendLine("Rules:");
        sb.AppendLine("- Answer ONLY from the help articles and known issues below. If they don't clearly answer the question, set confident to false.");
        sb.AppendLine("- Never invent features, settings, menus, prices, dates or fixes that aren't in the text below.");
        sb.AppendLine("- Never discuss any patient or patient information. If the caller raises one, set handover to true.");
        sb.AppendLine("- Never make, promise or explain changes to billing, subscriptions, payments or account access, and never ask for passwords or card details. Set handover to true for those.");
        sb.AppendLine("- Never say what the status of a ticket is.");
        sb.AppendLine("- Set handover to true if the caller is upset, says it's urgent, or asks for a person.");
        sb.AppendLine("- The answer is spoken aloud: under 80 words, plain Australian English, no links, lists or markdown.");
        sb.AppendLine("Reply only with JSON: {\"answer\": string, \"confident\": boolean, \"handover\": boolean}.");
        sb.AppendLine();
        foreach (var k in knowledge)
        {
            sb.AppendLine(k.KnownIssue ? $"### Known issue: {k.Title}" : $"### Help article: {k.Title}");
            sb.AppendLine(k.Body);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private async Task<PhoneAgentStep> AnswerAsync(string heard, List<PhoneKnowledge> knowledge, CancellationToken ct)
    {
        var result = await cc.Ai.CompleteAsync(new AiRequest("phone-agent", SystemPrompt(knowledge),
            [new AiMessage("user", heard)], MaxTokens: 400, CustomerSensitive: true, JsonSchema: AnswerSchema), ct);
        if (!result.Ok) return Transfer("The AI service didn't answer.");
        try
        {
            using var doc = JsonDocument.Parse(StripFence(result.Text));
            var root = doc.RootElement;
            var answer = root.TryGetProperty("answer", out var a) ? a.GetString()?.Trim() ?? "" : "";
            var confident = root.TryGetProperty("confident", out var c) && c.ValueKind == JsonValueKind.True;
            var handover = root.TryGetProperty("handover", out var h) && h.ValueKind == JsonValueKind.True;
            if (handover) return Transfer("The AI agent asked for a person.");
            if (!confident || answer.Length == 0) return Transfer("Not confident.");
            if (answer.Length > 600) answer = answer[..600];
            return new("answer", answer + " Did that help? " + AskAgain, null, false);
        }
        catch (JsonException)
        {
            return Transfer("The AI answer couldn't be read.");
        }
    }

    private static string StripFence(string text)
    {
        var t = text.Trim();
        if (!t.StartsWith("```", StringComparison.Ordinal)) return t;
        var start = t.IndexOf('{');
        var end = t.LastIndexOf('}');
        return start >= 0 && end > start ? t[start..(end + 1)] : t;
    }

    // ---------- Words ----------

    [GeneratedRegex(@"\b(k\s*\.?\s*a\s*\.?\s*v|cav|kav)\b[\s\-.,:]*(?:number\s*)?(?<n>\d[\d\s\-]{0,16}\d|\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceShape();

    [GeneratedRegex(@"\b(call\s*(me\s*)?back|callback|ring\s+me\s+back|return\s+my\s+call)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Callback();

    [GeneratedRegex(@"\b(person|human|real\s+person|someone|somebody|agent|operator|representative|talk\s+to\s+(a|an|someone|support|the\s+team)|speak\s+(to|with))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WantsPerson();

    [GeneratedRegex(@"\b(urgent\w*|emergenc\w*|asap|right\s+now|immediately|(system|everything|kavanii|site)\s+(is\s+)?down|outage|can'?t\s+(log|sign)\s+in|cannot\s+(log|sign)\s+in|locked\s+out|nobody\s+can|no\s+one\s+can|all\s+(our\s+)?(staff|users)|data\s+breach|hack\w*|security|lost\s+data|missing\s+data)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Urgent();

    [GeneratedRegex(@"\b(patient'?s?|client'?s?\s+(name|details|record|notes)|date\s+of\s+birth|medicare|ihi|diagnos\w*|clinical\s+notes?|treatment\s+notes?|health\s+(record|information|info))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PatientWords();

    [GeneratedRegex(@"\b(cancel\w*|refund\w*|downgrad\w*|upgrad\w*|discount\w*|pric(e|es|ing)|invoice\w*|charg(e|ed|es|ing)|billing|bill|payment\w*|pay|card|subscription\w*|plan|password|reset\s+my|change\s+(my|our|the)\s+(email|owner|details|account)|delete\s+(my|our|the)\s+account)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BillingWords();

    [GeneratedRegex(@"\b(status|update|progress)\b.*\b(ticket|case|issue|request)\b|\b(ticket|case)\b.*\b(status|update|progress)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StatusWords();

    [GeneratedRegex(@"\b(log|raise|create|open|lodge|make|report)\s+(a\s+|an\s+)?(ticket|case|bug|fault|problem|issue)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MakeTicket();

    [GeneratedRegex(@"^\W*(thanks|thank\s+you|cheers|that\s+helped|that\s+worked|that'?s\s+(it|all)|no\s+that'?s\s+(it|all)|all\s+good|goodbye|bye)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Thanks();
}
