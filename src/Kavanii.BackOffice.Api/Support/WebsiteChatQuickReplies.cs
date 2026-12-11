using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>What a welcome button does when a visitor picks it.</summary>
public static class QuickReplyKinds
{
    /// <summary>The assistant answers with the saved reply and link (prices, features, the free trial).</summary>
    public const string Answer = "answer";

    /// <summary>Book a demo: a salesperson who's online, else the booking link.</summary>
    public const string Demo = "demo";

    /// <summary>Talk to the team: a salesperson, else anyone online, else the assistant takes their details for a call back.</summary>
    public const string Team = "team";

    /// <summary>Sent as an ordinary question: the assistant answers it as if the visitor had typed it.</summary>
    public const string Ask = "ask";

    public static readonly string[] All = [Answer, Demo, Team, Ask];
}

/// <param name="Label">The button text, sent as the visitor's message.</param>
/// <param name="Kind">One of <see cref="QuickReplyKinds"/>.</param>
/// <param name="Reply">For <see cref="QuickReplyKinds.Answer"/>: what the assistant says.</param>
/// <param name="Link">For <see cref="QuickReplyKinds.Answer"/>: an https page shown under the reply (optional).</param>
/// <param name="Sales">Picking it makes the chat a sales enquiry (a lead), without handing it over.</param>
public sealed record QuickReply(string Label, string Kind, string? Reply = null, string? Link = null, bool Sales = false);

/// <summary>
/// The welcome's buttons (<see cref="WebsiteChat.QuickRepliesKey"/>): saved as JSON. An older setting of plain lines
/// (one label each) still works: each line is an ordinary question.
/// </summary>
public static class WebsiteChatQuickReplies
{
    public const int Max = 8;
    public const int MaxLabel = 60;
    public const int MaxReply = 1000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// The standard buttons. The facts come from kavanii.com.au and the chatbot conversation library (11 Dec 2026); staff can
    /// change them in Support → Website chat when the website changes.
    /// </summary>
    public static readonly IReadOnlyList<QuickReply> Defaults =
    [
        new("Explore Kavanii features", QuickReplyKinds.Answer,
            "Kavanii brings everything an allied health practice needs into one platform:\n" +
            "• Appointments, online booking and waitlists\n" +
            "• Client records and clinical notes, with templates\n" +
            "• Invoicing, Medicare and DVA claims, and Xero or QuickBooks sync\n" +
            "• SMS and email reminders, telehealth and a patient portal\n" +
            "• Kavanii AI, including the AI Clinical Scribe, in every plan\n\n" +
            "Have a look at everything it does:",
            "https://kavanii.com.au/features"),
        new("View pricing and plans", QuickReplyKinds.Answer,
            "Kavanii is priced by the number of practitioners, and every plan includes the full platform, unlimited patients, " +
            "appointments and locations, and Kavanii AI:\n" +
            "• 1 practitioner: $40 a month + GST\n" +
            "• 2 to 5 practitioners: $85 a month + GST\n" +
            "• 6 to 8: $130 · 9 to 12: $175 · 13 to 15: $265 a month + GST\n" +
            "• 16 or more practitioners: a custom quote\n\n" +
            "Pay annually and you get two months free. All the details, including SMS and AI usage prices:",
            "https://kavanii.com.au/pricing", Sales: true),
        new("Book a personalised demo", QuickReplyKinds.Demo, Sales: true),
        new("Start my free trial", QuickReplyKinds.Answer,
            "You can try Kavanii free for 14 days. No card is needed and nothing is charged during the trial. Medicare " +
            "claiming isn't available during the trial; everything else is there to explore. At the moment our team sets up " +
            "each trial for you, so leave your details here (or email sales@kavanii.com.au) and we'll get you started. " +
            "Plans and trial details:",
            "https://kavanii.com.au/pricing#plans", Sales: true),
        new("Talk to our team", QuickReplyKinds.Team, Sales: true),
    ];

    /// <summary>The saved buttons, or the standard ones when nothing is saved. "none" means no buttons.</summary>
    public static IReadOnlyList<QuickReply> From(string? saved)
    {
        if (string.IsNullOrWhiteSpace(saved)) return Defaults;
        var value = saved.Trim();
        if (value == "none") return [];
        if (value.StartsWith('['))
        {
            try
            {
                return (JsonSerializer.Deserialize<List<QuickReply>>(value, Json) ?? [])
                    .Where(q => !string.IsNullOrWhiteSpace(q.Label)).ToList();
            }
            catch (JsonException)
            {
                return Defaults;
            }
        }
        return WebsiteChat.SplitReplies(value).Select(l => new QuickReply(l, QuickReplyKinds.Ask)).ToList();
    }

    public static string Save(IReadOnlyList<QuickReply> replies) =>
        replies.Count == 0 ? "none" : JsonSerializer.Serialize(replies.Select(Clean).ToList(), Json);

    public static QuickReply Clean(QuickReply q) => new(q.Label.Trim(),
        QuickReplyKinds.All.Contains(q.Kind) ? q.Kind : QuickReplyKinds.Ask,
        q.Kind == QuickReplyKinds.Answer && !string.IsNullOrWhiteSpace(q.Reply) ? q.Reply.Trim().Replace("\r\n", "\n") : null,
        q.Kind == QuickReplyKinds.Answer && !string.IsNullOrWhiteSpace(q.Link) ? q.Link.Trim() : null,
        q.Sales);

    /// <summary>Checks the buttons. Null when they're fine.</summary>
    public static string? Validate(IReadOnlyList<QuickReply> replies)
    {
        if (replies.Count > Max) return $"Keep to {Max} buttons.";
        foreach (var q in replies)
        {
            if (string.IsNullOrWhiteSpace(q.Label)) return "Every button needs its text.";
            if (q.Label.Trim().Length > MaxLabel) return $"Keep each button to {MaxLabel} characters.";
            if (!QuickReplyKinds.All.Contains(q.Kind)) return $"\"{q.Label}\": choose what the button does.";
            if (q.Kind == QuickReplyKinds.Answer && string.IsNullOrWhiteSpace(q.Reply))
                return $"\"{q.Label}\": write the assistant's reply.";
            if ((q.Reply?.Length ?? 0) > MaxReply) return $"\"{q.Label}\": keep the reply to {MaxReply} characters.";
            if (!string.IsNullOrWhiteSpace(q.Link) &&
                !(Uri.TryCreate(q.Link.Trim(), UriKind.Absolute, out var u) && u.Scheme == "https"))
                return $"\"{q.Label}\": the link must be a full https address.";
        }
        if (replies.Select(q => q.Label.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != replies.Count)
            return "Two buttons have the same text.";
        return null;
    }

    /// <summary>The button a visitor picked, matched on its text.</summary>
    public static QuickReply? Find(IConfiguration c, string? label) =>
        string.IsNullOrWhiteSpace(label) ? null
        : From(c[WebsiteChat.QuickRepliesKey]).FirstOrDefault(q =>
            string.Equals(q.Label.Trim(), label.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The assistant's answer: the reply, then the link on its own line.</summary>
    public static string AnswerText(QuickReply q) =>
        q.Link is { Length: > 0 } link ? $"{q.Reply}\n{link}" : q.Reply ?? "";
}
