using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Knowledge;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>What the customer wrote, and how far the assistant has got.</summary>
/// <param name="AnswersGiven">Articles the assistant has already offered in this chat.</param>
/// <param name="WebsiteVisitor">An anonymous website visitor (public articles only) rather than a signed-in Kavanii user.</param>
/// <param name="History">Website chats: the earlier messages, oldest first (not including <paramref name="Text"/>).</param>
public sealed record ChatAgentRequest(string Text, int AnswersGiven, bool WebsiteVisitor, IReadOnlyList<ChatTurn>? History = null)
{
    public IReadOnlyList<ChatTurn> Turns => History ?? [];
}

/// <summary>
/// The assistant's move: say <see cref="Text"/> (offering <see cref="ArticleId"/> when set), or hand the chat to a person
/// (<see cref="HandOver"/>, with <see cref="Reason"/> for staff; <see cref="Text"/> null = the standard hand-over words).
/// <see cref="Sales"/>: the customer wants sales (a demo, prices for a new practice, signing up): an online salesperson
/// gets the chat, else the customer is offered the booking link.
/// <see cref="Lead"/>: a buying signal (prices, the trial): the chat becomes a sales enquiry while the assistant keeps it.
/// <see cref="Unanswered"/>: the assistant couldn't answer; staff get a note so the help articles can be improved.
/// <see cref="Final"/>: a fixed rule decided it (a greeting, a safety rule): the AI isn't asked.
/// </summary>
public sealed record ChatAgentDecision(bool HandOver, string? Text, string? Reason, Guid? ArticleId, string? ArticleTitle,
    bool Sales = false, bool Lead = false, bool Unanswered = false, bool Final = false);

/// <summary>A published, AI-usable article that fits the question.</summary>
public sealed record ArticleMatch(Guid Id, string Title, string Slug, string? Summary, string? Url, int Score);

/// <summary>
/// The first line of chat. Implementations answer only from published knowledge base articles their owners have allowed
/// for AI, say plainly that they're automated, never invent features, and never deal with billing changes or patient
/// information: those, a request for a person, or anything they can't answer confidently go to a person.
/// </summary>
public interface IChatAgent
{
    Task<ChatAgentDecision> RespondAsync(ChatAgentRequest request, CancellationToken ct);

    /// <summary>The best article for a question, for the staff "AI draft" suggestion. Null when nothing fits well.</summary>
    Task<ArticleMatch?> FindArticleAsync(string text, bool websiteVisitor, CancellationToken ct);
}

/// <summary>
/// A deterministic assistant (no external AI): keyword matching against published, AI-usable articles. Website visitors
/// get public articles only; Kavanii users get public and customer articles. It offers one article; any reply after that
/// other than a thank-you goes to a person.
/// </summary>
public sealed partial class KnowledgeChatAgent(BackOfficeDbContext db, string? articleBaseUrl = null) : IChatAgent
{
    public const string Intro = "I'm Kavanii's assistant (automated).";

    /// <summary>A match needs at least this score (title word 3, tag 2, body or summary 1) and a title or tag hit.</summary>
    public const int ConfidentScore = 5;

    private static readonly string[] NeverKinds = [KbKinds.InternalProcedure, KbKinds.Sales];

    public async Task<ChatAgentDecision> RespondAsync(ChatAgentRequest request, CancellationToken ct)
    {
        if (request.WebsiteVisitor) return await WebsiteAsync(request, ct);
        var text = request.Text ?? "";
        // Sales first, so "can I talk to someone in sales" goes to sales rather than support. Website visitors asking about
        // prices or plans aren't customers yet, so that's sales too; signed-in customers asking about their plan is billing.
        var patient = text.Contains(PatientDataMask.Replacement, StringComparison.Ordinal) || PatientWords().IsMatch(text);
        if (!patient &&
            (SalesWords().IsMatch(text) || (request.WebsiteVisitor && BillingWords().IsMatch(text) && !AccountWords().IsMatch(text))))
            return new(true, null, ChatAssistant.SalesReason, null, null, Sales: true);
        if (WantsPerson().IsMatch(text))
            return new(true, null, ChatAssistant.AskedForPerson, null, null);
        if (patient)
            return new(true,
                $"{Intro} I can't help with anything about a patient, so I'm passing this chat to a person from Kavanii " +
                "support. Please don't share patient details here.",
                "Mentions patient information.", null, null);
        if (BillingWords().IsMatch(text))
            return new(true,
                $"{Intro} Questions about plans, payments or changes to your account need a person, so I'm passing this " +
                "chat to someone from Kavanii support. They'll see everything you've written.",
                "Billing or account question.", null, null);

        if (request.AnswersGiven > 0)
            return Thanks().IsMatch(text) && text.Length <= 120
                ? new(false, "Glad that helped. You can end the chat now, or ask to talk to a person if there's anything else.",
                    null, null, null)
                : new(true, null, "The article offered didn't answer it.", null, null);

        var match = await FindArticleAsync(text, request.WebsiteVisitor, ct);
        if (match is null) return new(true, null, "No confident match in the knowledge base.", null, null);
        return new(false, $"{Intro} {ArticleReply(match)}", null, match.Id, match.Title);
    }

    private static string ArticleReply(ArticleMatch match) =>
        $"This article should help:\n\n\"{match.Title}\"" +
        (match.Summary is { Length: > 0 } s ? $"\n{s}" : "") +
        (match.Url is { } url ? $"\n{url}" : "") +
        "\n\nDid that answer your question? If not, reply here or choose \"Talk to a person\" and someone from " +
        "Kavanii will pick up this chat.";

    /// <summary>
    /// A website visitor: the fixed conversation rules (<see cref="WebsiteChatRules"/>), then a help article, then the
    /// approved topic answer, then a request to rephrase. A website chat is never handed over just because a question wasn't matched the first time.
    /// </summary>
    private async Task<ChatAgentDecision> WebsiteAsync(ChatAgentRequest request, CancellationToken ct)
    {
        var text = request.Text ?? "";
        // Greetings, safety and sales rules and specific answers (prices, cancelling, Medicare...) decide outright; a help
        // article that fits beats a broad overview answer (appointments, notes, locations...).
        var rule = WebsiteChatRules.Respond(text, request.Turns);
        if (rule is not null && (rule.Final || !WebsiteChatRules.IsOverview(rule))) return rule;
        if (await FindArticleAsync(text, true, ct) is { } match)
            return new(false, ArticleReply(match), null, match.Id, match.Title);
        return rule ?? WebsiteChatRules.NotUnderstood(request.Turns);
    }

    public async Task<ArticleMatch?> FindArticleAsync(string text, bool websiteVisitor, CancellationToken ct)
    {
        var words = Words(text).ToHashSet();
        if (words.Count == 0) return null;
        string[] audiences = websiteVisitor ? [KbAudiences.Public] : [KbAudiences.Public, KbAudiences.Customers];

        var rows = await (from a in db.Set<KbArticle>().AsNoTracking()
                          where a.UsableByAi && a.PublishedVersion != null && a.Status != KbStatuses.Archived &&
                                audiences.Contains(a.Audience) && !NeverKinds.Contains(a.Kind)
                          from v in db.Set<KbArticleVersion>().AsNoTracking()
                          where v.ArticleId == a.Id && v.Version == a.PublishedVersion
                          select new { Article = a, v.Title, v.Summary, v.Body })
            .Take(1000).ToListAsync(ct);

        ArticleMatch? best = null;
        foreach (var row in rows.Where(r => KnowledgeEndpoints.AiUsable(r.Article)))
        {
            var title = row.Article.PublishedTitle ?? row.Title;
            var titleWords = Words(title).ToHashSet();
            var tagWords = Words((row.Article.Tags ?? "").Replace(',', ' ')).ToHashSet();
            var bodyWords = Words((row.Summary ?? "") + " " + Cut(row.Body, 8000)).ToHashSet();
            var score = 0;
            var strong = false;
            foreach (var w in words)
            {
                if (titleWords.Contains(w)) { score += 3; strong = true; }
                else if (tagWords.Contains(w)) { score += 2; strong = true; }
                else if (bodyWords.Contains(w)) score += 1;
            }
            if (!strong || score < ConfidentScore) continue;
            if (best is not null && score <= best.Score) continue;
            var summary = row.Summary is { Length: > 0 } s ? s : Preview(row.Body);
            best = new ArticleMatch(row.Article.Id, title, row.Article.Slug, summary, UrlFor(row.Article), score);
        }
        return best;
    }

    private string? UrlFor(KbArticle a) =>
        !string.IsNullOrWhiteSpace(a.ExternalHelpUrl) ? a.ExternalHelpUrl
        : string.IsNullOrWhiteSpace(articleBaseUrl) ? null
        : articleBaseUrl.TrimEnd('/') + "/" + a.Slug;

    /// <summary>Lower-case words of three letters or more, without common words, with a plural "s" taken off.</summary>
    public static IEnumerable<string> Words(string? text)
    {
        foreach (Match m in WordShape().Matches((text ?? "").ToLowerInvariant()))
        {
            var w = m.Value;
            if (w.Length < 3 || StopWords.Contains(w)) continue;
            if (w.Length > 4 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal)) w = w[..^1];
            yield return w;
        }
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];

    private static string? Preview(string body)
    {
        var plain = MarkdownNoise().Replace(body, " ");
        plain = Spaces().Replace(plain, " ").Trim();
        if (plain.Length == 0) return null;
        return plain.Length <= 280 ? plain : plain[..280].TrimEnd() + "…";
    }

    private static readonly HashSet<string> StopWords =
    [
        "the", "and", "how", "can", "what", "does", "with", "for", "you", "your", "our", "this", "that", "there", "have",
        "has", "from", "into", "about", "when", "where", "why", "who", "will", "would", "could", "should", "not", "are",
        "was", "were", "get", "use", "using", "need", "want", "help", "please", "kavanii", "hello", "thanks", "thank",
        "any", "some", "way", "able", "know", "just", "also", "but", "then", "them", "they", "its", "it's", "i'm", "out",
        "all", "one", "make", "doe", "don't", "cant", "can't", "won't", "isn't", "here", "now", "too", "very", "much",
        "more", "than", "which", "while", "been", "being", "had", "did", "doing", "add", "new", "set", "see",
    ];

    [GeneratedRegex(@"[a-z0-9][a-z0-9']*", RegexOptions.CultureInvariant)]
    private static partial Regex WordShape();

    [GeneratedRegex(@"[#*_`>\[\]\(\)|]+", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownNoise();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\b(talk|speak|chat)\s+(to|with)\s+(a|an|someone|somebody|support|a\s+real)\b|\b(real\s+person|a\s+person|a\s+human|human\s+being|live\s+agent|an\s+agent|operator|someone\s+from\s+support|call\s+me|ring\s+me|phone\s+me)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WantsPerson();

    [GeneratedRegex(@"\b(patient'?s?\s+(name|details|record|records|notes|file|dob|address|phone)|date\s+of\s+birth|dob|medicare|ihi|diagnos\w*|clinical\s+notes?|treatment\s+notes?|health\s+(record|information|info))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PatientWords();

    [GeneratedRegex(@"\b(cancel\w*|refund\w*|downgrad\w*|upgrad\w*|discount\w*|pric(e|es|ing)|invoice\w*|charg(e|ed|es|ing)|billing|bill|payment\w*|pay|card\s+details|credit\s+card|subscription\w*|change\s+(my|our|the)\s+plan|plan\s+change)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BillingWords();

    [GeneratedRegex(@"\b(sales(\s*(person|people|team|rep\w*))?|salesperson|book\s+a\s+(\w+\s+)?(demo|call|meeting)|free\s+trial|(start|begin)\s+(a|my|the|your)\s+trial|(talk|speak|chat)\s+(to|with)\s+(our|your|the)\s+team|(a|see|get|want|request|organi[sz]e|schedule)\s+(a\s+)?demo|demonstration|sign(ing)?\s+up|get(ting)?\s+started\s+with|buy(ing)?\s+kavanii|purchas\w*|(a|get|send|need)\s+(a\s+)?quote|switch(ing)?\s+(to|over\s+to)\s+kavanii|mov(e|ing)\s+(to|over\s+to)\s+kavanii)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SalesWords();

    /// <summary>Words that mean an existing account (a refund, a card, an invoice): billing, even from the website.</summary>
    [GeneratedRegex(@"\b(refund\w*|cancel\w*|invoice\w*|charg(e|ed|es|ing)|card\s+details|credit\s+card|my\s+(account|plan|subscription|bill)|our\s+(account|plan|subscription|bill))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AccountWords();

    [GeneratedRegex(@"^\W*(thanks|thank\s+you|thx|ta|cheers|perfect|great|awesome|that\s+helped|that\s+worked|that's\s+it|sorted|all\s+good|got\s+it)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Thanks();
}

/// <summary>
/// Runs a chat's assistant: on each customer message while the assistant has the chat, it answers or hands over. A
/// hand-over keeps the whole transcript on the ticket, adds an internal note ("AI agent handed over: needs a person") and
/// puts the chat in the Waiting queue.
/// </summary>
public sealed class ChatAssistant(SupportDesk desk, IChatAgent agent)
{
    public const string Name = "Kavanii's assistant (automated)";
    public const string AskedForPerson = "Asked for a person.";
    public const string SalesReason = "Sales enquiry.";

    /// <summary>true = chats started in Kavanii also go to the assistant first. Default false (people only).</summary>
    public const string AiFirstKey = "Support:ChatAiFirst";

    /// <summary>Optional: where articles are published for customers, for example https://help.kavanii.com.au/articles.</summary>
    public const string ArticleBaseUrlKey = "Support:ArticleBaseUrl";

    public static bool AiFirstInKavanii(IConfiguration configuration) => configuration.GetValue(AiFirstKey, false);

    /// <summary>The agent to use: one registered as <see cref="IChatAgent"/>, else the knowledge base keyword agent.</summary>
    public static ChatAssistant For(HttpContext http, SupportDesk desk)
    {
        var configuration = http.RequestServices.GetRequiredService<IConfiguration>();
        return new ChatAssistant(desk,
            http.RequestServices.GetService<IChatAgent>() ?? new KnowledgeChatAgent(desk.Db, configuration[ArticleBaseUrlKey]));
    }

    public IChatAgent Agent => agent;

    /// <summary>The assistant's turn. True when what it said ends with a question (so nothing else asks one now).</summary>
    public async Task<bool> OnCustomerMessageAsync(SupportChat chat, SupportTicket ticket, SupportChatSession session, string text,
        CancellationToken ct)
    {
        if (session.Handler != ChatHandlers.Ai || chat.State != ChatStates.Waiting) return false;
        var web = session.Channel == ChatChannels.Web;
        var history = web ? await HistoryAsync(ticket, ct) : null;
        var decision = await agent.RespondAsync(new ChatAgentRequest(text, session.AiAnswers, web, history), ct);
        if (decision.Lead && !decision.HandOver) ticket.Tags = SalesChat.WithTag(ticket.Tags);
        if (decision.Unanswered)
            await desk.AddSystemMessageAsync(ticket,
                "Website chat question the assistant couldn't answer (a help article could cover it): \"" +
                (text.Length <= 300 ? text : text[..300] + "…") + "\"", false, ct);
        if (decision.Sales)
        {
            await ToSalesAsync(chat, ticket, session, decision.Reason ?? SalesReason, ct);
            return false;
        }
        if (decision.HandOver)
        {
            await HandOverAsync(chat, ticket, session, decision.Reason ?? "The assistant couldn't help.", decision.Text, ct);
            return false;
        }
        if (decision.ArticleId is not null) session.AiAnswers++;
        await desk.Db.SaveChangesAsync(ct);
        if (string.IsNullOrWhiteSpace(decision.Text)) return false;
        var say = decision.Text.Trim();
        // On the website the assistant says once, in its first reply, that it's automated.
        if (web && !say.Contains("(automated)", StringComparison.Ordinal) &&
            !(history ?? []).Any(t => t.Role == ChatTurn.Assistant))
            say = $"{KnowledgeChatAgent.Intro} {say}";
        await desk.AddAssistantMessageAsync(ticket, chat, say, ct);
        return say.TrimEnd().EndsWith('?');
    }

    /// <summary>The chat so far (the last 16 public messages, oldest first), without the message being answered.</summary>
    public async Task<List<ChatTurn>> HistoryAsync(SupportTicket ticket, CancellationToken ct)
    {
        var rows = await desk.Db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == ticket.Id && m.Visibility == MessageVisibility.Public)
            .OrderByDescending(m => m.Id).Take(17).Select(m => new { m.From, m.Channel, m.Text }).ToListAsync(ct);
        rows.Reverse();
        if (rows.Count > 0 && rows[^1].From == MessageFrom.Customer) rows.RemoveAt(rows.Count - 1);
        return rows.Select(m => m.From switch
            {
                MessageFrom.Customer => new ChatTurn(ChatTurn.Visitor, m.Text),
                MessageFrom.Support => new ChatTurn(ChatTurn.Staff, m.Text),
                _ when m.Channel == MessageChannels.Ai => new ChatTurn(ChatTurn.Assistant, m.Text),
                _ => null,
            })
            .Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Text)).Select(t => t!).TakeLast(16).ToList();
    }

    /// <summary>
    /// A sales enquiry. With a salesperson online (the least busy, if several), the ticket becomes theirs so the chat is
    /// offered to them first, and the customer is told they're joining. With nobody online, the customer gets the booking
    /// link (<see cref="WebsiteChat.BookingUrlKey"/>) when one is set, and the chat waits for sales to reply by email.
    /// </summary>
    public async Task ToSalesAsync(SupportChat chat, SupportTicket ticket, SupportChatSession session, string reason,
        CancellationToken ct)
    {
        if (session.Handler == ChatHandlers.Person) return;
        ticket.Tags = SalesChat.WithTag(ticket.Tags);
        var online = await SalesChat.OnlineSalesAsync(desk.Db, desk.Now, ct);
        var load = await new ChatRouting(desk).LoadAsync(ct);
        var pick = online.OrderBy(s => load.GetValueOrDefault(s.Id)).ThenBy(s => s.Name).FirstOrDefault();
        string say;
        if (pick is not null)
        {
            SupportDesk.SetAssignee(ticket, pick.Id, null);
            say = $"{KnowledgeChatAgent.Intro} I'm passing you to {SupportDesk.FirstName(pick.Name)} from our sales team, who " +
                  "will join this chat in a moment. They'll see everything you've written.";
        }
        else if (WebsiteChat.BookingUrl(desk.Configuration) is { } booking)
        {
            say = $"{KnowledgeChatAgent.Intro} Our sales team isn't online right now. You can book a time that suits you " +
                  $"here:\n{booking}\n\nOr leave your question here and they'll reply by email.";
        }
        else
        {
            say = $"{KnowledgeChatAgent.Intro} Our sales team isn't online right now. Leave your question here and they'll " +
                  "reply by email as soon as they can.";
        }
        await HandOverAsync(chat, ticket, session, pick is null ? reason + " No salesperson online." : $"{reason} Passed to {pick.Name}.",
            say, ct, quiet: true);
    }

    /// <summary>Passes the chat to a person. Nothing happens when a person already has it.</summary>
    /// <param name="quiet">Say only <paramref name="text"/>, without the "nobody is free" line.</param>
    public async Task HandOverAsync(SupportChat chat, SupportTicket ticket, SupportChatSession session, string reason,
        string? text, CancellationToken ct, bool quiet = false)
    {
        if (session.Handler == ChatHandlers.Person) return;
        session.Handler = ChatHandlers.Person;
        session.HandedOverUtc = desk.Now;
        session.HandoverReason = reason.Length <= 200 ? reason : reason[..200];
        await desk.Db.SaveChangesAsync(ct);

        var say = text ?? $"{KnowledgeChatAgent.Intro} I'm passing this chat to a person from Kavanii support. They'll see " +
            "everything you've written, so there's no need to repeat it.";
        if (!quiet && !(await desk.AvailabilityAsync(ct)).Available)
            say += session.Channel == ChatChannels.Web
                ? " Nobody is free right now, so we'll reply by email as soon as we can. You can keep writing here meanwhile."
                : " Nobody is free right now, so we'll reply here in Kavanii as soon as we can.";
        await desk.AddAssistantMessageAsync(ticket, chat, say, ct);
        await desk.AddSystemMessageAsync(ticket, $"AI agent handed over: needs a person. {session.HandoverReason}", false, ct);
        await desk.Live.ChangedAsync(LiveKinds.Chat, chat.Id);
    }
}

/// <summary>
/// Who gets which chat. Each agent holds up to <c>Support:MaxChatsPerAgent</c> chats at once (default 3). Waiting chats
/// are offered, oldest first, to an online agent with room: the ticket's owner (set by the assignment rules when it was
/// made), else whoever the assignment rules choose now, else the online agent with the fewest chats. An offer is a
/// suggestion; anyone with room can take a chat. First reply is due within <c>Support:ChatFirstReplySeconds</c> (60).
/// </summary>
public sealed class ChatRouting(SupportDesk desk)
{
    public const string MaxKey = "Support:MaxChatsPerAgent";
    public const string FirstReplyKey = "Support:ChatFirstReplySeconds";
    public const int DefaultMax = 3;

    public int MaxPerAgent => Math.Max(1, desk.Configuration.GetValue(MaxKey, DefaultMax));

    public TimeSpan FirstReply => TimeSpan.FromSeconds(Math.Max(10, desk.Configuration.GetValue(FirstReplyKey, 60)));

    /// <summary>Active chats per agent.</summary>
    public async Task<Dictionary<Guid, int>> LoadAsync(CancellationToken ct) =>
        await desk.Db.SupportChats.AsNoTracking()
            .Where(c => c.State == ChatStates.Active && c.AgentId != null)
            .GroupBy(c => c.AgentId!.Value).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

    public async Task<bool> HasRoomAsync(Guid staffId, CancellationToken ct) =>
        await desk.Db.SupportChats.CountAsync(c => c.State == ChatStates.Active && c.AgentId == staffId, ct) < MaxPerAgent;

    /// <summary>Who each waiting chat is offered to (chat id to staff), oldest first. Chats nobody can take are left out.</summary>
    public async Task<Dictionary<Guid, AgentLoad>> OffersAsync(IReadOnlyList<(SupportChat Chat, SupportTicket Ticket)> waiting,
        CancellationToken ct)
    {
        var offers = new Dictionary<Guid, AgentLoad>();
        if (waiting.Count == 0) return offers;
        var now = desk.Now;
        var online = (await desk.OnlineAgentIdsAsync(now, ct)).ToHashSet();
        if (online.Count == 0) return offers;
        var engine = desk.Assignment;
        var agents = (await engine.AgentsAsync(ct)).Where(a => online.Contains(a.Id) && !a.OnLeave(now)).ToList();
        var load = await LoadAsync(ct);
        var max = MaxPerAgent;

        foreach (var (chat, ticket) in waiting.Take(20))
        {
            var free = agents.Where(a => load.GetValueOrDefault(a.Id) < max).ToList();
            if (free.Count == 0) break;
            var pick = free.FirstOrDefault(a => a.Id == ticket.AssigneeId);
            if (pick is null)
            {
                var decided = await engine.DecideAsync(ticket, ct);
                pick = free.FirstOrDefault(a => a.Id == decided.StaffId);
            }
            pick ??= free.OrderBy(a => load.GetValueOrDefault(a.Id)).ThenBy(a => a.Name).First();
            offers[chat.Id] = pick;
            load[pick.Id] = load.GetValueOrDefault(pick.Id) + 1;
        }
        return offers;
    }
}

/// <summary>Who takes sales chats: staff who can work chats and are online, with the Sales role or the "sales" skill.</summary>
public static class SalesChat
{
    public const string Skill = "sales";
    public const string Tag = "sales";

    public sealed record SalesPerson(Guid Id, string Name);

    public static async Task<List<SalesPerson>> OnlineSalesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var since = now - SupportDesk.OnlineWindow;
        var skilled = db.Set<StaffSkill>().Where(k => k.Skill == Skill).Select(k => k.StaffId);
        return await (from p in db.SupportAgentPresence.AsNoTracking()
                      join s in db.StaffUsers.AsNoTracking().Where(Security.Perms.Any(Security.Perms.TicketsEdit))
                          on p.StaffUserId equals s.Id
                      where p.Status == AgentStatuses.Available && p.LastSeenUtc >= since && s.IsActive &&
                            (s.Role == StaffRole.Sales || skilled.Contains(s.Id))
                      select new SalesPerson(s.Id, s.Name)).ToListAsync(ct);
    }

    public static string WithTag(string? tags)
    {
        var list = SupportText.SplitList(tags).ToList();
        if (!list.Contains(Tag, StringComparer.OrdinalIgnoreCase)) list.Add(Tag);
        return string.Join(",", list);
    }
}
