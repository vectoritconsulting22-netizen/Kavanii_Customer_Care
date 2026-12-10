using System.Text;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Visitors;

public sealed record ChatInsightsResult(int Analysed, int AiSummaries, int LeadsLinked, int AlertsEmailed, int AlertsCleared);

/// <summary>
/// Every 15 minutes: each website chat that has ended (or gone quiet for 30 minutes) gets its end-of-chat summary: the
/// outcome (sales lead, interest, customer, support, browsing), what they wanted, objections, and anything sales missed.
/// Clinical details are removed first, and customers' chats are only counted. The rules write the summary when AI isn't
/// connected; with AI (OpenAI by default, see AiPurposes.WebsiteVisitorChat) it's written by the model. Then hot-lead alerts are emailed.
/// </summary>
public sealed class ChatInsightsJob(BackOfficeDbContext db, IConfiguration config, IAiClient ai, IAiFeatures features,
    IEmailSender email, AuditLog audit, TimeProvider clock, ILogger<ChatInsightsJob> log)
{
    public static readonly TimeSpan QuietAfter = TimeSpan.FromMinutes(30);
    public const int BatchSize = 25;
    public const int MaxTranscriptChars = 6000;

    public async Task<ChatInsightsResult> RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var quiet = now - QuietAfter;
        var since = now.AddDays(-7);
        var due = await (from s in db.Set<SupportChatSession>().AsNoTracking()
                         join c in db.SupportChats.AsNoTracking() on s.ChatId equals c.Id
                         join p in db.Set<ChatProfile>().AsNoTracking() on s.ChatId equals p.ChatId into pj
                         from p in pj.DefaultIfEmpty()
                         where s.Channel == ChatChannels.Web && c.StartedUtc >= since &&
                               (c.State == ChatStates.Ended || c.UpdatedUtc < quiet) &&
                               (p == null || (p.AnalysedUtc == null && p.ClearedUtc == null))
                         orderby c.StartedUtc
                         select s.ChatId).Take(BatchSize).ToListAsync(ct);
        int analysed = 0, aiCount = 0, linked = 0;
        foreach (var chatId in due)
        {
            try
            {
                var (ai, lead) = await AnalyseAsync(chatId, now, ct);
                analysed++;
                if (ai) aiCount++;
                if (lead) linked++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Couldn't summarise website chat {ChatId}", chatId);
                db.ChangeTracker.Clear();
            }
        }
        var (emailed, cleared) = await HotAlerts.RunAsync(db, email, config, now, ct);
        return new ChatInsightsResult(analysed, aiCount, linked, emailed, cleared);
    }

    /// <summary>Summarises one chat. Returns whether AI wrote it and whether a lead was made or updated.</summary>
    public async Task<(bool Ai, bool Lead)> AnalyseAsync(Guid chatId, DateTime now, CancellationToken ct)
    {
        var session = await db.Set<SupportChatSession>().FirstAsync(s => s.ChatId == chatId, ct);
        var chat = await db.SupportChats.FirstAsync(c => c.Id == chatId, ct);
        var ticket = await db.SupportTickets.FirstAsync(t => t.Id == chat.TicketId, ct);
        var profile = await ChatQualifier.ProfileAsync(db, chat, ticket, now, ct);
        var messages = await db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == ticket.Id && m.Visibility == MessageVisibility.Public)
            .OrderBy(m => m.Id).Select(m => new { m.From, m.Text }).ToListAsync(ct);

        // Catch up on anything the live reading missed (a chat from before this arrived, or a message the qualifier skipped).
        foreach (var m in messages.Where(m => m.From == MessageFrom.Customer))
        {
            if (ClinicalText.Looks(m.Text)) continue;
            ChatQualifier.Apply(profile, ChatSignals.Read(ClinicalText.ForMarketing(m.Text, out _)), ticket, now);
        }
        profile.TicketCustomerChecked(ticket);
        await ChatQualifier.CheckCustomerAsync(db, profile, session, ct);

        var personJoined = chat.AgentId is not null;
        profile.Outcome = OutcomeFor(profile);
        if (profile.Customer)
        {
            // Existing customers' chats are support: counted, never summarised for marketing.
            profile.Summary = null;
            profile.AnalysedUtc = now;
            await db.SaveChangesAsync(ct);
            return (false, false);
        }

        var transcript = Transcript(messages.Select(m => (m.From, m.Text)), out var removed);
        profile.ClinicalMessages = Math.Max(profile.ClinicalMessages, removed);
        var usedAi = false;
        if (ChatIntelligenceSettings.Insights(config) &&
            features.IsAvailable(ChatIntelligencePurposes.Insights, customerSensitive: true) && transcript.Length > 0 &&
            await SummariseAsync(transcript, profile, ct) is { } summary)
        {
            profile.Summary = Cut(summary.Summary, 1000);
            profile.Sentiment = summary.Sentiment is "positive" or "neutral" or "negative" ? summary.Sentiment : null;
            profile.Objections = Cut(string.Join("; ", (summary.Objections ?? []).Where(o => !string.IsNullOrWhiteSpace(o)).Take(5)), 500);
            profile.MissedOpportunity = Cut(summary.MissedOpportunity, 300) ?? RuleMissed(profile, personJoined);
            profile.NextStep = Cut(summary.NextStep, 300) ?? RuleNextStep(profile);
            profile.AiSummary = true;
            usedAi = true;
        }
        else
        {
            profile.Summary = ChatLeadLink.Describe(profile);
            profile.MissedOpportunity = RuleMissed(profile, personJoined);
            profile.NextStep = RuleNextStep(profile);
            profile.AiSummary = false;
        }
        if (string.IsNullOrEmpty(profile.Objections)) profile.Objections = null;
        // Never keep anything clinical the model might have repeated.
        if (ClinicalText.Looks(profile.Summary)) profile.Summary = ChatLeadLink.Describe(profile);
        profile.AnalysedUtc = now;
        profile.UpdatedUtc = now;

        if (profile.WebSessionId is { } sid && await db.Set<WebSession>().FirstOrDefaultAsync(s => s.Id == sid, ct) is { } web)
            web.PracticeType ??= profile.PracticeType;
        await db.SaveChangesAsync(ct);

        var hadLead = profile.LeadId is not null;
        await ChatLeadLink.SyncAsync(db, config, audit, profile, ticket, session, now, ct);
        if (profile.LeadId is { } leadId)
        {
            db.Set<LeadEvent>().Add(new LeadEvent
            {
                LeadId = leadId, Kind = LeadEventKinds.Chat, Code = ticket.NumberText, CreatedBy = MarketingEndpoints.WebsiteChatBy,
                OccurredUtc = now,
                Detail = Cut($"Chat summary{(profile.AiSummary ? " (AI)" : "")}: {profile.Summary}" +
                             (profile.NextStep is { } next ? $" Next: {next}" : ""), 1000),
            });
            await db.SaveChangesAsync(ct);
        }
        return (usedAi, profile.LeadId is not null && !hadLead);
    }

    public static string OutcomeFor(ChatProfile p) =>
        p.Customer ? ChatOutcomes.Customer
        : p.InterestRecorded ? ChatOutcomes.Interest
        : p.SalesEnquiry || p.LeadId is not null ? ChatOutcomes.Lead
        : p.PracticeType is null && !p.FeatureList.Any() ? ChatOutcomes.Support
        : ChatOutcomes.Browsing;

    public static string? RuleMissed(ChatProfile p, bool personJoined)
    {
        if (!p.SalesEnquiry || p.Customer) return null;
        if (!personJoined && !p.BookingClicked) return "Nobody from sales joined and no call was booked.";
        if (p.PricingAsked && p.LeadId is null) return "Asked about pricing but left no way to follow up.";
        return null;
    }

    public static string? RuleNextStep(ChatProfile p) => p switch
    {
        { Customer: true } => null,
        { InterestRecorded: true } => "Add to the waitlist for their practice type; tell them when it's ready.",
        { DemoAsked: true } or { BookingClicked: true } => "Confirm the demo time and prepare for their practice type.",
        { MigrationAsked: true } => "Call about moving their data across from their current software.",
        { PricingAsked: true } => "Send pricing for their practice size and offer a demo.",
        { SalesEnquiry: true } => "Reply by email today and offer a demo.",
        _ => null,
    };

    /// <summary>The chat as "Visitor:" and "Kavanii:" lines, clinical details removed, newest kept when it's long.</summary>
    public static string Transcript(IEnumerable<(string From, string Text)> messages, out int removed)
    {
        removed = 0;
        var lines = new List<string>();
        foreach (var (from, text) in messages)
        {
            var clean = ClinicalText.ForMarketing(text, out var r);
            removed += r;
            if (clean.Length == 0) continue;
            lines.Add($"{(from == MessageFrom.Customer ? "Visitor" : "Kavanii")}: {(clean.Length > 800 ? clean[..800] : clean)}");
        }
        var sb = new StringBuilder();
        for (var i = lines.Count - 1; i >= 0 && sb.Length + lines[i].Length < MaxTranscriptChars; i--)
            sb.Insert(0, lines[i] + "\n");
        return sb.ToString().Trim();
    }

    private sealed record AiSummary(string? Summary, string? Sentiment, List<string>? Objections, string? MissedOpportunity,
        string? NextStep);

    private const string SummarySchema =
        """{"type":"object","properties":{"summary":{"type":"string"},"sentiment":{"type":"string","enum":["positive","neutral","negative"]},"objections":{"type":"array","items":{"type":"string"}},"missedOpportunity":{"type":["string","null"]},"nextStep":{"type":["string","null"]}},"required":["summary","sentiment","objections","missedOpportunity","nextStep"],"additionalProperties":false}""";

    private async Task<AiSummary?> SummariseAsync(string transcript, ChatProfile p, CancellationToken ct)
    {
        var system =
            "You summarise a chat on Kavanii's website for Kavanii's sales and marketing team. Kavanii is practice " +
            "management software for Australian allied health practices (general practice and medical specialists are " +
            "coming soon). Write in plain Australian English. Never include anything about patients, health or " +
            "treatment, and never personal details (names, emails, phone numbers). Summary: up to 3 sentences on what " +
            "the visitor wanted and where it ended. Objections: their concerns about Kavanii (price, features, " +
            "moving data...), short phrases. missedOpportunity: one sentence if Kavanii could have done better for a " +
            "sale, else null. nextStep: one sentence for sales, or null for support questions. Answer as JSON only.";
        var facts = ChatLeadLink.Describe(p);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var result = await ai.CompleteAsync(new AiRequest(ChatIntelligencePurposes.Insights, system,
                [new AiMessage("user", $"What the rules found: {facts}\n\nChat:\n{transcript}")], MaxTokens: 700,
                CustomerSensitive: true, JsonSchema: SummarySchema), timeout.Token);
            return ChatQualifier.AiJsonRead<AiSummary>(result) is { Summary.Length: > 0 } s ? s : null;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogInformation("The chat summary fell back to the rules: {Error}", e.Message);
            return null;
        }
    }

    private static string? Cut(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];
}

/// <summary>
/// Hot-lead alerts (D5): an in-app item (the command centre and the sales task made when the lead turned hot) and an
/// email to the lead's owner, or to everyone in Sales when it has no owner. No SMS. An alert clears once someone
/// contacts the lead or it closes.
/// </summary>
public static class HotAlerts
{
    public static async Task<(int Emailed, int Cleared)> RunAsync(BackOfficeDbContext db, IEmailSender email,
        IConfiguration config, DateTime now, CancellationToken ct)
    {
        // Clear alerts that have been acted on.
        var open = await db.Set<LeadHotAlert>().Where(a => a.ClearedUtc == null).ToListAsync(ct);
        var leadIds = open.Select(a => a.LeadId).Distinct().ToList();
        var leads = await db.Set<Lead>().Where(l => leadIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var cleared = 0;
        foreach (var a in open)
        {
            if (!leads.TryGetValue(a.LeadId, out var lead) || lead.LastContactedUtc > a.CreatedUtc ||
                PipelineRules.Closed.Contains(lead.Status) || lead.Band != LeadBands.Hot || a.CreatedUtc < now.AddDays(-30))
            {
                a.ClearedUtc = now;
                cleared++;
            }
        }

        var toSend = open.Where(a => a.ClearedUtc is null && a.EmailedUtc is null).ToList();
        var emailed = 0;
        if (toSend.Count > 0)
        {
            var staff = await db.StaffUsers.AsNoTracking().Where(s => s.IsActive)
                .Select(s => new { s.Id, s.Email, s.Name, s.Role }).ToListAsync(ct);
            var sales = staff.Where(s => s.Role == StaffRole.Sales).Take(10).ToList();
            var baseUrl = config[WebsiteChat.PublicUrlKey]?.Trim().TrimEnd('/');
            foreach (var a in toSend)
            {
                var lead = leads[a.LeadId];
                var to = a.OwnerId is { } owner && staff.FirstOrDefault(s => s.Id == owner) is { } o ? [o] : sales;
                foreach (var person in to.Where(p => p.Email.Contains('@')))
                {
                    await email.SendAsync(new OutboundEmail(person.Email, person.Name,
                        $"Hot lead: {lead.PracticeName} (score {lead.Score})",
                        $"{lead.PracticeName} has just become a hot lead (score {lead.Score}).\n\n" +
                        Reasons(lead) +
                        "\nThere's a task for this in Sales. Please contact them today." +
                        (baseUrl is null ? "" : $"\n\n{baseUrl}/#/marketing/leads/{lead.Id}"),
                        $"<hot-lead-{a.Id:N}@backoffice>", null), ct);
                }
                a.EmailedUtc = now;
                emailed++;
            }
        }
        await db.SaveChangesAsync(ct);
        return (emailed, cleared);
    }

    private static string Reasons(Lead lead)
    {
        try
        {
            var reasons = System.Text.Json.JsonSerializer.Deserialize<List<ScoreReason>>(lead.ScoreReasons ?? "[]",
                MarketingJobs.JsonOptions) ?? [];
            return reasons.Count == 0 ? "" : "Why:\n" + string.Join("\n", reasons.OrderByDescending(r => r.Points).Take(6)
                .Select(r => $"- {r.Label} (+{r.Points})")) + "\n";
        }
        catch (System.Text.Json.JsonException) { return ""; }
    }
}

/// <summary>Retention and "forget this person" for website chats (D3, Privacy Act APP 11 and 12-13).</summary>
public static class ChatRetention
{
    public const string RemovedText = "[removed: retention period ended]";

    /// <summary>
    /// Website chats older than the cut-off that never became a lead and aren't linked to a customer: the visitor's name,
    /// email and messages are removed from the ticket, and the chat's facts are cleared (its counts stay on the dashboard).
    /// </summary>
    public static async Task<int> ClearUnlinkedAsync(BackOfficeDbContext db, DateTime cutoff, DateTime now, CancellationToken ct)
    {
        var chats = await (from s in db.Set<SupportChatSession>()
                           join t in db.SupportTickets on s.TicketId equals t.Id
                           join p in db.Set<ChatProfile>() on s.ChatId equals p.ChatId into pj
                           from p in pj.DefaultIfEmpty()
                           where s.Channel == ChatChannels.Web && s.CreatedUtc < cutoff && t.PracticeId == null &&
                                 (p == null || (p.LeadId == null && p.ClearedUtc == null)) &&
                                 (s.VisitorEmail != null || (p != null && p.ClearedUtc == null))
                           select s.ChatId).Take(500).ToListAsync(ct);
        foreach (var chatId in chats) await ClearChatAsync(db, chatId, now, ct);
        return chats.Count;
    }

    /// <summary>Removes the visitor's details and messages from one website chat and clears what was learned from it.</summary>
    public static async Task ClearChatAsync(BackOfficeDbContext db, Guid chatId, DateTime now, CancellationToken ct)
    {
        var session = await db.Set<SupportChatSession>().FirstOrDefaultAsync(s => s.ChatId == chatId, ct);
        if (session is null) return;
        session.VisitorName = null;
        session.VisitorEmail = null;
        var ticket = await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == session.TicketId, ct);
        if (ticket is not null)
        {
            ticket.RequesterName = "Website visitor";
            ticket.RequesterEmail = null;
            ticket.Phone = null;
            ticket.CsatComment = null;
            await db.SupportMessages.Where(m => m.TicketId == ticket.Id && m.From == MessageFrom.Customer)
                .ExecuteUpdateAsync(u => u.SetProperty(m => m.Text, RemovedText).SetProperty(m => m.AuthorName, "Website visitor"), ct);
        }
        var profile = await db.Set<ChatProfile>().FirstOrDefaultAsync(p => p.ChatId == chatId, ct);
        if (profile is not null)
        {
            profile.PracticeName = null;
            profile.Phone = null;
            profile.Mobile = null;
            profile.Summary = null;
            profile.Objections = null;
            profile.MissedOpportunity = null;
            profile.NextStep = null;
            profile.ClearedUtc = now;
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// "Forget this person": every website chat with this email has its details and messages removed, and the visits
    /// linked to those chats (and any remembered visitor) are deleted. Leads are left for staff to delete from Leads, as
    /// a lead may hold more than the website gave us. Returns what was done.
    /// </summary>
    public static async Task<ForgetResult> ForgetAsync(BackOfficeDbContext db, string email, DateTime now, CancellationToken ct)
    {
        var e = email.Trim().ToLowerInvariant();
        var chatIds = await db.Set<SupportChatSession>().Where(s => s.Channel == ChatChannels.Web && s.VisitorEmail == e)
            .Select(s => s.ChatId).ToListAsync(ct);
        foreach (var id in chatIds) await ClearChatAsync(db, id, now, ct);
        var sessions = await db.Set<WebSession>().Where(s => s.ChatId != null && chatIds.Contains(s.ChatId.Value)).ToListAsync(ct);
        var visitorIds = sessions.Where(s => s.VisitorId != null).Select(s => s.VisitorId!.Value).Distinct().ToList();
        var sessionIds = sessions.Select(s => s.Id).ToList();
        if (visitorIds.Count > 0)
        {
            var visitorSessions = await db.Set<WebSession>().Where(s => s.VisitorId != null && visitorIds.Contains(s.VisitorId.Value))
                .Select(s => s.Id).ToListAsync(ct);
            sessionIds = sessionIds.Union(visitorSessions).ToList();
        }
        await db.Set<WebEvent>().Where(x => sessionIds.Contains(x.SessionId)).ExecuteDeleteAsync(ct);
        var visits = await db.Set<WebSession>().Where(s => sessionIds.Contains(s.Id)).ExecuteDeleteAsync(ct);
        var visitors = await db.Set<WebVisitor>().Where(v => visitorIds.Contains(v.Id)).ExecuteDeleteAsync(ct);
        var leads = await db.Set<Lead>().AsNoTracking().Where(l => l.ContactEmail == e).Select(l => l.Id).ToListAsync(ct);
        return new ForgetResult(chatIds.Count, visits, visitors, leads);
    }
}

public sealed record ForgetResult(int Chats, int Visits, int Visitors, IReadOnlyList<Guid> LeadIds);

/// <summary>What the command centre suggests from the website and its chats: hot leads, missed chances, and themes.</summary>
public static class ChatIntelligenceCandidates
{
    public const string HotLeadSource = "hot-lead";
    public const string WebsiteChatSource = "website-chat";

    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var list = new List<RecommendationCandidate>();
        var alerts = await (from a in db.Set<LeadHotAlert>().AsNoTracking()
                            join l in db.Set<Lead>().AsNoTracking() on a.LeadId equals l.Id
                            where a.ClearedUtc == null
                            orderby a.CreatedUtc
                            select new { AlertId = a.Id, a.CreatedUtc, LeadId = l.Id, l.PracticeName, l.Score }).Take(10).ToListAsync(ct);
        foreach (var a in alerts)
            list.Add(new(HotLeadSource, $"hot-lead:{a.AlertId}", "sales", $"Contact {a.PracticeName} today (hot lead)",
                $"Their score reached {a.Score}, in the hot band.", $"Hot since {a.CreatedUtc:d MMM yyyy, h:mm tt} UTC.",
                RecommendationImpacts.High, "none", false, false, $"#/marketing/leads/{a.LeadId}",
                Urgency: Math.Min(20, 5 + (int)(now - a.CreatedUtc).TotalHours / 6)));

        var week = now.AddDays(-7);
        var weekKey = $"{now:yyyy}-w{System.Globalization.ISOWeek.GetWeekOfYear(now):00}";
        var profiles = await db.Set<ChatProfile>().AsNoTracking()
            .Where(p => p.CreatedUtc >= week && p.ClearedUtc == null && !p.Customer)
            .Select(p => new { p.MissedOpportunity, p.Features, p.CurrentSoftware, p.PracticeType, p.InterestRecorded, p.Pains })
            .ToListAsync(ct);
        var missed = profiles.Count(p => p.MissedOpportunity != null);
        if (missed >= 2)
            list.Add(new(WebsiteChatSource, $"website-chat:missed:{weekKey}", "sales",
                $"Review {missed} website chats where a sale may have been missed",
                "Sales enquiries this week where nobody joined, nothing was booked or pricing went unanswered.",
                "Marketing → Website and chat → Missed opportunities.", RecommendationImpacts.High, "none", false, false,
                "#/marketing/web-insights", Urgency: Math.Min(15, missed * 2)));

        var feature = profiles.SelectMany(p => ChatProfile.Split(p.Features)).GroupBy(f => f)
            .OrderByDescending(g => g.Count()).FirstOrDefault();
        if (feature is { } f && f.Count() >= 3)
            list.Add(new(WebsiteChatSource, $"website-chat:feature:{f.Key}:{weekKey}", "content",
                $"Write about {ChatSignals.FeatureLabel(f.Key).ToLowerInvariant()}: {f.Count()} chats asked this week",
                "Visitors keep asking about it; a page or article answers them before they need to chat.",
                null, RecommendationImpacts.Medium, "low", false, true, "#/marketing/web-insights"));

        var competitor = profiles.Where(p => p.CurrentSoftware != null && p.CurrentSoftware != "Paper or spreadsheets")
            .GroupBy(p => p.CurrentSoftware!).OrderByDescending(g => g.Count()).FirstOrDefault();
        if (competitor is { } c && c.Count() >= 3)
            list.Add(new(WebsiteChatSource, $"website-chat:competitor:{c.Key.ToLowerInvariant()}:{weekKey}", "content",
                $"Publish a \"moving from {c.Key}\" guide: {c.Count()} chats this week use it",
                "Practices on this software are looking around; a switching guide answers the moving-data question.",
                null, RecommendationImpacts.Medium, "low", false, true, "#/marketing/web-insights"));

        foreach (var group in profiles.Where(p => p.InterestRecorded && p.PracticeType != null).GroupBy(p => p.PracticeType!)
                     .Where(g => g.Count() >= 3))
            list.Add(new(WebsiteChatSource, $"website-chat:interest:{group.Key}:{weekKey}", "product",
                $"{group.Count()} {PracticeTypes.Find(group.Key)?.Plural ?? group.Key} asked about Kavanii this week",
                "This practice type is coming soon. Keep them warm with a waitlist email, and tell the product team.",
                null, RecommendationImpacts.Medium, "low", false, true, "#/marketing/web-insights"));
        return list;
    }
}
