using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>One earlier message in the chat, for context. <see cref="Role"/>: visitor, assistant or staff.</summary>
public sealed record ChatTurn(string Role, string Text)
{
    public const string Visitor = "visitor";
    public const string Assistant = "assistant";
    public const string Staff = "staff";
}

/// <summary>
/// What the website assistant may say about Kavanii: the approved facts from the Kavanii AI Chatbot Master Conversation &amp;
/// Response Library, "Website-verified product and conversation refresh" (checked against kavanii.com.au on 11 Dec 2026).
/// When the website changes, change this file (and the welcome buttons in Support → Website chat).
/// </summary>
public static class WebsiteChatKnowledge
{
    public const string PricingUrl = "https://kavanii.com.au/pricing";
    public const string FeaturesUrl = "https://kavanii.com.au/features";
    public const string AiUrl = "https://kavanii.com.au/ai";
    public const string IntegrationsUrl = "https://kavanii.com.au/integrations";
    public const string SecurityUrl = "https://kavanii.com.au/security";
    public const string CompareUrl = "https://kavanii.com.au/compare";
    public const string LoginUrl = "https://pms.kavanii.com.au";
    public const string SalesContact = "sales@kavanii.com.au or +61 2 7201 5882";
    public const string SupportContact = "support@kavanii.com.au or +61 2 9158 6559";

    /// <summary>Pages the assistant may link to. Any other link in an AI answer means the answer isn't used.</summary>
    public static readonly string[] AllowedHosts = ["kavanii.com.au", "www.kavanii.com.au", "pms.kavanii.com.au", "calendly.com"];

    /// <summary>The approved facts, given to the AI as its only source besides the published help articles.</summary>
    public const string Facts = """
        POSITIONING
        Kavanii is cloud-based practice management software for Australian allied health practices ("Less Admin. More Patient Care.").
        It brings appointments, patient/client records, clinical notes, billing, claiming, reporting and patient follow-ups into one
        platform, with optional built-in AI. Disciplines: physiotherapy, occupational therapy, psychology, speech pathology, chiropractic,
        podiatry, exercise physiology, dietetics/nutrition/diabetes care, osteopathy, remedial massage therapy and multidisciplinary allied
        health clinics. Do not promise suitability for GP, specialist, dental or other medical practices: offer to have the team confirm.

        CORE PLATFORM (available)
        - Appointments: real-time practitioner availability, configurable time slots, recurring appointments, waitlists, virtual waiting
          room, treatment-room allocation, practitioner notifications, day/week team calendar, book/move/cancel, telehealth on the calendar.
        - Online booking page (configured services, practitioners, availability) and a patient portal (details and forms; carers can help).
        - Patient records and clinical notes: unified histories, treatment notes, progress updates, letters, billing and communications;
          pre-built and custom note templates; duplicate patient merge; active/inactive filtering; patients seen across locations.
        - Smart Forms: intake and consent forms by link with an SMS code or in the patient portal; PDFs and photos attach; saved to the record.
        - Telehealth: built-in video, standard video included in every plan (no credits), patient joins by link plus SMS code, hosted in Sydney.
        - Billing: invoices from appointments, part payments, credits, refunds, outstanding balances, invoice search, paperless claim forms,
          card payments against invoices through Stripe (the practice's own Stripe account).
        - Medicare: real-time patient Medicare detail verification, bulk-bill claims sent directly to Medicare, bulk claim submission.
          Medicare is included in all paid plans but is NOT available during the free trial.
        - DVA: DVA details on patients, DVA Paperless claims, DVA Allied & Community Nursing claims.
        - Reporting: custom and predefined reports (patients, practitioners, appointments, locations; cancellations, no-shows, invoicing,
          collections, utilisation), Excel export, scheduled reports.
        - Communication: SMS/email reminders, post-treatment, birthday and get-well-soon messages, bulk SMS/email and campaigns.
        - Operations: staff and practitioner management with role-based access, inventory and orders, documents with secure sharing and
          scanning, services, classes and product sales, unlimited locations in every plan, Smart Tasks (shared work queue per location).
        - Migration support is included in every plan; Kavanii can import from most practice software. Never guarantee any particular
          field, attachment or history: the migration team confirms scope after reviewing the current system and exports.
        - Kavanii is used in a web browser (cloud-based). Login: https://pms.kavanii.com.au. Exact device and browser support: the team confirms.

        KAVANII AI (every feature optional, off until the practice owner switches it on; included in every plan with a monthly AI allowance)
        Available now: AI Clinical Scribe (speech-to-text, draft SOAP notes, summaries, treatment documentation, follow-up instructions;
        the practitioner reviews and approves, nothing is saved to the record before approval); AI Document Generator (draft referral
        letters, reports and care plans for review); AI Appointment Assistant (two-way SMS confirm/reschedule/cancel with secure
        verification and an explicit YES before anything changes); AI Receptionist Voice Agent (answers calls, common questions, booking
        requests; clinical, unusual or uncertain matters go to staff; callers are told it's AI and the call may be recorded); AI Waitlist
        Optimisation; AI Revenue Forecasting; AI Practitioner Insights; AI No-show Prediction; AI Invoice Reminders (SMS for overdue
        invoices, stops once paid); Kavanii IQ (plain-English copilot over practice data within the user's permissions); AI SMS Follow-ups.
        In development, expected Q1 2027: AI Patient Retention, AI Intake Summaries, AI Clinical Summary.
        Planned, expected Q2 2027: AI Marketing Assistant, Website AI Chat.
        Coming soon, subject to validation: AI SIRA Treatment Requests, AI NDIS Report Assistant.
        Never describe an in-development, planned or coming-soon item as available. Roadmap dates are indicative and may change.
        AI safety: AI does not diagnose or make clinical decisions; AI notes are drafts a qualified practitioner must review and approve;
        practitioners tell patients and get consent before recording; AI processing, clinical audio and transcripts stay in Australia;
        patient/customer data is not used to train AI models.

        INTEGRATIONS
        Built in: Medicare, DVA, Stripe, Xero, QuickBooks (Xero/QuickBooks use the practice's own account: sync, expenses, payment tracking).
        Coming soon (NOT available yet): Tyro Digital (planned Q1 2027, private health claims), HICAPS Multi-Merchant, WorkCover NSW (icare),
        WorkCover Queensland, WorkCover Victoria, HealthLink (planned Q1 2027), Medical Objects (planned Q1 2027), Argus (planned Q1 2027),
        integrated EFTPOS. Planned dates may change; the team confirms which claiming options suit a practice.

        PRICING (AUD, excluding GST; 10% GST is added; priced by practitioners, not patients, appointments or locations)
        1 practitioner (Solo Practice) $40/month ($44 incl. GST); 2-5 practitioners $85/month ($93.50); 6-8 $130/month ($143);
        9-12 $175/month ($192.50); 13-15 $265/month ($291.50); 16+ practitioners: custom quote from sales.
        Annual billing: 10 times the monthly price (two months free). Every plan: the same platform, unlimited patients, appointments and
        locations, and Kavanii AI with a monthly AI allowance (the allowance amount isn't published: never state one).
        Plan changes, invoices, payment method and cancellation: in Kavanii under Settings > Subscription. Plan changes are charged or
        credited pro rata; cancellation takes effect at the end of the current billing period (the team confirms account-specific terms).
        Add-ons aren't available for purchase at the moment.
        SMS prepaid credits (excl. GST, per message segment, minimum 100): 100-499 $0.19; 500-1,999 $0.17; 2,000-4,999 $0.15;
        5,000-9,999 $0.13; 10,000+ $0.11. SMS and AI usage beyond the allowance come from prepaid credits topped up by card.
        AI usage beyond the allowance (excl. GST): AI Clinical Scribe $0.05 per dictation minute; AI Document Generator $0.07 per document;
        AI Receptionist and confirmation calls $0.30 per call minute; AI-written or AI-answered texts $0.01 per text plus the SMS price;
        Kavanii IQ $0.03 per answer.

        FREE TRIAL
        14 days, no card needed, nothing charged. Online self-sign-up isn't available right now: the team sets up each trial
        (sales@kavanii.com.au or +61 2 7201 5882). Never promise instant self-registration. Before the trial ends the customer chooses a plan
        under Settings > Subscription and pays by card or direct debit; if they don't, the account is paused and data is kept so they can
        subscribe later. Medicare processing is not available during the trial.

        CONTACT
        Sales: +61 2 7201 5882, sales@kavanii.com.au. Support: +61 2 9158 6559, support@kavanii.com.au; Monday to Friday 9 am to 9 pm
        Sydney time; weekends by prior appointment, subject to availability. Office: 526/368 Sussex St, Sydney NSW 2000.
        ePractice Technologies Pty Ltd, ABN 44 604 779 259. Demos are booked through Calendly.

        PRIVACY AND SECURITY
        The application, database, backups and file storage are hosted by AWS in Sydney; AI processing, telehealth video and email sending
        also run in Australia. Some services are elsewhere: Stripe card payments and Calendly demo bookings are processed in the United
        States; Xero/QuickBooks data is held by those providers. Never say all data always stays in Australia. TLS in transit, role-based
        access, two-factor sign-in (passkeys or an authenticator app). Personal information is handled under the Privacy Act 1988 (Cth)
        and the Australian Privacy Principles. Customer data is deleted 90 days after a paid account is cancelled (an expired trial is
        paused, not deleted). Kavanii never receives or stores full card numbers. Make no other compliance or certification claim.

        PAGES YOU MAY LINK
        https://kavanii.com.au/features, /solutions, /ai, /pricing, /faq, /integrations, /security, /privacy, /terms, /contact,
        /roi-calculator, /compare, /demos; login https://pms.kavanii.com.au
        """;

    // ---------- Ready answers (used without AI, or when the AI isn't sure) ----------

    public const string WhatIs =
        "Kavanii is cloud-based practice management software for Australian allied health practices. It brings appointments, " +
        "patient records, clinical notes, billing, claiming, reporting and patient follow-ups into one platform, with optional AI " +
        "features to help with day-to-day admin.\n\nWhich area would you like to explore: appointments, clinical notes, billing and " +
        "claiming, or Kavanii AI?";

    public const string Practices =
        "Kavanii supports allied health practices including physiotherapy, occupational therapy, psychology, speech pathology, " +
        "chiropractic, podiatry, exercise physiology, dietetics and nutrition, osteopathy, remedial massage and multidisciplinary " +
        "clinics. Which discipline best describes your practice?";

    public const string Pricing =
        "Kavanii is priced by the number of practitioners (all prices + GST):\n" +
        "• 1 practitioner: $40 a month\n• 2 to 5: $85 a month\n• 6 to 8: $130 a month\n• 9 to 12: $175 a month\n" +
        "• 13 to 15: $265 a month\n• 16 or more: a custom quote\n\n" +
        "Every plan includes the full platform, unlimited patients, appointments and locations, and Kavanii AI with a monthly " +
        "allowance. Pay annually and you get two months free.\n" + PricingUrl +
        "\n\nWould you like the SMS and AI usage prices too?";

    public const string UsagePrices =
        "Usage beyond the plan allowance comes from prepaid credits (all + GST):\n" +
        "• SMS: $0.19 each for 100 to 499, down to $0.11 each for 10,000 or more (per message segment, minimum 100)\n" +
        "• AI Clinical Scribe: $0.05 per minute of dictation\n• AI Document Generator: $0.07 per document\n" +
        "• AI Receptionist and confirmation calls: $0.30 per call minute\n• AI-written texts: $0.01 each plus the SMS price\n" +
        "• Kavanii IQ: $0.03 per answer\n\nStandard telehealth video is included in every plan.\n" + PricingUrl;

    public const string Included =
        "Every plan includes the same Kavanii platform, unlimited patients, appointments and locations, plus Kavanii AI with a " +
        "monthly AI allowance. Plans are priced by practitioner numbers, not by patient, appointment or location. Migration " +
        "support and standard telehealth video are included too.";

    public const string Trial =
        "Yes, you can try Kavanii free for 14 days. No card is needed and nothing is charged during the trial. Medicare " +
        "claiming isn't available during the trial; everything else is there to explore.\n\nAt the moment our team sets up each " +
        "trial for you: email " + "sales@kavanii.com.au or call +61 2 7201 5882, or just tell me here and I'll pass it on. " +
        "Would you like the team to set one up for you?";

    public const string TrialEnd =
        "Before your 14-day trial ends, choose a plan in Kavanii under Settings → Subscription and pay by card or direct " +
        "debit. If you don't subscribe, your account is paused and your data is kept, so you can subscribe later. Medicare " +
        "claiming isn't available during the trial.";

    public const string Medicare =
        "Yes. Kavanii verifies patients' Medicare details in real time, sends bulk-bill claims directly to Medicare and supports " +
        "bulk claim submission. DVA Paperless and DVA Allied & Community Nursing claims are built in too. Medicare claiming " +
        "isn't available during the free trial.";

    public const string ComingSoonIntegrations =
        "Those are listed as coming soon, not available yet: Tyro Digital (planned for Q1 2027), HICAPS, WorkCover NSW, " +
        "Queensland and Victoria, HealthLink, Medical Objects, Argus and integrated EFTPOS. Planned dates may change. Built in " +
        "today: Medicare, DVA, Stripe, Xero and QuickBooks.\n" + IntegrationsUrl;

    public const string Integrations =
        "Built in today: Medicare, DVA, Stripe card payments, Xero and QuickBooks. Coming soon: Tyro Digital, HICAPS, WorkCover " +
        "(NSW, Queensland, Victoria), HealthLink, Medical Objects, Argus and integrated EFTPOS. Which system would you like " +
        "to connect?\n" + IntegrationsUrl;

    public const string Accounting =
        "Yes. Xero and QuickBooks integrations are built in. They use your practice's own account and support syncing, " +
        "expense management and payment tracking.";

    public const string CardPayments =
        "Kavanii takes card payments against invoices through Stripe, using your practice's own Stripe account. Integrated " +
        "EFTPOS for contactless payments is coming soon.";

    public const string Sms =
        "SMS is bought as prepaid credits, minimum 100 messages, priced per message segment (+ GST): $0.19 each for 100 to " +
        "499, $0.17 for 500 to 1,999, $0.15 for 2,000 to 4,999, $0.13 for 5,000 to 9,999 and $0.11 for 10,000 or more.";

    public const string AiFeatures =
        "Kavanii AI is included in every plan, with a monthly AI allowance, and each feature stays off until the practice owner " +
        "switches it on. Available now: AI Clinical Scribe, AI Document Generator, AI Appointment Assistant, AI Receptionist " +
        "Voice Agent, AI Waitlist Optimisation, AI Revenue Forecasting, AI Practitioner Insights, AI No-show Prediction, AI " +
        "Invoice Reminders, Kavanii IQ and AI SMS Follow-ups. Which one would you like to know more about?\n" + AiUrl;

    public const string Scribe =
        "The AI Clinical Scribe turns dictation or an approved recording into draft SOAP notes, summaries, treatment " +
        "documentation and follow-up instructions. Notes stay drafts until the practitioner reviews and approves them: nothing " +
        "goes into the patient record before that, and AI never diagnoses. Practitioners tell patients and get their consent " +
        "before recording.";

    public const string Receptionist =
        "Yes. The AI Receptionist Voice Agent answers calls, handles common questions like opening hours, locations and what " +
        "to bring, and takes booking requests. Clinical, unusual or uncertain matters go to your team, and callers are told " +
        "they're speaking with AI and that the call may be recorded.";

    public const string Reminders =
        "Kavanii sends SMS and email appointment reminders automatically, and you can also send post-treatment, birthday and " +
        "get-well-soon messages, plus bulk SMS and email campaigns. With the AI Appointment Assistant, patients can confirm, " +
        "reschedule or cancel by two-way SMS.\n\nWould you like the SMS and AI usage prices too?";

    public const string AppointmentSms =
        "Yes. The AI Appointment Assistant lets patients confirm, reschedule or cancel by two-way SMS. They complete secure " +
        "verification, choose an available time, then confirm by replying YES. Nothing changes without that confirmation.";

    public const string Appointments =
        "Kavanii's calendar shows real-time practitioner availability, with configurable time slots, recurring appointments, " +
        "waitlists, a virtual waiting room, treatment-room allocation and a day or week team view. Patients can also book " +
        "through your online booking page. Would you like to know about online booking or SMS reminders?";

    public const string OnlineBooking =
        "Yes. Patients book through your practice's online booking page, using the services, practitioners and availability " +
        "you set up. The patient portal also lets them update their details and complete forms.";

    public const string Records =
        "Kavanii keeps each patient's history, treatment notes, progress updates, letters, billing and communications " +
        "together, with pre-built and custom note templates. Smart Forms collect intake and consent forms before the visit, " +
        "and the optional AI Clinical Scribe drafts notes for the practitioner to approve. Please don't share any patient " +
        "details here.";

    public const string Telehealth =
        "Telehealth is built in: standard video visits are included in every plan and hosted in Sydney. The patient joins from " +
        "a link and confirms a code sent by SMS, and telehealth visits show on your calendar.";

    public const string Reports =
        "Kavanii has custom and predefined reports on patients, practitioners, appointments and locations, including " +
        "cancellations, no-shows, invoicing, collections and utilisation. You can export to Excel and schedule reports. " +
        "Which measures matter most to you?";

    public const string Locations =
        "Every plan includes unlimited locations at no extra cost, and patients can be seen across locations. How many " +
        "locations do you run?";

    public const string Access =
        "Kavanii is cloud-based, so you use it in a web browser, and you sign in at " + LoginUrl + ". If you need a specific " +
        "phone or tablet set-up, our team can confirm what's supported.";

    public const string Migration =
        "Migration support is included in every plan, and Kavanii can import data from most practice software. Our migration " +
        "team confirms which records and history can come across after reviewing your current system and its exports. Which " +
        "system are you using now?";

    public const string Data =
        "Kavanii's application, database, backups and file storage are hosted with AWS in Sydney, and AI processing, telehealth " +
        "video and email sending run in Australia too. A few outside services are elsewhere: Stripe card payments and Calendly " +
        "demo bookings are processed in the United States. Data is encrypted in transit, access is role-based, and patient data " +
        "is never used to train AI models.\n" + SecurityUrl;

    public const string Support =
        "You can reach Kavanii support at support@kavanii.com.au or on +61 2 9158 6559, Monday to Friday, 9 am to 9 pm Sydney " +
        "time. Weekend support is by prior appointment. Or tell me what's happening and I'll help or pass it to the team.";

    public const string PlanChange =
        "You can change your plan in Kavanii under Settings → Subscription. Changes are charged or credited pro rata. If you " +
        "move to a smaller plan, your practice administrator may need to review practitioner access against the new limit.";

    public const string Cancel =
        "I'm sorry to hear you're thinking of leaving. You can cancel in Kavanii under Settings → Subscription, and it takes " +
        "effect at the end of your current billing period; our team can confirm the terms for your account. If you're " +
        "comfortable sharing, what's prompting the decision?";

    public const string Invoices =
        "Your Kavanii subscription invoices are in Kavanii under Settings → Subscription. If you mean invoices to your " +
        "patients, those are in Kavanii's billing area. Which one did you mean?";

    public const string PaymentMethod =
        "You can update your payment method in Kavanii under Settings → Subscription; payments go securely through Stripe. " +
        "Please don't enter card details in this chat. If a payment has failed, updating the card there usually sorts it out; " +
        "if not, our team can help.";

    public const string AddOns = "Add-ons aren't available for purchase at the moment. Kavanii may offer more options in the future.";

    public const string Login =
        "Sign in at " + LoginUrl + ". If you've forgotten your password, use \"Forgot password\" on the sign-in page. Please " +
        "never share your password or a sign-in code in this chat. If your account is locked, your practice administrator or " +
        "Kavanii support (" + SupportContact + ") can help.";

    public const string Compare =
        "Different systems suit different practices. Tell me which features matter most to you and I'll tell you how Kavanii " +
        "handles them. There's also a comparison page:\n" + CompareUrl;

    public const string FeatureIdea =
        "Thank you, we'd love to hear it. Could you describe the workflow you need and the problem it would solve? I'll make " +
        "sure the product team sees it.";

    public const string Patient =
        "Please don't share patient names, contact details, Medicare numbers, health information or records in this chat. I can " +
        "answer general questions about Kavanii, or connect you with our team.";
}

/// <summary>
/// The website assistant's fixed rules (from the conversation library): greetings and short replies are always answered and
/// never hand over; a person is brought in only when asked for, for a sales action (a demo, setting up a trial, a quote),
/// for a security problem or a refund, or after the assistant has failed to answer twice in a row. Product questions get
/// the approved answers. Nothing here asks for or keeps patient details.
/// </summary>
public static partial class WebsiteChatRules
{
    public const string Greeting =
        "Hello! Welcome to Kavanii. I'm Kavanii's assistant (automated). How can I help you today? I can tell you about our " +
        "practice management software and pricing, the free trial, or arrange a demo.";

    public const string Clarify =
        "I'm sorry, I didn't quite get that. Could you rephrase it, or tell me what you're trying to do? I can help with " +
        "features, pricing, the free trial, a demo or support.";

    public const string Unanswered = "Couldn't answer after asking the visitor to rephrase.";
    public const string SecurityReason = "Possible security incident.";
    public const string RefundReason = "Refund request (billing).";

    /// <summary>The rules' answer to a website visitor's message. Null: no rule fits (look in the help articles next).</summary>
    public static ChatAgentDecision? Respond(string text, IReadOnlyList<ChatTurn> history)
    {
        var said = text.Trim();
        var lastAsked = LastQuestion(history.LastOrDefault(t => t.Role == ChatTurn.Assistant)?.Text);

        // Safety first: patient details, passwords and cards are never taken.
        if (said.Contains(PatientDataMask.Replacement, StringComparison.Ordinal) || PatientDetails().IsMatch(said))
            return Final(WebsiteChatKnowledge.Patient);
        if (Breach().IsMatch(said))
            return new(true,
                $"{KnowledgeChatAgent.Intro} That needs our team straight away, so I'm passing this chat to a person. Please " +
                "don't post patient or account details here. You can also email support@kavanii.com.au or call +61 2 9158 6559.",
                SecurityReason, null, null, Final: true);
        // Sales first, so "can I talk to someone in sales" goes to sales rather than support.
        if (SalesAction().IsMatch(said)) return new(true, null, ChatAssistant.SalesReason, null, null, Sales: true, Final: true);
        if (WantsPerson().IsMatch(said)) return new(true, null, ChatAssistant.AskedForPerson, null, null, Final: true);

        // A greeting on its own is answered; a greeting with a question is the question.
        var rest = LeadingGreeting().Replace(said, "").Trim();
        if (rest.Length == 0 || OnlyPunctuation().IsMatch(rest))
            return Final(TimeOfDay().Match(said) is { Success: true } m
                ? $"{char.ToUpperInvariant(m.Value[0])}{m.Value[1..].ToLowerInvariant()}! " + Greeting[7..]
                : Greeting);
        said = rest;

        if (Refund().IsMatch(said))
            return new(true,
                $"{KnowledgeChatAgent.Intro} Refunds depend on your subscription terms, so I'm passing this to our billing team " +
                "to review. Please don't share card details here.",
                RefundReason, null, null, Final: true);

        // Small talk and short replies, read against what the assistant last asked.
        if (Thanks().IsMatch(said) && said.Length <= 60)
            return Final("You're very welcome! Is there anything else I can help you with?");
        if (Bye().IsMatch(said)) return Final("Thanks for chatting with Kavanii. Come back any time you have a question. Have a great day!");
        if (Browsing().IsMatch(said)) return Final("No problem. Have a look around, and I'm here if a question comes up.");
        if (Frustrated().IsMatch(said))
            return Final("I'm sorry I haven't been helpful. Could you tell me what you're trying to do in a different way? Or " +
                         "choose \"Talk to a person\" and someone from our team will pick this up.");
        if (AreYouThere().IsMatch(said)) return Final("Yes, I'm here. What would you like help with?");
        if (WhoAreYou().IsMatch(said))
            return Final("I'm Kavanii's automated assistant. I can answer questions about Kavanii, help you explore it, " +
                         "and bring in our team when you need a person.");
        if (Pms().IsMatch(said))
            return Final("Are you using another practice management system at the moment, or looking for your first one?");
        if (Yes().IsMatch(said)) return AfterYes(lastAsked);
        if (No().IsMatch(said)) return AfterNo(lastAsked);

        foreach (var (pattern, answer, lead) in Topics)
            if (pattern.IsMatch(said)) return new(false, answer, null, null, null, Lead: lead);

        if (PracticeKind().Match(said) is { Success: true } kind) return AboutPractice(kind.Value);
        return null;
    }

    /// <summary>No rule and no article fits: ask them to rephrase, or after a second miss in a row, bring in a person.</summary>
    public static ChatAgentDecision NotUnderstood(IReadOnlyList<ChatTurn> history) =>
        history.LastOrDefault(t => t.Role == ChatTurn.Assistant)?.Text is { } last && last.EndsWith(Clarify, StringComparison.Ordinal)
            ? new(true,
                $"{KnowledgeChatAgent.Intro} I'm not able to answer that one, so I'm passing this chat to a person from our team. " +
                "They'll see everything you've written, so there's no need to repeat it.",
                Unanswered, null, null, Unanswered: true)
            : new(false, Clarify, null, null, null, Unanswered: true);

    /// <summary>Broad overview answers: a help article that fits the question is more useful than these.</summary>
    private static readonly HashSet<string> Overviews =
    [
        WebsiteChatKnowledge.WhatIs, WebsiteChatKnowledge.Appointments, WebsiteChatKnowledge.Records, WebsiteChatKnowledge.Reports,
        WebsiteChatKnowledge.Locations, WebsiteChatKnowledge.Access, WebsiteChatKnowledge.Integrations, WebsiteChatKnowledge.OnlineBooking,
        WebsiteChatKnowledge.Telehealth, WebsiteChatKnowledge.AiFeatures,
    ];

    public static bool IsOverview(ChatAgentDecision d) => !d.HandOver && d.Text is { } t && Overviews.Contains(t);

    /// <summary>The last sentence ending in a question mark, which is what a "yes" or "no" answers. Empty when none.</summary>
    public static string LastQuestion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var end = text.LastIndexOf('?');
        if (end < 0) return "";
        var start = text.LastIndexOfAny(['.', '!', '?', '\n'],Math.Max(0, end - 1));
        return text[(start + 1)..(end + 1)].Trim();
    }

    private static ChatAgentDecision Final(string text) => new(false, text, null, null, null, Final: true);

    private static ChatAgentDecision AfterYes(string lastAsked)
    {
        if (Contains(lastAsked, "arrange a demo") || Contains(lastAsked, "book a demo")) return new(true, null, ChatAssistant.SalesReason + " Said yes to a demo.", null, null,
            Sales: true, Final: true);
        if (Contains(lastAsked, "set one up")) return new(true, null, ChatAssistant.SalesReason + " Wants a free trial.", null, null,
            Sales: true, Final: true);
        if (Contains(lastAsked, "usage prices")) return new(false, WebsiteChatKnowledge.UsagePrices, null, null, null, Lead: true, Final: true);
        if (Contains(lastAsked, "practice management system"))
            return Final("Which system are you using, and what would you most like to improve?");
        return Final("Great. What would you like to know about: features, pricing, the free trial, or booking a demo?");
    }

    private static ChatAgentDecision AfterNo(string lastAsked)
    {
        if (Contains(lastAsked, "practice management system"))
            return Final("No problem: plenty of practices start with Kavanii as their first system. What would you most like help " +
                         "with: appointments, clinical notes, billing and claiming, or reminders?");
        return Final("No problem. Is there anything else I can help with: features, pricing, the free trial, or a demo?");
    }

    private static ChatAgentDecision AboutPractice(string kind)
    {
        var k = kind.ToLowerInvariant();
        if (k is "gp" or "general practice" or "medical" or "specialist" or "dental" or "dentist")
            return Final("Thanks for sharing. Kavanii is built for allied health practices, so our team would need to confirm " +
                         "whether it suits your practice. What are the main workflows you need?");
        return Final($"Thanks. Kavanii is built for allied health practices, {k} included. Are you using a practice management " +
                     "system at the moment?");
    }

    private static bool Contains(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);

    private static Regex R(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Product questions, most specific first. Lead = asking this is a buying signal (a sales enquiry, no hand-over).</summary>
    private static readonly (Regex Pattern, string Answer, bool Lead)[] Topics =
    [
        (R(@"\b(hicaps|tyro|work\s*cover|icare|healthlink|medical\s+objects|argus|eftpos)\b"), WebsiteChatKnowledge.ComingSoonIntegrations, false),
        (R(@"\b(after|end\s+of|ends?|expir\w*|finish\w*)\b.{0,20}\btrial\b|\btrial\b.{0,20}\b(ends?|expir\w*|over|finish\w*)\b"), WebsiteChatKnowledge.TrialEnd, true),
        (R(@"\btrial\b|\btry\s+(it|kavanii|out)\b"), WebsiteChatKnowledge.Trial, true),
        (R(@"\b(medicare|dva|bulk[\s-]*bill\w*|claim\w*)\b"), WebsiteChatKnowledge.Medicare, false),
        (R(@"\bsms\b.{0,30}\b(cost|price|pric\w+|credits?|much)\b|\b(cost|price|pric\w+|much)\b.{0,30}\b(sms|text\s+messages?)\b"), WebsiteChatKnowledge.Sms, true),
        (R(@"\b(usage|overage|ai\s+allowance|credits?)\b"), WebsiteChatKnowledge.UsagePrices, true),
        (R(@"\badd[\s-]?ons?\b"), WebsiteChatKnowledge.AddOns, false),
        (R(@"\b(refund|cancel\w*)\b"), WebsiteChatKnowledge.Cancel, false),
        (R(@"\b(upgrad\w*|downgrad\w*|change\s+(my|our|the)\s+plan|switch\s+plans?)\b"), WebsiteChatKnowledge.PlanChange, false),
        (R(@"\b(update|change)\b.{0,20}\b(card|payment\s+method)\b|\bpayment\b.{0,15}\b(failed|declined|didn't|did\s+not)\b"), WebsiteChatKnowledge.PaymentMethod, false),
        (R(@"\binvoices?\b"), WebsiteChatKnowledge.Invoices, false),
        (R(@"\b(pric(e|es|ing)|cost\w*|how\s+much|fees?|plans?|subscription|per\s+month|monthly|annual\w*)\b"), WebsiteChatKnowledge.Pricing, true),
        (R(@"\b(included|includes|what\s+do\s+(i|we|you)\s+get|every\s+plan)\b"), WebsiteChatKnowledge.Included, true),
        (R(@"\b(receptionist|answer\w*\s+(the\s+)?(phone|calls?)|voice\s+agent)\b"), WebsiteChatKnowledge.Receptionist, false),
        (R(@"\b(scribe|dictat\w*|transcri\w*|soap|ai\s+notes?|record\w*\s+(the\s+)?consult\w*)\b|\bai\b.{0,40}\b(notes?|records?|documentation)\b"), WebsiteChatKnowledge.Scribe, false),
        (R(@"\b(confirm|reschedul\w*|cancel\w*|change)\b.{0,30}\b(by\s+)?(sms|text)\b|\bappointment\s+assistant\b"), WebsiteChatKnowledge.AppointmentSms, false),
        (R(@"^\W*(sms\s+|email\s+|appointment\s+)?reminders?\W*$|\b(sms|text|email|appointment)\s+reminders?\b"), WebsiteChatKnowledge.Reminders, false),
        (R(@"\b(ai|artificial\s+intelligence|kavanii\s+iq|copilot|machine\s+learning)\b"), WebsiteChatKnowledge.AiFeatures, false),
        (R(@"\b(xero|quickbooks|myob|accounting)\b"), WebsiteChatKnowledge.Accounting, false),
        (R(@"\b(stripe|card\s+payments?|accept\s+(credit\s+)?cards?|take\s+payments?)\b"), WebsiteChatKnowledge.CardPayments, false),
        (R(@"\bintegrat\w*|\bconnect\s+(to|with)\b"), WebsiteChatKnowledge.Integrations, false),
        (R(@"\b(migrat\w*|import\w*|transfer\s+(my|our)\s+data|move\s+(my|our|all)\s+(data|records|patients))\b"), WebsiteChatKnowledge.Migration, true),
        (R(@"\b(where\b.{0,20}\b(data|stored|hosted)|data\s+(storage|stored|residency|sovereignty)|secur\w*|privacy|hosted|hosting|encrypt\w*|gdpr|hipaa|privacy\s+act)\b"), WebsiteChatKnowledge.Data, false),
        (R(@"\b(support\s+(hours|phone|email|number|team)|contact\s+(you|support|kavanii|details)|phone\s+number|email\s+address|opening\s+hours|business\s+hours)\b"), WebsiteChatKnowledge.Support, false),
        (R(@"\b(log\s*in|login|sign\s*in|password|locked\s+out|account\s+locked|two[\s-]factor|2fa)\b"), WebsiteChatKnowledge.Login, false),
        (R(@"\b(telehealth|video\s+(call|consult\w*|visits?)|virtual\s+consult\w*)\b"), WebsiteChatKnowledge.Telehealth, false),
        (R(@"\b(online\s+booking|book\s+online|patient\s+portal|self[\s-]booking)\b"), WebsiteChatKnowledge.OnlineBooking, false),
        (R(@"\b(appointments?|calendar|diary|schedul\w*|waitlists?|bookings?)\b"), WebsiteChatKnowledge.Appointments, false),
        (R(@"\b(notes?|templates?|records?|forms?|intake|consent|treatment\s+plans?|letters?)\b"), WebsiteChatKnowledge.Records, false),
        (R(@"\breports?\b|\breporting\b|\banalytics\b|\bdashboards?\b"), WebsiteChatKnowledge.Reports, false),
        (R(@"\b(locations?|multi[\s-]?site|branches|several\s+clinics|multiple\s+clinics)\b"), WebsiteChatKnowledge.Locations, true),
        (R(@"\b(mobile|iphone|android|ipad|tablet|an?\s+app|browsers?|chrome|safari|offline)\b"), WebsiteChatKnowledge.Access, false),
        (R(@"\b(better\s+than|compare\w*|comparison|vs\.?|versus|cliniko|nookal|halaxy|power\s*diary|zanda|splose|coreplus|pracsuite|best\s*practice)\b"), WebsiteChatKnowledge.Compare, true),
        (R(@"\b(feature\s+request|suggest\w*|add\s+a\s+feature|missing\s+(a\s+)?feature|would\s+be\s+(nice|great)\s+if)\b"), WebsiteChatKnowledge.FeatureIdea, false),
        (R(@"\b(which|what)\s+(practices|disciplines|professions|kinds?\s+of\s+practices?|types?\s+of\s+practices?)\b|\bwho\s+is\s+(it|kavanii)\s+for\b"), WebsiteChatKnowledge.Practices, false),
        (R(@"\b(what\s+is\s+kavanii|what\s+does\s+(kavanii|it)\s+do|what\s+do\s+you\s+do|tell\s+me\s+(more\s+)?about|features?|overview|how\s+does\s+it\s+work|practice\s+management|information|more\s+info)\b"), WebsiteChatKnowledge.WhatIs, false),
    ];

    [GeneratedRegex(@"\b(patient'?s?\s+(name|details|record|records|notes|file|dob|address|phone|number|medicare)|date\s+of\s+birth|\bdob\b|medicare\s+(number|no\.?|card)\s*(is|:)|ihi\s+(number|is))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PatientDetails();

    [GeneratedRegex(@"\b(data\s+(breach|leak|exposed|has\s+been\s+exposed)|been\s+(hacked|breached|compromised)|security\s+(incident|breach)|someone\s+(accessed|got\s+into)|exposed\s+(patient|our)\s+data|urgent\s+security)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Breach();

    [GeneratedRegex(@"\b(talk|speak|chat)\s+(to|with)\s+(a|an|someone|somebody|support|a\s+real)\b|\b(real\s+person|a\s+person|a\s+human|human\s+being|live\s+agent|an\s+agent|operator|someone\s+from\s+support|call\s+me|ring\s+me|phone\s+me|connect\s+me)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WantsPerson();

    [GeneratedRegex(@"\brefund\w*\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Refund();

    /// <summary>Asking for a sales action: a demo, sales, a quote, setting up a trial, signing up or buying.</summary>
    [GeneratedRegex(@"\b(sales(\s*(person|people|team|rep\w*))?|salesperson|book\s+(a|an|my)\s+(\w+\s+)?(demo|call|meeting)|(start|begin|set\s+up|arrange|organi[sz]e|get|want|activate)\s+(a|my|the|your|our)?\s*(free\s+)?trial|(talk|speak|chat)\s+(to|with)\s+(our|your|the)\s+team|(a|see|get|want|request|organi[sz]e|schedule|arrange|book)\s+(a\s+|an\s+)?(personali[sz]ed\s+|free\s+|live\s+)?demo\w*|demonstration|sign(ing)?\s+up|buy(ing)?\s+kavanii|(a|get|send|need)\s+(a\s+)?quot(e|ation)|switch(ing)?\s+(to|over\s+to)\s+kavanii|mov(e|ing)\s+(to|over\s+to)\s+kavanii|contact\s+me\s+later|call\s+me\s+back)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SalesAction();

    [GeneratedRegex(@"^\W*(hi+|hello+|hey+|hiya|howdy|g'?day|yo|greetings|good\s+(morning|afternoon|evening|day)|morning|afternoon|evening)(\s+(there|team|kavanii|all|everyone|folks))?\b[\s,.!:;-]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingGreeting();

    [GeneratedRegex(@"good\s+(morning|afternoon|evening)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TimeOfDay();

    [GeneratedRegex(@"^[\W_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex OnlyPunctuation();

    [GeneratedRegex(@"^\W*(thanks|thank\s+(you|u)|thx|ty|ta|cheers|perfect|great|awesome|that\s+helped|that\s+worked|that's\s+it|sorted|all\s+good|got\s+it|kavanii\s+is\s+great|appreciate\s+it)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Thanks();

    [GeneratedRegex(@"^\W*(bye|goodbye|good\s+bye|see\s+(you|ya)|cya|that's\s+all|that\s+is\s+all|nothing\s+else|i'm\s+done|im\s+done)\W*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Bye();

    [GeneratedRegex(@"\b(just\s+(browsing|looking)|having\s+a\s+look|looking\s+around)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Browsing();

    [GeneratedRegex(@"\b(useless|not\s+helpful|unhelpful|you('re|\s+are)\s+not\s+(understanding|listening)|haven't\s+understood|didn't\s+understand\s+me|isn't\s+what\s+i\s+meant|not\s+what\s+i\s+(meant|asked)|doesn't\s+help|didn't\s+help|wrong\s+answer)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Frustrated();

    [GeneratedRegex(@"^\W*(hello\??|are\s+you\s+(still\s+)?there|anyone\s+there|is\s+anyone\s+there)\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AreYouThere();

    [GeneratedRegex(@"\b(who\s+am\s+i\s+(talking|chatting|speaking)\s+(to|with)|are\s+you\s+(a\s+)?(bot|robot|human|real|ai|person)|who\s+are\s+you)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WhoAreYou();

    [GeneratedRegex(@"^\W*(a\s+)?pms\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pms();

    [GeneratedRegex(@"^\W*(yes|yeah|yep|yup|ya|sure|ok|okay|okey|k|please|yes\s+please|sounds\s+good|go\s+ahead|definitely|absolutely|of\s+course|yes,?\s+(i|we)\s+use\s+(one|another(\s+system)?))\W*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Yes();

    [GeneratedRegex(@"^\W*(no|nope|nah|not\s+really|no\s+thanks|no\s+thank\s+you|not\s+now|not\s+yet|no,?\s+(this|it)\s+would\s+be\s+(my|our)\s+first(\s+one)?)\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex No();

    [GeneratedRegex(@"\b(physio\w*|occupational\s+therap\w*|psycholog\w*|speech\s+patholog\w*|chiropract\w*|podiatr\w*|exercise\s+physiolog\w*|dietiti\w*|nutrition\w*|osteopath\w*|massage|allied\s+health|gp|general\s+practice|medical|specialist|dental|dentist)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PracticeKind();
}

/// <summary>
/// Reply buttons for the question the assistant has just asked, so the visitor can answer with a tap. Each one is sent as
/// if typed, and the conversation rules understand every one of them. None: the widget offers the welcome buttons instead.
/// </summary>
public static class WebsiteChatSuggestions
{
    private static readonly (string Asked, string[] Replies)[] Map =
    [
        ("practice management system", ["Yes, I use another system", "No, this would be my first"]),
        ("which discipline", ["Physiotherapy", "Psychology", "Occupational therapy", "Podiatry"]),
        ("what kind of practice", ["Physiotherapy", "Psychology", "Occupational therapy", "Podiatry"]),
        ("which area would you like to explore", ["Appointments", "Clinical notes", "Billing and claiming", "Kavanii AI"]),
        ("billing and claiming, or reminders", ["Appointments", "Clinical notes", "Billing and claiming", "Reminders"]),
        ("online booking or sms reminders", ["Online booking", "SMS reminders"]),
        ("set one up", ["Yes please", "Not yet"]),
        ("usage prices", ["Yes please", "No thanks"]),
        ("arrange a demo", ["Yes please", "Not now"]),
        ("book a demo", ["Yes please", "Not now"]),
    ];

    public static IReadOnlyList<string> For(string? assistantSaid)
    {
        var asked = WebsiteChatRules.LastQuestion(assistantSaid);
        if (asked.Length == 0) return [];
        foreach (var (key, replies) in Map)
            if (asked.Contains(key, StringComparison.OrdinalIgnoreCase)) return replies;
        return [];
    }
}
