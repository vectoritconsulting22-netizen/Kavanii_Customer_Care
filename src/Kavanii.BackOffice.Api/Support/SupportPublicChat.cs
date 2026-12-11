using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// What the chat desk keeps about a chat beyond <see cref="SupportChat"/>: who is handling it (the automated assistant or
/// a person), the hand-over, and for a website chat the visitor's token (hashed) and details. Kavanii chats get a row only
/// when the assistant answers them first (<c>Support:ChatAiFirst</c>).
/// </summary>
public sealed class SupportChatSession
{
    public Guid ChatId { get; set; }

    public Guid TicketId { get; set; }

    /// <summary>kavanii or web (<see cref="ChatChannels"/>).</summary>
    public string Channel { get; set; } = ChatChannels.Web;

    /// <summary>ai or person (<see cref="ChatHandlers"/>).</summary>
    public string Handler { get; set; } = ChatHandlers.Ai;

    /// <summary>Articles the assistant has offered.</summary>
    public int AiAnswers { get; set; }

    public DateTime? HandedOverUtc { get; set; }

    public string? HandoverReason { get; set; }

    /// <summary>Lower-case hex SHA-256 of the visitor's chat token. The token itself is never stored or logged.</summary>
    public string? TokenHash { get; set; }

    public string? VisitorName { get; set; }

    public string? VisitorEmail { get; set; }

    public DateTime CreatedUtc { get; set; }
}

/// <summary>"Call this person back": a task made from a chat (or any ticket) on the Chats screen.</summary>
public sealed class CallbackRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TicketId { get; set; }

    public Guid? PracticeId { get; set; }

    public string Name { get; set; } = "";

    public string Phone { get; set; } = "";

    /// <summary>When suits them, as typed ("after 2 pm today").</summary>
    public string? PreferredTime { get; set; }

    public string? Note { get; set; }

    public Guid RequestedById { get; set; }

    public string RequestedBy { get; set; } = "";

    /// <summary>Who should ring (defaults to the person who made it).</summary>
    public Guid? AssigneeId { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime? DoneUtc { get; set; }

    public string? DoneBy { get; set; }
}

public static class ChatChannels
{
    public const string Kavanii = "kavanii";
    public const string Web = "web";
}

public static class ChatHandlers
{
    public const string Ai = "ai";
    public const string Person = "person";
}

internal sealed class SupportChatSessionConfiguration : IEntityTypeConfiguration<SupportChatSession>
{
    public void Configure(EntityTypeBuilder<SupportChatSession> e)
    {
        e.ToTable("SupportChatSession");
        e.HasKey(x => x.ChatId);
        e.Property(x => x.Channel).HasMaxLength(10).IsRequired();
        e.Property(x => x.Handler).HasMaxLength(10).IsRequired();
        e.Property(x => x.HandoverReason).HasMaxLength(200);
        e.Property(x => x.TokenHash).HasMaxLength(64);
        e.HasIndex(x => x.TokenHash).IsUnique();
        e.Property(x => x.VisitorName).HasMaxLength(100);
        e.Property(x => x.VisitorEmail).HasMaxLength(256);
        e.HasIndex(x => x.TicketId);
        e.HasOne<SupportChat>().WithOne().HasForeignKey<SupportChatSession>(x => x.ChatId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CallbackRequestConfiguration : IEntityTypeConfiguration<CallbackRequest>
{
    public void Configure(EntityTypeBuilder<CallbackRequest> e)
    {
        e.ToTable("SupportCallbackRequest");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(200).IsRequired();
        e.Property(x => x.Phone).HasMaxLength(40).IsRequired();
        e.Property(x => x.PreferredTime).HasMaxLength(100);
        e.Property(x => x.Note).HasMaxLength(1000);
        e.Property(x => x.RequestedBy).HasMaxLength(200).IsRequired();
        e.Property(x => x.DoneBy).HasMaxLength(200);
        e.HasIndex(x => x.TicketId);
        e.HasIndex(x => new { x.DoneUtc, x.CreatedUtc });
        e.HasOne<SupportTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>Patient identifiers that must never be kept from a chat.</summary>
public static partial class PatientDataMask
{
    public const string Replacement = "[Medicare number removed]";

    /// <summary>
    /// Replaces anything that looks like a Medicare number (10 or 11 digits starting 2 to 6, spaces or dashes allowed:
    /// "2123 45670 1") or an IHI (16 digits starting 800360). Phone numbers (starting 0 or +61) are left alone.
    /// </summary>
    public static string Mask(string text, out bool masked)
    {
        var any = false;
        var result = DigitRun().Replace(text, m =>
        {
            var digits = new string(m.Value.Where(char.IsAsciiDigit).ToArray());
            var medicare = digits.Length is 10 or 11 && digits[0] is >= '2' and <= '6';
            var ihi = digits.Length == 16 && digits.StartsWith("800360", StringComparison.Ordinal);
            if (!medicare && !ihi) return m.Value;
            any = true;
            return Replacement;
        });
        masked = any;
        return result;
    }

    [GeneratedRegex(@"(?<![\d+])\d(?:[ \-]?\d){7,17}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex DigitRun();
}

/// <summary>
/// The per-IP limits on the public chat: starting a chat is limited hard (<c>RateLimiting:PublicChatStartsPerMinute</c>,
/// default 10), everything else generously so polling works (<c>RateLimiting:PublicChatPermitsPerMinute</c>, default 120).
/// Applied on the endpoints themselves, so nothing needs registering at startup.
/// </summary>
public sealed class PublicChatRateLimit(string key, string configKey, int fallback) : IRateLimiterPolicy<string>
{
    public const string StartsKey = "RateLimiting:PublicChatStartsPerMinute";
    public const string PermitsKey = "RateLimiting:PublicChatPermitsPerMinute";

    public static readonly PublicChatRateLimit Starts = new("chat-start", StartsKey, 10);
    public static readonly PublicChatRateLimit Calls = new("chat-call", PermitsKey, 120);

    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected => null; // the app-wide 429 answer

    public RateLimitPartition<string> GetPartition(HttpContext http)
    {
        var permits = http.RequestServices.GetRequiredService<IConfiguration>().GetValue(configKey, fallback);
        return RateLimitPartition.GetFixedWindowLimiter(
            key + "|" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, permits), Window = TimeSpan.FromMinutes(1), QueueLimit = 0,
            });
    }
}

/// <param name="Visit">The website visit key the widget keeps for this tab (links the chat to the pages seen before it).</param>
/// <param name="MarketingEmail">The visitor ticked "Send me news and offers by email" (unticked by default; separate from the chat).</param>
/// <param name="QuickReply">The question is a welcome button's text (<see cref="WebsiteChatQuickReplies"/>), so its action runs.</param>
public sealed record PublicChatStartRequest(string? Name, string? Email, string? Question, string? Visit = null,
    bool? MarketingEmail = null, bool? QuickReply = null);

/// <summary>"Stay in touch": separate, optional permission for marketing email and SMS (Spam Act). Mobile is needed for SMS.</summary>
public sealed record PublicChatConsentRequest(bool? Email, bool? Sms, string? Mobile);

/// <param name="QuickReply">The text is a welcome button's (picked again later in the chat).</param>
public sealed record PublicChatMessageRequest(string? Text, bool? QuickReply = null);

public sealed record PublicChatRatingRequest(int? Score, string? Comment);

/// <param name="OfferConsent">Show the "stay in touch" card: a sales chat that hasn't been asked yet.</param>
public sealed record PublicChatDto(Guid ChatId, string Number, string State, bool WithAssistant, string? AgentName,
    bool CanRate, int? Rating, IReadOnlyList<MessageDto> Messages, string Warning, bool OfferConsent = false,
    IReadOnlyList<string>? Suggestions = null);

public sealed record PublicChatStartDto(string Token, PublicChatDto Chat);

public sealed record PublicChatSentDto(MessageDto Message, bool Masked, PublicChatDto Chat);

/// <summary>
/// The website chat (/api/public/chat): anonymous, for visitors to Kavanii's website. Starting one returns a chat token
/// (32 random bytes, kept only as a SHA-256 hash) that the visitor sends as <c>Authorization: Bearer</c> on every other
/// call; it opens that chat and nothing else. Visitors never see account details. Kavanii's assistant answers first; a
/// person takes over when it can't help. Every chat is a ticket with source web-chat and no practice until staff link it.
/// </summary>
public static class SupportPublicChatEndpoints
{
    public const string Warning = "Please don't share patient details (names, Medicare numbers or health information) in this chat.";
    public const int MaxText = 2000;

    public static void MapSupportPublicChatEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/public/chat").WithTags("Website chat").AllowAnonymous().RequireCors("public-chat");
        g.MapPost("/start", Start).RequireRateLimiting(PublicChatRateLimit.Starts);
        g.MapGet("/messages", Poll).RequireRateLimiting(PublicChatRateLimit.Calls);
        g.MapPost("/messages", Send).RequireRateLimiting(PublicChatRateLimit.Calls);
        g.MapPost("/person", AskForPerson).RequireRateLimiting(PublicChatRateLimit.Calls);
        g.MapPost("/end", End).RequireRateLimiting(PublicChatRateLimit.Calls);
        g.MapPost("/rating", Rate).RequireRateLimiting(PublicChatRateLimit.Calls);
        g.MapPost("/consent", Consent).RequireRateLimiting(PublicChatRateLimit.Calls);
        g.MapGet("/attachments/{attachmentId:guid}", Attachment).RequireRateLimiting(PublicChatRateLimit.Calls);
    }

    private static IResult Error(int status, string error, string message) =>
        Results.Json(new { error, message }, statusCode: status);

    private static IResult Invalid(string message) => Error(StatusCodes.Status400BadRequest, "invalid_request", message);

    private static IResult NoChat() => Error(StatusCodes.Status401Unauthorized, "invalid_token",
        "This chat has expired. Start a new chat.");

    public static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The chat the bearer token opens, or nulls.</summary>
    private static async Task<(SupportChatSession? Session, SupportChat? Chat, SupportTicket? Ticket)> FromTokenAsync(
        HttpContext http, BackOfficeDbContext db, CancellationToken ct)
    {
        var header = http.Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return (null, null, null);
        var token = header[prefix.Length..].Trim();
        if (token.Length is < 40 or > 64) return (null, null, null);
        var hash = HashToken(token);
        var session = await db.Set<SupportChatSession>()
            .FirstOrDefaultAsync(s => s.TokenHash == hash && s.Channel == ChatChannels.Web, ct);
        if (session is null) return (null, null, null);
        var chat = await db.SupportChats.FirstOrDefaultAsync(c => c.Id == session.ChatId, ct);
        var ticket = chat is null ? null : await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == chat.TicketId, ct);
        return chat is null || ticket is null ? (null, null, null) : (session, chat, ticket);
    }

    private static async Task<PublicChatDto> DtoAsync(SupportDesk desk, SupportChatSession session, SupportChat chat,
        SupportTicket ticket, long after, CancellationToken ct)
    {
        var profile = await desk.Db.Set<Visitors.ChatProfile>().AsNoTracking().Where(p => p.ChatId == chat.Id)
            .Select(p => new { p.SalesEnquiry, p.Customer, p.ConsentUtc, p.EmailConsent }).FirstOrDefaultAsync(ct);
        var offer = profile is { SalesEnquiry: true, Customer: false, ConsentUtc: null, EmailConsent: false };
        var withAssistant = session.Handler == ChatHandlers.Ai && chat.State != ChatStates.Ended;
        // Reply buttons for the assistant's last question, while it's the latest thing said.
        IReadOnlyList<string> suggestions = [];
        if (withAssistant && await desk.Db.SupportMessages.AsNoTracking()
                .Where(m => m.TicketId == ticket.Id && m.Visibility == MessageVisibility.Public)
                .OrderByDescending(m => m.Id).Select(m => new { m.Channel, m.Text }).FirstOrDefaultAsync(ct) is
            { Channel: MessageChannels.Ai } last)
            suggestions = WebsiteChatSuggestions.For(last.Text);
        return new(chat.Id, ticket.NumberText, chat.State, withAssistant,
            chat.State == ChatStates.Active ? chat.AgentName : null,
            chat.State == ChatStates.Ended && ticket.CsatScore is null, ticket.CsatScore,
            await desk.PublicMessagesAsync(ticket.Id, after, ct), Warning, offer, suggestions);
    }

    /// <summary>Reads the visitor's message for sales facts and may ask a question (website chat intelligence).</summary>
    private static Task QualifyAsync(HttpContext http, SupportDesk desk, SupportChat chat, SupportTicket ticket,
        SupportChatSession session, string text, CancellationToken ct, bool askQuestions = true) =>
        http.RequestServices.GetService<Visitors.ChatQualifier>()?.OnVisitorMessageAsync(desk, chat, ticket, session, text, ct,
            askQuestions)
        ?? Task.CompletedTask;

    public const string TeamOffline =
        "Our team isn't online right now, but they'd love to have a chat. What's the best phone number to reach you on, " +
        "and when suits you? They'll give you a call, or reply by email.";

    /// <summary>
    /// The assistant's turn after a visitor's message: a welcome button's action (an answer with a link, a demo booking,
    /// or the team), or the usual answer for anything typed.
    /// </summary>
    private static async Task ReplyAsync(HttpContext http, SupportDesk desk, SupportChat chat, SupportTicket ticket,
        SupportChatSession session, string text, bool quickReply, CancellationToken ct)
    {
        var button = quickReply && session.Handler == ChatHandlers.Ai
            ? WebsiteChatQuickReplies.Find(desk.Configuration, text) : null;
        if (button is null || button.Kind == QuickReplyKinds.Ask)
        {
            // One question at a time: when the assistant has just asked something, the qualifying question waits.
            var asked = await Assistant(http, desk).OnCustomerMessageAsync(chat, ticket, session, text, ct);
            await QualifyAsync(http, desk, chat, ticket, session, text, ct, askQuestions: !asked);
            return;
        }

        if (button.Sales)
        {
            ticket.Tags = SalesChat.WithTag(ticket.Tags);
            await desk.Db.SaveChangesAsync(ct);
        }
        var assistant = Assistant(http, desk);
        var askQuestions = true;
        switch (button.Kind)
        {
            case QuickReplyKinds.Answer:
                await desk.AddAssistantMessageAsync(ticket, chat, WebsiteChatQuickReplies.AnswerText(button), ct);
                break;
            case QuickReplyKinds.Demo:
                await assistant.ToSalesAsync(chat, ticket, session, ChatAssistant.SalesReason + " Asked for a demo.", ct);
                break;
            case QuickReplyKinds.Team:
                if ((await SalesChat.OnlineSalesAsync(desk.Db, desk.Now, ct)).Count > 0)
                    await assistant.ToSalesAsync(chat, ticket, session, ChatAssistant.SalesReason + " Asked to talk to the team.", ct);
                else if ((await desk.AvailabilityAsync(ct)).Available)
                    await assistant.HandOverAsync(chat, ticket, session, ChatAssistant.AskedForPerson, null, ct);
                else
                {
                    // Nobody online: take their details for a call back. The chat waits for the team.
                    await assistant.HandOverAsync(chat, ticket, session, "Asked to talk to the team; nobody online, call back.",
                        TeamOffline, ct, quiet: true);
                    askQuestions = false; // one question at a time: their number first
                }
                break;
        }
        await QualifyAsync(http, desk, chat, ticket, session, text, ct, askQuestions);
    }

    private static ChatAssistant Assistant(HttpContext http, SupportDesk desk) => ChatAssistant.For(http, desk);

    private static async Task<IResult> Start(PublicChatStartRequest? request, HttpContext http, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        if (!WebsiteChat.Enabled(desk.Configuration))
            return Error(StatusCodes.Status503ServiceUnavailable, "chat_off",
                "Chat isn't available right now. Please email Kavanii support instead.");
        var name = SupportText.Clean(request?.Name, 100);
        var email = (request?.Email ?? "").Trim().ToLowerInvariant();
        var question = (request?.Question ?? "").Trim();
        if (name is null) return Invalid("Please tell us your name.");
        if (!SupportText.LooksLikeEmail(email)) return Invalid("Please enter a valid email address, so we can reply if the chat drops.");
        if (question.Length is < 1 or > MaxText) return Invalid($"Your question can be up to {MaxText:N0} characters.");
        question = PatientDataMask.Mask(question, out _);

        var db = desk.Db;
        var ticket = new SupportTicket
        {
            Subject = SupportText.SubjectFrom(question, "Website chat: "), Source = TicketSources.WebChat,
            RequesterName = name, RequesterEmail = email,
        };
        var first = new SupportMessage
        {
            From = MessageFrom.Customer, AuthorName = name, Text = question, Channel = MessageChannels.Chat,
        };
        await desk.CreateAsync(ticket, first, [], ct);

        var now = desk.Now;
        var token = NewToken();
        var chat = new SupportChat
        {
            TicketId = ticket.Id, PracticeId = Guid.Empty, KavaniiUserId = Guid.Empty, State = ChatStates.Waiting,
            StartedUtc = now, UpdatedUtc = now,
        };
        db.SupportChats.Add(chat);
        var session = new SupportChatSession
        {
            ChatId = chat.Id, TicketId = ticket.Id, Channel = ChatChannels.Web, Handler = ChatHandlers.Ai,
            TokenHash = HashToken(token), VisitorName = name, VisitorEmail = email, CreatedUtc = now,
        };
        db.Set<SupportChatSession>().Add(session);
        // The visit this chat started in (only if the website counted it), and the separate marketing permission.
        var visit = await http.RequestServices.GetRequiredService<Visitors.VisitRecorder>().LinkChatAsync(request!.Visit, chat.Id, ct);
        if (visit is not null || request.MarketingEmail == true)
            db.Set<Visitors.ChatProfile>().Add(new Visitors.ChatProfile
            {
                ChatId = chat.Id, TicketId = ticket.Id, WebSessionId = visit?.Id, CreatedUtc = now, UpdatedUtc = now,
                EmailConsent = request.MarketingEmail == true, ConsentUtc = request.MarketingEmail == true ? now : null,
            });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditActorTypes.System, "website-chat", "Website visitor", SupportAuditActions.WebChatStart,
            SupportDesk.Target(ticket), AuditStatus.Success, "A website visitor started a chat.");

        await ReplyAsync(http, desk, chat, ticket, session, question, request.QuickReply == true, ct);
        return Results.Json(new PublicChatStartDto(token, await DtoAsync(desk, session, chat, ticket, 0, ct)),
            statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> Poll(long? after, HttpContext http, SupportDesk desk, CancellationToken ct)
    {
        var (session, chat, ticket) = await FromTokenAsync(http, desk.Db, ct);
        if (session is null || chat is null || ticket is null) return NoChat();
        return Results.Ok(await DtoAsync(desk, session, chat, ticket, Math.Max(0, after ?? 0), ct));
    }

    private static async Task<IResult> Send(PublicChatMessageRequest? request, HttpContext http, SupportDesk desk,
        CancellationToken ct)
    {
        var (session, chat, ticket) = await FromTokenAsync(http, desk.Db, ct);
        if (session is null || chat is null || ticket is null) return NoChat();
        var text = (request?.Text ?? "").Trim();
        if (text.Length is < 1 or > MaxText) return Invalid($"A message can be up to {MaxText:N0} characters.");
        if (chat.State == ChatStates.Ended)
            return Error(StatusCodes.Status409Conflict, "chat_ended",
                "This chat has ended. Start a new chat, or reply to our email.");

        text = PatientDataMask.Mask(text, out var masked);
        var message = await desk.AddCustomerMessageAsync(ticket, text, session.VisitorName ?? "Website visitor",
            MessageChannels.Chat, [], null, null, ct);
        chat.UpdatedUtc = message.CreatedUtc;
        await desk.Db.SaveChangesAsync(ct);
        await desk.Live.ChangedAsync(LiveKinds.Chat, chat.Id);

        await ReplyAsync(http, desk, chat, ticket, session, text, request!.QuickReply == true, ct);
        return Results.Json(new PublicChatSentDto(SupportDesk.ForKavanii(message, []), masked,
            await DtoAsync(desk, session, chat, ticket, message.Id, ct)), statusCode: StatusCodes.Status201Created);
    }

    /// <summary>The visitor pressed "Talk to a person".</summary>
    private static async Task<IResult> AskForPerson(HttpContext http, SupportDesk desk, AuditLog audit, CancellationToken ct)
    {
        var (session, chat, ticket) = await FromTokenAsync(http, desk.Db, ct);
        if (session is null || chat is null || ticket is null) return NoChat();
        if (chat.State == ChatStates.Ended)
            return Error(StatusCodes.Status409Conflict, "chat_ended", "This chat has ended. Start a new chat.");
        if (session.Handler == ChatHandlers.Ai)
            await Assistant(http, desk).HandOverAsync(chat, ticket, session, ChatAssistant.AskedForPerson, null, ct);
        return Results.Ok(await DtoAsync(desk, session, chat, ticket, 0, ct));
    }

    private static async Task<IResult> End(HttpContext http, SupportDesk desk, CancellationToken ct)
    {
        var (session, chat, ticket) = await FromTokenAsync(http, desk.Db, ct);
        if (session is null || chat is null || ticket is null) return NoChat();
        await desk.EndChatAsync(chat, ticket, MessageFrom.Customer, ct);
        return Results.Ok(await DtoAsync(desk, session, chat, ticket, 0, ct));
    }

    /// <summary>"How did we do?" once the chat has ended: 1 to 5, an optional comment. A later rating replaces it.</summary>
    private static async Task<IResult> Rate(PublicChatRatingRequest? request, HttpContext http, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        var (session, chat, ticket) = await FromTokenAsync(http, desk.Db, ct);
        if (session is null || chat is null || ticket is null) return NoChat();
        if (request?.Score is not (>= 1 and <= 5)) return Invalid("Choose a rating from 1 to 5.");
        var comment = PatientDataMask.Mask((request.Comment ?? "").Trim(), out _);
        if (comment.Length > 1000) return Invalid("A comment can be up to 1,000 characters.");
        if (chat.State != ChatStates.Ended)
            return Error(StatusCodes.Status409Conflict, "chat_not_ended", "You can rate the chat once it has ended.");
        ticket.CsatScore = request.Score;
        ticket.CsatComment = comment.Length == 0 ? null : comment;
        ticket.CsatUtc = desk.Now;
        ticket.CsatInvitedUtc ??= chat.EndedUtc;
        await desk.Db.SaveChangesAsync(ct);
        await desk.Live.ChangedAsync(LiveKinds.Ticket, ticket.Id);
        await audit.WriteAsync(AuditActorTypes.System, "website-chat", "Website visitor", SupportAuditActions.WebChatRating,
            SupportDesk.Target(ticket), AuditStatus.Success, $"Rated the chat {request.Score} out of 5.");
        return Results.Ok(await DtoAsync(desk, session, chat, ticket, 0, ct));
    }

    /// <summary>
    /// "Stay in touch": the visitor's own choice of marketing email and/or SMS, recorded with the time (and on their lead,
    /// if they become one). Choosing neither records that they were asked, so the card isn't shown again.
    /// </summary>
    private static async Task<IResult> Consent(PublicChatConsentRequest? request, HttpContext http, SupportDesk desk,
        CancellationToken ct)
    {
        var (session, chat, ticket) = await FromTokenAsync(http, desk.Db, ct);
        if (session is null || chat is null || ticket is null) return NoChat();
        var mobile = SupportText.Clean(request?.Mobile, 40);
        if (request?.Sms == true && (mobile is null || Customers.PhoneNumbers.Normalise(mobile) is not { Length: >= 9 } digits ||
                                     !(digits.StartsWith("04", StringComparison.Ordinal) || digits.StartsWith("614", StringComparison.Ordinal))))
            return Invalid("Enter an Australian mobile number for text messages, like 0412 345 678.");
        var now = desk.Now;
        var profile = await Visitors.ChatQualifier.ProfileAsync(desk.Db, chat, ticket, now, ct);
        profile.EmailConsent = request?.Email == true;
        profile.SmsConsent = request?.Sms == true;
        profile.Mobile = profile.SmsConsent ? mobile : null;
        profile.ConsentUtc = now;
        profile.UpdatedUtc = now;
        await desk.Db.SaveChangesAsync(ct);
        if (profile.LeadId is { } leadId &&
            await desk.Db.Set<Marketing.Lead>().FirstOrDefaultAsync(l => l.Id == leadId, ct) is { } lead)
        {
            Visitors.ChatLeadLink.ApplyConsent(lead, profile);
            lead.UpdatedUtc = now;
            await desk.Db.SaveChangesAsync(ct);
        }
        return Results.Ok(await DtoAsync(desk, session, chat, ticket, 0, ct));
    }

    /// <summary>A file support sent in this chat (public messages only).</summary>
    private static async Task<IResult> Attachment(Guid attachmentId, HttpContext http, SupportDesk desk, CancellationToken ct)
    {
        var (session, chat, ticket) = await FromTokenAsync(http, desk.Db, ct);
        if (session is null || chat is null || ticket is null) return NoChat();
        var file = await (from a in desk.Db.SupportAttachments.AsNoTracking()
                          join m in desk.Db.SupportMessages.AsNoTracking() on a.MessageId equals m.Id
                          where a.Id == attachmentId && a.TicketId == ticket.Id && m.Visibility == MessageVisibility.Public
                          select a).FirstOrDefaultAsync(ct);
        if (file is null) return Error(StatusCodes.Status404NotFound, "not_found", "That file wasn't found.");
        return Results.File(file.Content, file.ContentType, file.FileName);
    }
}
