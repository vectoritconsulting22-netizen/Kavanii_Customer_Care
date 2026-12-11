using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Visitors;

public static class ChatIntelligencePurposes
{
    /// <summary>Words the next qualifying question naturally (website chat AI: OpenAI by default, see AiPurposes.WebsiteVisitorChat).</summary>
    public const string Qualify = "chat-qualify";

    /// <summary>The end-of-chat summary (website chat AI: OpenAI by default, see AiPurposes.WebsiteVisitorChat).</summary>
    public const string Insights = "chat-insights";

    /// <summary>The weekly digest of website chats for Marketing (counts and themes only).</summary>
    public const string Digest = "chat-digest";
}

/// <summary>
/// Reads each website visitor message for sales facts, and in a sales chat that nobody from sales has joined asks up to
/// three short questions (practice type, size, software in use), one per message. It never asks about patients, and a
/// message about a patient is skipped entirely. A practice type that's coming soon (GP, specialists) gets the
/// expression-of-interest reply instead. Then it makes or updates the lead when the chat qualifies (<see cref="ChatLeadLink"/>).
/// </summary>
public sealed class ChatQualifier(IConfiguration config, IAiClient ai, IAiFeatures features, AuditLog audit,
    ILogger<ChatQualifier> log)
{
    public const int MaxQuestions = 3;
    public static readonly TimeSpan AiTimeout = TimeSpan.FromSeconds(6);

    public const string TypeQuestion = "type";
    public const string SizeQuestion = "size";
    public const string SoftwareQuestion = "software";

    public static readonly Dictionary<string, string> Questions = new()
    {
        [TypeQuestion] = "What kind of practice do you run (for example physiotherapy, psychology or podiatry)?",
        [SizeQuestion] = "How many practitioners work in the practice, and is it one location or more?",
        [SoftwareQuestion] = "What are you using to run the practice at the moment (another system, or paper and spreadsheets)?",
    };

    /// <param name="askQuestions">False when the assistant has just asked something else (one question at a time).</param>
    public async Task OnVisitorMessageAsync(SupportDesk desk, SupportChat chat, SupportTicket ticket, SupportChatSession session,
        string text, CancellationToken ct, bool askQuestions = true)
    {
        if (session.Channel != ChatChannels.Web) return;
        try
        {
            await HandleAsync(desk, chat, ticket, session, text, askQuestions, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Never let the sales side break the chat itself.
            log.LogWarning(e, "Website chat intelligence failed for chat {ChatId}", chat.Id);
        }
    }

    private async Task HandleAsync(SupportDesk desk, SupportChat chat, SupportTicket ticket, SupportChatSession session,
        string text, bool askQuestions, CancellationToken ct)
    {
        var db = desk.Db;
        var now = desk.Now;
        var profile = await ProfileAsync(db, chat, ticket, now, ct);
        if (profile.ClearedUtc is not null) return;

        if (ClinicalText.Looks(text))
        {
            profile.ClinicalMessages++;
            profile.UpdatedUtc = now;
            await db.SaveChangesAsync(ct);
            return;
        }

        var facts = ChatSignals.Read(ClinicalText.ForMarketing(text, out _));
        var learned = Apply(profile, facts, ticket, now);
        profile.TicketCustomerChecked(ticket);
        if (learned || profile.CreatedUtc == now) await CheckCustomerAsync(db, profile, session, ct);
        await db.SaveChangesAsync(ct);

        if (!profile.Customer && !await ComingSoonAsync(desk, chat, ticket, profile, ct))
        {
            if (askQuestions && ChatIntelligenceSettings.Qualify(config) && profile.SalesEnquiry && chat.State == ChatStates.Waiting &&
                     chat.AgentId is null && profile.QuestionsAsked < MaxQuestions &&
                     NextQuestion(profile) is { } next &&
                     (await SalesChat.OnlineSalesAsync(db, now, ct)).Count == 0)
            {
                var question = await WordQuestionAsync(next, text, ct) ?? Questions[next];
                // "While you wait" only when someone from the team is going to reply.
                if (session.Handler == ChatHandlers.Person && !question.StartsWith("While", StringComparison.OrdinalIgnoreCase))
                    question = "While you wait: " + char.ToLowerInvariant(question[0]) + question[1..];
                profile.QuestionsAsked++;
                profile.LastQuestion = next;
                await db.SaveChangesAsync(ct);
                await desk.AddAssistantMessageAsync(ticket, chat, question, ct);
            }
        }

        if (learned || profile.LeadId is null)
            await ChatLeadLink.SyncAsync(db, config, audit, profile, ticket, session, now, ct);
    }

    public static async Task<ChatProfile> ProfileAsync(BackOfficeDbContext db, SupportChat chat, SupportTicket ticket,
        DateTime now, CancellationToken ct)
    {
        var profile = await db.Set<ChatProfile>().FirstOrDefaultAsync(p => p.ChatId == chat.Id, ct);
        if (profile is not null) return profile;
        profile = new ChatProfile { ChatId = chat.Id, TicketId = ticket.Id, CreatedUtc = now, UpdatedUtc = now };
        profile.WebSessionId = await db.Set<WebSession>().Where(s => s.ChatId == chat.Id).Select(s => (Guid?)s.Id)
            .FirstOrDefaultAsync(ct);
        db.Set<ChatProfile>().Add(profile);
        return profile;
    }

    /// <summary>Adds what one message said. True when something new was learned.</summary>
    public static bool Apply(ChatProfile p, ChatFacts f, SupportTicket ticket, DateTime now)
    {
        var before = (p.PracticeType, p.PracticeName, p.PractitionerCount, p.LocationCount, p.CurrentSoftware, p.Features,
            p.Pains, p.Timeframe, p.Phone, p.SalesEnquiry, p.PricingAsked, p.MigrationAsked, p.DemoAsked, p.TrialAsked);
        if (f.Type is not null) p.PracticeType = f.Type.Key;
        p.PracticeName ??= f.PracticeName;
        if (f.Practitioners is not null) p.PractitionerCount = f.Practitioners;
        if (f.Locations is not null) p.LocationCount = f.Locations;
        if (f.Software is not null) p.CurrentSoftware = f.Software;
        p.Features = ChatProfile.Join(p.FeatureList.Concat(f.Features));
        p.Pains = ChatProfile.Join(p.PainList.Concat(f.Pains));
        if (f.Timeframe is not null) p.Timeframe = f.Timeframe;
        p.Phone ??= f.Phone;
        p.PricingAsked |= f.Pricing;
        p.MigrationAsked |= f.Migration;
        p.DemoAsked |= f.Demo;
        p.TrialAsked |= f.Trial;
        p.SalesEnquiry |= f.Pricing || f.Demo || f.Migration || f.Trial ||
                          SupportText.SplitList(ticket.Tags).Contains(SalesChat.Tag, StringComparer.OrdinalIgnoreCase);
        var after = (p.PracticeType, p.PracticeName, p.PractitionerCount, p.LocationCount, p.CurrentSoftware, p.Features,
            p.Pains, p.Timeframe, p.Phone, p.SalesEnquiry, p.PricingAsked, p.MigrationAsked, p.DemoAsked, p.TrialAsked);
        if (before.Equals(after)) return false;
        p.UpdatedUtc = now;
        return true;
    }

    /// <summary>Marks the chat as a customer's when the email, phone or practice name is an existing customer's.</summary>
    public static async Task CheckCustomerAsync(BackOfficeDbContext db, ChatProfile profile, SupportChatSession session,
        CancellationToken ct)
    {
        if (profile.Customer) return;
        var index = await MarketingRules.CustomerIndexAsync(db, ct);
        if (index.Match(profile.PracticeName, profile.Phone, null, session.VisitorEmail) is not { } m) return;
        profile.Customer = true;
        profile.CustomerAccountId = m.AccountId;
    }

    /// <summary>The first question not yet answered or asked, or null.</summary>
    public static string? NextQuestion(ChatProfile p)
    {
        if (p.PracticeType is null && p.LastQuestion is null) return TypeQuestion;
        if (p.PractitionerCount is null && p.LastQuestion is null or TypeQuestion) return SizeQuestion;
        if (p.CurrentSoftware is null && p.LastQuestion is null or TypeQuestion or SizeQuestion) return SoftwareQuestion;
        return null;
    }

    /// <summary>A practice type Kavanii doesn't support yet: say so kindly once, and tag the chat as interest.</summary>
    private async Task<bool> ComingSoonAsync(SupportDesk desk, SupportChat chat, SupportTicket ticket, ChatProfile profile,
        CancellationToken ct)
    {
        if (profile.InterestRecorded || PracticeTypes.Find(profile.PracticeType) is not { } type ||
            !ChatIntelligenceSettings.ComingSoon(config).Contains(type.Key))
            return false;
        profile.InterestRecorded = true;
        profile.SalesEnquiry = true;
        var tag = "eoi-" + type.Key;
        var tags = SupportText.SplitList(ticket.Tags).ToList();
        if (!tags.Contains(tag, StringComparer.OrdinalIgnoreCase)) tags.Add(tag);
        ticket.Tags = string.Join(",", tags);
        await desk.Db.SaveChangesAsync(ct);
        if (chat.State != ChatStates.Ended)
            await desk.AddAssistantMessageAsync(ticket, chat, ChatIntelligenceSettings.ComingSoonReply(config, type), ct);
        return true;
    }

    private sealed record WordedQuestion(string? Question);

    private const string QuestionSchema =
        """{"type":"object","properties":{"question":{"type":"string"}},"required":["question"],"additionalProperties":false}""";

    /// <summary>The question worded to follow on from what the visitor said (AI), or null for the standard wording.</summary>
    private async Task<string?> WordQuestionAsync(string topic, string visitorText, CancellationToken ct)
    {
        if (!features.IsAvailable(ChatIntelligencePurposes.Qualify, customerSensitive: true)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(AiTimeout);
        try
        {
            var system =
                "You are Kavanii's website chat assistant. Kavanii is practice management software for Australian allied " +
                "health practices. You ask ONE short, friendly question in " +
                "Australian English to learn about the visitor's practice. Ask only about the topic given. Never ask " +
                "about patients, health or anything clinical. No prices, promises, links or emojis. Under 25 words, " +
                "ending with a question mark. Answer as JSON: {\"question\": \"...\"}.";
            var standard = Questions[topic];
            var result = await ai.CompleteAsync(new AiRequest(ChatIntelligencePurposes.Qualify, system,
                [new AiMessage("user", $"Topic: {topic}. Standard wording: {standard}\nVisitor's last message: " +
                                       ClinicalText.ForMarketing(visitorText.Length > 600 ? visitorText[..600] : visitorText, out _))],
                MaxTokens: 200, CustomerSensitive: true, JsonSchema: QuestionSchema), timeout.Token);
            var q = AiJsonRead<WordedQuestion>(result)?.Question?.Trim();
            return q is { Length: >= 10 and <= 220 } && q.EndsWith('?') && !q.Contains("http", StringComparison.OrdinalIgnoreCase) &&
                   !ClinicalText.Looks(q)
                ? q : null;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogInformation("Chat question wording fell back to the standard question: {Error}", e.Message);
            return null;
        }
    }

    internal static T? AiJsonRead<T>(AiResult result) where T : class
    {
        if (!result.Ok || string.IsNullOrWhiteSpace(result.Text)) return null;
        var text = result.Text.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
            text = text.Trim('`').Replace("json", "", StringComparison.OrdinalIgnoreCase).Trim();
        try { return JsonSerializer.Deserialize<T>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { return null; }
    }
}

internal static class ChatProfileChecks
{
    /// <summary>A ticket staff linked to a practice is a customer's: true when that just became known.</summary>
    public static bool TicketCustomerChecked(this ChatProfile p, SupportTicket ticket)
    {
        if (p.Customer || ticket.PracticeId is not { } practice || practice == Guid.Empty) return false;
        p.Customer = true;
        return true;
    }
}

/// <summary>
/// Turns a qualifying website chat into a lead (D4): it has contact details (always: the chat asks for an email) and is a
/// sales enquiry, names a practice, or is interest in a practice type that's coming soon. Never for an existing
/// customer's chat. Once linked, what the chat learns keeps the lead up to date and re-scores it.
/// </summary>
public static class ChatLeadLink
{
    public static async Task SyncAsync(BackOfficeDbContext db, IConfiguration config, AuditLog audit, ChatProfile p,
        SupportTicket ticket, SupportChatSession session, DateTime now, CancellationToken ct)
    {
        if (!ChatIntelligenceSettings.Leads(config) || p.Customer || p.ClearedUtc is not null) return;
        if (string.IsNullOrWhiteSpace(session.VisitorEmail) && p.Phone is null) return;
        if (!(p.SalesEnquiry || p.PracticeName is not null || p.InterestRecorded || p.BookingClicked)) return;

        var web = p.WebSessionId is { } sid ? await db.Set<WebSession>().FirstOrDefaultAsync(s => s.Id == sid, ct) : null;
        var type = PracticeTypes.Find(p.PracticeType);
        Lead? lead = p.LeadId is { } id ? await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct) : null;
        var isNew = lead is null;
        if (lead is null)
        {
            var touch = web is null ? null : new LeadTouchRequest(web.LandingPath,
                web.ReferrerHost is null ? null : "https://" + web.ReferrerHost, web.UtmSource, web.UtmMedium, web.UtmCampaign,
                web.UtmTerm, web.UtmContent, "Visit that led to a website chat");
            lead = await MarketingEndpoints.RecordWebsiteChatLeadAsync(db, audit, new ChatLeadInput(
                p.PracticeName, session.VisitorName ?? "Website visitor", session.VisitorEmail ?? "", p.Phone, type?.Specialty,
                SizeFor(p.PractitionerCount), p.CurrentSoftware, ticket.NumberText,
                type is not null && p.InterestRecorded ? $"Interested in Kavanii for {type.Plural} (coming soon)." : null), touch, now, ct);
            p.LeadId = lead.Id;
            p.LeadLinkedUtc = now;
        }

        // Fill what the lead doesn't have yet, and the chat signals.
        if (p.PracticeName is not null && lead.PracticeName.EndsWith("(website chat)", StringComparison.Ordinal))
            lead.PracticeName = p.PracticeName;
        lead.Specialty ??= type?.Specialty;
        lead.PracticeType ??= type?.Key;
        lead.SizeEstimate ??= SizeFor(p.PractitionerCount);
        lead.PractitionerCount ??= p.PractitionerCount;
        lead.LocationCount ??= p.LocationCount;
        lead.CurrentSoftware ??= p.CurrentSoftware;
        if (lead.ContactPhone is null && p.Phone is not null)
        {
            lead.ContactPhone = p.Phone;
            lead.PhoneDigits = Customers.PhoneNumbers.Normalise(p.Phone);
        }
        lead.ChatMigration |= p.MigrationAsked;
        lead.ChatPricingQuestion |= p.PricingAsked;
        lead.ChatPracticeDetails |= p.PracticeType is not null && (p.PractitionerCount is not null || p.CurrentSoftware is not null);
        lead.ChatContactDetails |= p.Phone is not null || ChatSignals.BusinessEmail(session.VisitorEmail);
        if (web is not null)
        {
            lead.WebPricingVisit |= web.PricingViews > 0;
            lead.WebReturning |= web.Returning;
            web.LeadId ??= lead.Id;
            if (web.VisitorId is { } visitorId &&
                await db.Set<WebVisitor>().FirstOrDefaultAsync(v => v.Id == visitorId, ct) is { } visitor)
                visitor.LeadId ??= lead.Id;
        }
        ApplyConsent(lead, p);
        if ((p.DemoAsked || p.BookingClicked) && lead.IntentDemoRequests == 0)
            MarketingEndpoints.RecordSignalFromChat(db, lead, IntentSignals.DemoRequest,
                p.BookingClicked ? "clicked the booking link in the website chat" : "asked for a demo in the website chat", now);
        if (isNew)
            db.Set<LeadEvent>().Add(new LeadEvent
            {
                LeadId = lead.Id, Kind = LeadEventKinds.Chat, Code = ticket.NumberText, CreatedBy = MarketingEndpoints.WebsiteChatBy,
                OccurredUtc = now, Detail = LeadQualification.Cut(Describe(p), 1000),
            });
        lead.UpdatedUtc = now;
        await MarketingEndpoints.RescoreLeadAsync(db, lead, ct);
        await db.SaveChangesAsync(ct);
    }

    public static void ApplyConsent(Lead lead, ChatProfile p)
    {
        if (p.EmailConsent && !lead.EmailConsent)
        {
            lead.EmailConsent = true;
            lead.EmailConsentUtc = p.ConsentUtc;
            lead.EmailConsentSource = "website chat";
        }
        if (p.SmsConsent && p.Mobile is not null && !lead.SmsConsent)
        {
            lead.SmsConsent = true;
            lead.SmsConsentUtc = p.ConsentUtc;
            lead.SmsConsentSource = "website chat";
            if (lead.ContactPhone is null)
            {
                lead.ContactPhone = p.Mobile;
                lead.PhoneDigits = Customers.PhoneNumbers.Normalise(p.Mobile);
            }
        }
    }

    public static string? SizeFor(int? practitioners) => practitioners switch
    {
        null => null,
        1 => LeadSizes.Solo,
        <= 5 => LeadSizes.Small,
        <= 15 => LeadSizes.Medium,
        _ => LeadSizes.Large,
    };

    /// <summary>What the chat told us, in one line for the lead's history (never the transcript).</summary>
    public static string Describe(ChatProfile p)
    {
        var parts = new List<string>();
        if (PracticeTypes.Find(p.PracticeType) is { } t) parts.Add(t.Label);
        if (p.PractitionerCount is { } n) parts.Add(n == 1 ? "solo" : $"{n} practitioners");
        if (p.LocationCount is { } l and > 1) parts.Add($"{l} locations");
        if (p.CurrentSoftware is { } s) parts.Add($"uses {s}");
        if (p.FeatureList.Any()) parts.Add("asked about " + string.Join(", ", p.FeatureList.Select(ChatSignals.FeatureLabel)).ToLowerInvariant());
        if (p.PainList.Any()) parts.Add("pain points: " + string.Join(", ", p.PainList.Select(ChatSignals.PainLabel)).ToLowerInvariant());
        if (p.PricingAsked) parts.Add("asked about pricing");
        if (p.MigrationAsked) parts.Add("asked about moving their data");
        if (p.Timeframe is { } tf) parts.Add($"timing: {tf}");
        return parts.Count == 0 ? "Chatted on the website." : "Website chat: " + string.Join("; ", parts) + ".";
    }

    /// <summary>The visitor clicked the booking link: a demo request on their lead, or noted on the chat until there is one.</summary>
    public static async Task BookingClickedAsync(BackOfficeDbContext db, IConfiguration config, WebSession session, DateTime now,
        CancellationToken ct)
    {
        if (session.ChatId is { } chatId &&
            await db.Set<ChatProfile>().FirstOrDefaultAsync(p => p.ChatId == chatId, ct) is { } profile)
        {
            profile.BookingClicked = true;
            profile.SalesEnquiry = true;
            profile.UpdatedUtc = now;
        }
        if (session.LeadId is { } leadId && await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == leadId, ct) is { } lead)
        {
            await MarketingEndpoints.RecordKavaniiSignalAsync(db, lead, IntentSignals.DemoRequest,
                "clicked the booking link on the website", now, ct);
            return;
        }
        await db.SaveChangesAsync(ct);
    }
}
