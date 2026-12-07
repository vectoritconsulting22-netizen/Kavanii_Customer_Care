namespace Kavanii.BackOffice.Api.Ai;

/// <summary>Where a feature's data may be processed (D15).</summary>
public static class AiDataClasses
{
    /// <summary>Customer, financial, support or internal data: Australian-hosted AI only (Bedrock Sydney or Melbourne).</summary>
    public const string AustraliaOnly = "australia-only";

    /// <summary>Public, non-sensitive business information (Kavanii's own product and campaign facts): may go offshore.</summary>
    public const string PublicMarketing = "public-marketing";
}

/// <summary>One AI feature, what it sends and where it may go.</summary>
public sealed record AiPurposeInfo(string Purpose, string Area, string Sends, string DataClass);

/// <summary>
/// Every AI feature in the Back Office and its data class (D15). The router doesn't read this list to decide: it treats
/// anything not in <see cref="AiPurposes.PublicMarketing"/> as Australia-only. This list is for the AI status screen,
/// the audit in the Phase 6 report and the tests that keep the two in step.
/// </summary>
public static class AiPurposeCatalogue
{
    private static AiPurposeInfo Au(string purpose, string area, string sends) =>
        new(purpose, area, sends, AiDataClasses.AustraliaOnly);

    private static AiPurposeInfo Public(string purpose, string area, string sends) =>
        new(purpose, area, sends, AiDataClasses.PublicMarketing);

    public static readonly IReadOnlyList<AiPurposeInfo> All =
    [
        Au(AiPurposes.Triage, "Support", "New ticket text (redacted) to suggest category and priority."),
        Au(AiPurposes.KnowledgeDraft, "Support", "Resolved ticket text (redacted) to draft a help article."),
        Au(AiPurposes.ChatAgent, "Support", "Website or in-app chat messages (redacted)."),
        Au(AiPurposes.TicketAnswer, "Support", "A new ticket (redacted) and knowledge articles to answer simple questions."),
        Au("call-summary", "Contact centre", "Call transcript (masked) to write a call summary."),
        Au("phone-agent", "Contact centre", "What a caller said, to answer on the phone line."),
        Au("sales-call", "Contact centre", "What a prospect said on an AI sales call."),
        Au("sales-call-summary", "Contact centre", "AI sales call transcript to summarise."),
        Au(AiPurposes.InsightsAsk, "Insights", "Revenue, billing and customer figures from the Ask tools."),
        Au(AiPurposes.CustomerHealth, "Insights", "One customer's health reasons and billing status."),
        Au(AiPurposes.SalesFollowUp, "Trials", "A trial practice's progress to draft a follow-up email."),
        Au("lead-score", "Marketing (sales)", "A lead's business facts and internal score."),
        Au("lead-handover", "Marketing (sales)", "A qualified lead's details and engagement history."),
        Au("review-reply", "Marketing (reviews)", "A Google review, which can carry the reviewer's name."),
        Au("review-sentiment", "Marketing (reviews)", "Google review text, which can carry the reviewer's name."),
        Au("social-reply", "Marketing (social)", "A comment from a member of the public on our social posts."),
        Public(AiPurposes.MarketingStudio, "Marketing (content)", "Kavanii's own product facts and campaign copy."),
        Public(AiPurposes.MarketingCampaign, "Marketing (content)", "A campaign goal and Kavanii's product facts."),
        Public(AiPurposes.MarketingImage, "Marketing (content)", "A campaign graphic description (no people)."),
        Public(AiPurposes.SeoRecommendations, "Marketing (SEO)", "Public pages of Kavanii's own website."),
        Public(AiPurposes.SeoKeywords, "Marketing (SEO)", "Kavanii's brand description."),
        Public("content-draft", "Marketing (content)", "A content brief about Kavanii's product."),
        Public("competitor-brief", "Marketing (research)", "Public information about competitor products."),
        Public("visibility-suggestions", "Marketing (SEO)", "Public AI-search visibility results for Kavanii."),
    ];

    public static AiPurposeInfo? Find(string purpose) =>
        All.FirstOrDefault(p => string.Equals(p.Purpose, purpose, StringComparison.OrdinalIgnoreCase));
}
