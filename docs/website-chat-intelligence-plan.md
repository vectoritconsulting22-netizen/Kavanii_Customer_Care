# Website chat: marketing intelligence plan

Drafted 10 December 2026. Status: **for approval**. Nothing in this document is built yet.

This is the assessment and implementation plan for turning the website chat into a sales and marketing assistant. It
adds visitor analytics, lead capture during the chat, AI conversation analysis, configurable lead scoring and a
marketing intelligence dashboard, as the brief asks. It follows the brief's ten-point structure.

The brief was written before anyone had looked at the code. The code review changed three things:

- **Most of the sales machinery already exists.** That includes leads, deduplication, the MQL handover, the pipeline,
  first-touch attribution, the consent model and the revenue report. The plan reuses all of it, and adds no second
  lead or CRM module.
- **The brief's points table becomes configurable weights on the existing 0–100 lead score, not a second score.**
  Hot, Warm and Cold become bands on that score. This keeps the MQL handover, the explanations and the history working
  as they do today.
- **The Back Office already runs in Sydney:** Vercel `syd1` and Neon Postgres in AWS `ap-southeast-2`. So the
  analytics stays first-party in that stack, with no new tracking vendor. AI must go through Bedrock in Sydney, which
  is the one setting to confirm in production.

## Decisions needed before work starts

| # | Decision | Recommendation |
|---|---|---|
| D1 | How to treat returning visitors. One option is to remember a visitor across visits with a first-party ID only after the visitor opts in. The other is to do it by default, with a notice and an opt-out. | **Opt in.** This is what the brief says. Without consent, the visit is counted anonymously for that browser tab only. |
| D2 | Whether chat transcripts also get the stronger patient-detail masking before they are stored, or only before marketing use. | **Before marketing use only.** Transcripts are support records and staff need them intact. Medicare and IHI numbers are already masked before storage. |
| D3 | How long data is kept. | 90 days for raw page views. 13 months for sessions and anonymous visitors. Daily totals (which hold no personal data) are kept indefinitely. Chats that never became a lead: 24 months. All of these are configurable. |
| D4 | When a chat creates a lead. | Only when the visitor gives a business contact detail **and** the chat is a sales enquiry, or names a practice that isn't a customer. Support chats from customers never create leads. |
| D5 | Hot-lead alerts. | An in-app alert and an email to the lead owner, or to Sales when the lead has no owner. **No SMS alerts.** The SMS provider is offshore, and email is enough. |
| D6 | Demo booking tracking. The booking link is Calendly, which is hosted in the US. | Phase 3 records the click on the booking link only. Calendly webhooks are optional and need your sign-off, because they bring offshore data back in. |
| D7 | The production AI provider for these features. | Bedrock in `ap-southeast-2`, with the model confirmed as served in Australia (section 6). If Bedrock isn't configured, the AI features stay off and the rule-based parts still work. |

## 1. Current architecture and functionality

### Website chat (built, live once published)

- **Widget.** The widget is `wwwroot-widget/chat-widget.js`. A small loader published to Kavanii's website through
  Support → Website chat → Publish loads it on every page. Chat settings are saved in the app and apply straight away.
- **Starting a chat.** The visitor gives a name, an email and a question. The widget keeps its chat token in
  `sessionStorage` only. It sends **no** page, referrer, UTM, device or time zone details, and keeps no visitor ID.
- **Assistant.** Keyword rules answer first from public knowledge-base articles. Claude is used on the first turn only,
  and sees only that one message. It hands over to a person, or for a sales enquiry to an online salesperson or the
  booking link. That sales routing was added in the last release.
- **What is stored.** A chat becomes a `SupportTicket` (source `web-chat`) with `SupportChat` and `SupportChatSession`
  rows. These hold the visitor's name and email, but no IP address, page or source. The IP address appears only on the
  "visitor started a chat" audit row.
- **Patient details.**
  - Medicare and IHI numbers are masked **before storage**.
  - Patient words force a hand-over to a person.
  - `AiRedactor` strips emails, phone numbers, Medicare and IHI numbers and "Patient: …" details, but only from text
    sent to the AI.
- **What doesn't exist yet:**
  - The chat never creates a marketing lead.
  - There is no end-of-chat summary.
  - There is no retention or deletion of chats.
  - The widget shows no privacy notice link or marketing opt-in. It does show a warning not to share patient details.

### Marketing and sales (built)

- **Lead.** `Lead` lives in `Marketing/MarketingEntities.cs` and `LeadQualification.cs`. It has:
  - practice, contact and location details;
  - `Specialty` (the practice type), `SizeEstimate` (solo, small, medium or large) and `CurrentSoftware`;
  - the first-touch channel, landing page, referrer and five UTM fields;
  - per-channel consent with its source and date;
  - an owner, a status and a stage (new, MQL, SQL).
- **Deduplication.** Leads are matched on email, then phone, then Google place. Merges fill blanks only and are logged.
  Existing customers are recognised and skipped.
- **Score.** The score is 0–100: fit plus intent, with reasons and an AI explanation.
  - All the weights are hard-coded. The only setting is `Marketing:MqlThreshold` (default 50), and it has no UI.
  - There are no Hot, Warm or Cold bands, and no alert when a lead becomes hot.
- **Pipeline.** Demo dates (entered by staff), demo outcomes, opportunity value, close dates, next actions,
  `SalesTask` items and the daily "Today" follow-up list. Trial status syncs from billing.
- **Attribution.**
  - The public lead form takes the landing page, referrer and UTMs.
  - Trial sign-ups from the website carry their attribution and create or merge a lead.
  - First-touch and last-touch revenue reports cover leads, trials, customers, MRR, CAC and ROI by channel and campaign.
- **Consent.**
  - Consent is per channel (email, SMS, call), with an append-only consent history for subscribers.
  - Suppression lists, a signed unsubscribe link, SMS STOP handling and the campaign gate all exist.
  - There is no analytics or cookie consent.
- **Web analytics.** There are only GA4 totals (sessions by channel and landing page), Search Console and Google Ads.
  There is no first-party visitor tracking, apart from the A/B test cookie.
- **Charts.** There is no chart or map library. The charts are hand-built: HTML bar lists and SVG column charts with a
  checked colour pair. Dashboards follow one pattern (`marketingDashboard.tsx`): KPI tiles with a change and a
  drill-down, a funnel and a channel table.

### Platform (built)

- **Hosting:**
  - The app runs in a Vercel container pinned to `syd1`.
  - The database is Neon Postgres in Sydney.
  - Files are stored in Postgres.
  - Background jobs run in-process, and nightly jobs run at about 2am Sydney time.
- **AI:**
  - There are three providers: Anthropic direct (outside Australia), Bedrock (Australian when its region is
    `ap-southeast-2` or `-4`) and OpenAI (outside Australia).
  - Customer-sensitive requests are only ever routed to an Australian provider, and are refused when none is set up.
  - Token budgets and usage are recorded per purpose. Dollar costs are not.
- **Security:** a hash-chained audit log, role permissions per area, stored settings that staff can edit in the app,
  and per-IP rate limits on public endpoints.
- **Problem that affects this work, already in production:** `ForwardedHeaders` trusts no proxies, so behind Vercel the
  "client IP" is probably Vercel's address and not the visitor's. Per-IP rate limits, and any geolocation, need this
  fixed first (phase 0).

## 2. Gap analysis

| Brief item | Exists today | Gap |
|---|---|---|
| Location (country, state, city) | Nothing | Approximate location per session from Vercel's edge location headers. The IP address is never stored. |
| Postcode | Nothing | **Not recommended.** Postcodes from an IP address are wrong too often to report on. |
| Time zone, device, OS, browser | Nothing | Time zone from the widget. Device, OS and browser by parsing the user agent on the server; only the parsed result is kept. |
| New or returning visitor | Nothing | A first-party visitor ID, after opt-in (D1). |
| Referral source, UTMs, landing page | On leads and trial sign-ups only | Captured for every session. The existing channel rules (`ChannelFor`) are reused. |
| Pages visited, time on site, pricing and feature page visits | Nothing | Page views and engaged time. The page groups (pricing, features, trial) are configurable patterns. |
| Chat started and completed; demo, trial and subscription conversions | Chat counts only | Session events, linked to the chat. Trials are linked to the lead through the existing sign-up path; subscriptions through the existing billing sync. |
| Natural qualification during the chat | The AI sees only the first message | The assistant gets the conversation and what's already known, and asks at most one relevant question at a time. |
| Practice type taxonomy | `Specialty` and a guessing function | The brief's list mapped onto `Specialty`, with "allied health (general)", "specialist medical" and "ophthalmology" added. |
| GP and specialist expressions of interest | Nothing | An approved "product availability" text that the AI must use, plus an `eoi-gp` or `eoi-specialist` tag on the lead. |
| End-of-chat AI analysis | Nothing (calls have summaries) | A `chat-insights` AI purpose, run in Australia, saved as a structured record. Follows the call-summary pattern. |
| Recurring themes for product, SEO and content | Command centre (other sources) | A weekly digest of chat insights, posted as command-centre recommendations. Unanswered questions feed the knowledge-base gaps. |
| Configurable scoring with Hot, Warm and Cold | Fixed weights, MQL at 50 | A scoring rules table (defaults equal today's weights plus the new signals), configurable bands, and a settings UI. |
| Lead creation from chat | Never happens | Lead source `chat` and intent signal `chat`, through the existing save-or-merge. |
| Anonymous analytics kept apart from leads | Not applicable | Separate tables. A visitor is linked to a lead only when they identify themselves in a chat. |
| Assignment, pipeline, tasks, demos, trial tracking | Exists | Reused. Only the chat entry points are new. |
| Email and SMS follow-up with consent | Exists (Engage, consent gates) | A separate, unticked marketing opt-in in the chat, saved as consent with its source. |
| Campaign attribution | Exists for leads and trials | Chat leads use the session's UTMs, so they appear in the revenue report with no changes to it. |
| Hot-lead notifications | None | A `SalesTask`, an in-app alert and an email (D5). |
| Dashboard | Funnel and channel dashboard | A new "Website & chat" tab: maps, sources, chat trends, practice types, features, competitors, bands and funnel. |
| Privacy notice and consent management | A patient-detail warning only | A notice link, analytics choices, Global Privacy Control, the marketing opt-in, withdrawal. |
| Retention, deletion, audit, access control | Audit and access control exist; no chat retention | Retention jobs, "forget this person" erasure, new permissions. |
| Not tracking inside the app | Not applicable | The tracker runs only on origins listed as marketing websites. App origins are refused (section 3.1). |

## 3. Proposed solution architecture

```
 Kavanii website (every page)                                   Back Office (Vercel syd1)               Neon (Sydney)
 ─────────────────────────────                                  ─────────────────────────               ─────────────
 kavanii-chat.js loader ──► chat-widget.js (served by Back Office)
                              │  page view, engaged time, chat events
                              │  (sendBeacon, no cookies)
                              ├──────────► POST /api/public/visits/events ──► VisitCollector ──► WebVisitor, WebSession,
                              │                  CORS: chat origins            geo from edge          WebEvent (raw, 90 days)
                              │                  rate limited                  headers, UA parse,
                              │                                                bot filter, IP dropped
                              │  start chat + webSessionId
                              └──────────► /api/public/chat/* (existing) ──► ChatAssistant
                                                                               │  each visitor turn:
                                                                               ▼
                                                                     ChatQualifier (rules + AI, Australia only)
                                                                       known profile → next helpful question
                                                                               │  chat ends / idle 30 minutes
                                                                               ▼
                                                                     ChatInsights (AI, Australia only)
                                                                       summary, practice, software, competitors,
                                                                       pains, features, timeframe, intent, next step
                                                                               │
                                         ┌─────────────────────────────────────┼───────────────────────────────────┐
                                         ▼                                     ▼                                   ▼
                            Lead save-or-merge (existing)        LeadScoring (rules table) → band       Nightly rollups → WebDailyStat
                            source "chat", touch from session    Hot? → SalesTask + alert + email       weekly AI digest → command centre
                                         │                                     │                                   │
                                         └──────────────► Marketing → Website & chat dashboard ◄──────────────────┘
```

### 3.1 Visitor collection

- **Script.** The existing chat widget script does the collection, so the website needs no second script. It sends a
  `page_view` when a page loads (and on route changes in a single-page app), an `engaged` heartbeat every 15 seconds
  while the tab is visible (capped), and the chat events (opened, started, handed over, ended, rated, booking link
  clicked). All of these go as `navigator.sendBeacon` posts and use no cookies.
- **IDs:**
  - `sessionId`: random and kept in `sessionStorage`. It ends after 30 minutes of inactivity.
  - `visitorId`: random and kept in `localStorage`, but **only after opt-in** (D1). It's deleted when the visitor
    withdraws.
  - There is no device fingerprinting.
- **Privacy controls:**
  - The visitor's choices sit behind a small "Privacy" link in the chat panel and a one-line notice the first time.
  - Global Privacy Control and Do Not Track are honoured: when either is set, the visit is counted anonymously for the
    session only.
- **Server (`VisitCollector`):**
  - **Location.** Country, region and city come from the edge location headers Vercel adds to each request
    (`x-vercel-ip-country`, `-country-region`, `-city`). If they turn out to be missing in the container runtime, the
    fallback is an IP-to-location database file shipped inside the container (MaxMind GeoLite2), so the lookup never
    leaves the server.
  - **IP address.** Read in memory only, after the forwarded-headers fix, and never written to any marketing table.
  - **User agent.** Parsed into device, OS and browser. The raw string isn't kept.
  - **Bots.** Known crawlers and headless browsers are dropped by a user-agent list and behaviour checks (no engaged
    time, more than 50 pages a minute).
  - **Page addresses.** Query strings are reduced to the UTM fields. Other parameters, such as email addresses in a
    URL, are dropped.
- **Where it runs.** Only origins listed in a new **Marketing websites** setting (by default the same list as the chat
  origins) are accepted. Kavanii app origins are refused even if someone adds them. The in-app (Kavanii channel) chat
  never collects visit data.

### 3.2 Chat qualification (natural, not pushy)

- **`ChatQualifier`.** This runs after the existing rules and does not replace them. On each website visitor's turn it
  passes the transcript so far (redacted) and the current `ChatProfile` to the AI. The AI returns:
  - the profile fields it learned (practice name, type, practitioners, locations, software, competitors, pains,
    features, timeframe, contact preference);
  - optionally, **one** follow-up question when it fits the conversation.
- **Asking questions.** The assistant appends that question to its answer. It never asks again for something already
  in the profile. It never asks more than three qualifying questions in a chat. It never asks when the chat is about
  support, billing or a patient matter.
- **Product availability.** A **product availability** text, set in Support → Website chat, is the only source the AI
  may use for what Kavanii offers. By default it says "Allied Health: available now. GP and specialist practices:
  coming soon. Register interest." GP and specialist enquiries are tagged as expressions of interest. The AI is
  instructed never to describe features that aren't released.
- **Marketing opt-in.** When the visitor gives contact details for sales, the widget shows a separate, unticked
  checkbox: "Kavanii can email me about products and offers". An SMS checkbox appears only when a mobile number is
  given. Each is saved as consent with its source and time.

### 3.3 End-of-chat analysis

- **When.** `ChatInsights` runs when a chat ends, or after it has been idle for 30 minutes.
- **Output.** It produces a structured record: summary, practice type, pain points, features requested, competitors
  mentioned, opportunity (none, low, medium or high), intent and timeframe, recommended next action, product feedback,
  unanswered questions and follow-ups.
- **Patient details.** Before analysis, the text goes through `AiRedactor` plus a clinical-content check. If the check
  fires on the AI's output, that field is dropped and the record is flagged "clinical content removed". The record is
  also never stored for chats from existing customers about support matters; they get a support-only summary on the
  ticket instead.
- **Staff view.** It's shown on the chat's context card, on the lead, and in the handover briefing.

### 3.4 Lead creation and scoring

- **Creating the lead.** When the rule in D4 is met, `ChatLeadLink` calls the existing save-or-merge with source
  `chat`. It records a touch from the session's attribution and a `chat` intent signal, and fills only blank lead
  fields from the profile. The visitor, if remembered, and all their sessions are linked to the lead.
- **Weights.** `LeadScoring` moves today's hard-coded weights into a `LeadScoreRule` table. The defaults give the same
  scores as today, so existing leads don't move. It adds the brief's signals:

  | Signal | Default points | Notes |
  |---|---|---|
  | Opened the chat | 5 | |
  | Visited the pricing page | 10 | Once |
  | Returning visitor | 10 | Needs opt-in |
  | Asked about moving from a competitor | 15 | From chat insights |
  | Gave practice details | 15 | Two or more profile fields |
  | Asked about pricing | 15 | |
  | Gave business contact details | 20 | |
  | Requested a demo | 30 | Today's demo signal is worth 20. It stays at 20 until Marketing raises it, so existing scores don't move on release. |
  | Started a free trial | 40 | Existing trial sync |

- **Score total.** It's still clamped to 0–100.
- **Bands.** Hot is 70 or more, Warm 40–69 and Cold below 40. The thresholds are editable. MQL stays a separate,
  editable threshold (default 50), so the handover works unchanged.
- **Becoming hot.** When a lead enters the Hot band, the system creates a `SalesTask` for its owner (or the Sales
  queue), sends an in-app alert and an email, and records it in the lead's history. Only one alert is sent per lead per
  14 days.

### 3.5 Dashboard and insights

- **Nightly rollups.** A nightly job builds `WebDailyStat` from raw events, by date, source, channel, campaign, region,
  practice type and device. These are counts only, so the dashboard stays fast and keeps working after raw events are
  deleted.
- **Weekly digest.** A weekly AI digest (Australia only) reads the last week's chat insights, in aggregate and without
  names. It writes up to five recommendations into the command centre (source `website-chat`) for content, SEO, product
  and campaigns. Unanswered questions become knowledge-base gap suggestions.

## 4. Database and API changes

All changes are EF Core migrations applied at start-up, as they are today.

**New tables**

| Table | Main columns | Kept for |
|---|---|---|
| `WebVisitor` | Id; FirstSeenUtc; LastSeenUtc; Visits; ConsentState; LeadId (nullable) | 13 months after the last visit |
| `WebSession` | Id; VisitorId (nullable); StartedUtc; EndedUtc; LandingPath; ReferrerHost; Channel; Utm×5; Country; Region; City; TimeZone; Device; Os; Browser; Pages; EngagedSeconds; SawPricing; ChatId; LeadId; IsBot | 13 months |
| `WebEvent` | Id; SessionId; AtUtc; Kind; Path; Title; Value | 90 days |
| `WebDailyStat` | Date; Dimension; Key; Sessions; Visitors; Chats; Leads; Demos; Trials | Indefinitely (no personal data) |
| `ChatProfile` | ChatId; profile fields (as in 3.2); QuestionsAsked; UpdatedUtc | Same as the chat |
| `ChatInsight` | ChatId; LeadId; the fields in 3.3; Model; CreatedUtc; ClinicalRemoved | Same as the lead, or the chat if there is no lead |
| `LeadScoreRule` | Key; Label; Points; Enabled; Cap | Configuration |
| `LeadScoreBand` | Hot; Warm thresholds; AlertCooldownDays | Configuration (stored settings) |

**Changed tables**

- `SupportChatSession`: `WebSessionId` (nullable).
- `Lead`: `Band`, `BandChangedUtc`, `PractitionerCount` (nullable; `SizeEstimate` is derived from it) and
  `LocationCount`.
- `LeadSources.Chat`, `IntentSignals.Chat` and the new score reason keys.

**New endpoints**

| Endpoint | Who can call it | Purpose |
|---|---|---|
| `POST /api/public/visits/events` | Anonymous; marketing website origins; rate limited | Collects events in batches |
| `POST /api/public/visits/consent` | Anonymous | Records the visitor's analytics choice |
| `GET /api/marketing/web-insights` (+ `/drill`) | `marketing.web-insights:view` | Dashboard data |
| `GET/PUT /api/marketing/scoring` | View: marketing view. Edit: `marketing.scoring:edit` | Weights, bands and alerts |
| `GET /api/support/chats/{id}/journey` | Support tickets view | Pages and source for the staff context card |
| `POST /api/marketing/people/forget` | `marketing.oversight:edit` | Erases a person by email or phone (section 8) |

**Changed endpoints**

- `/api/public/chat/start` takes an optional `webSessionId` and opt-in choices.
- `/api/public/chat/config` adds the notice link and the product availability text.

**New permissions**

- `marketing.web-insights:view`, given to the Marketing and Sales presets.
- `marketing.scoring:edit`, given to the Marketing lead and admins.

## 5. External services

| Service | Need | Status |
|---|---|---|
| Vercel edge location headers | City-level location | Included with Vercel, no cost. Must be verified in the Container runtime (phase 0). |
| MaxMind GeoLite2 (fallback only) | Location if the headers are missing | A free licence; the file is shipped inside the container and updated monthly. No data leaves the server. |
| AWS Bedrock, `ap-southeast-2` | Chat qualification, insights, digest | Supported by the code. Production setup to be confirmed (D7). |
| User-agent parser (NuGet, e.g. UAParser) | Device, OS and browser | A library, not a service. |
| Calendly | Booking link | Already in use. Webhooks are optional (D6). |
| SMTP provider (existing) | Hot-lead emails | Already in use. Its hosting region should be checked; see section 6. |

**No new third-party tracker, tag manager or advertising pixel.** Nothing collected here is sent to Google, Meta or
other ad platforms. GA4 stays on the website as it is, and receives no chat data.

## 6. Australian data residency assessment

| Data or processing | Where | Verdict |
|---|---|---|
| Visit, chat, insight and lead records | Neon Postgres, AWS Sydney | ✅ At rest in Australia |
| API processing | Vercel container, `syd1` | ✅ Computed in Sydney. Note: Vercel's edge network ends HTTPS at the edge location nearest the visitor, so the request of a visitor overseas passes through an overseas edge in transit. This is normal for any website, and nothing is stored there. |
| Location lookup | Vercel edge (headers) or a database file inside the container | ✅ No third party |
| AI qualification, insights and digest | Bedrock `ap-southeast-2`, through the existing router as customer-sensitive | ✅ **if** production has Bedrock configured, and the model is invoked in Sydney (or through a cross-region profile limited to Australia) rather than a global inference profile. To be checked in the AWS console before go-live. The router already refuses non-Australian providers for these purposes. |
| Hot-lead email | Existing SMTP provider | ⚠ Depends on the provider. Alerts contain a lead name and link only, with no chat content. |
| Booking (Calendly) | US | ⚠ The visitor chooses to go there. No Back Office data is sent. Webhooks would need approval (D6). |
| SMS (Engage) | Existing provider (likely offshore) | ⚠ Unchanged. Not used for alerts (D5). |

Settings to enforce in production:

- `Ai:AllowedRegions=ap-southeast-2`.
- Mark `chat-qualify`, `chat-insights` and `chat-digest` as customer-sensitive in code, so they can never be routed
  offshore even if a setting changes.

## 7. Dashboard wireframes

Marketing → **Website & chat** follows the existing dashboard pattern: KPI tiles with drill-downs, few words, and charts
built in our own SVG style. There is no new chart library. The state map is a single SVG file of Australia.

```
┌ Website & chat ─────────────────────────────── [Last 30 days ▾] [State ▾] [Practice type ▾] [Source ▾] [Campaign ▾] [Band ▾] ┐
│ ┌ Visitors ─┐ ┌ Chats ────┐ ┌ Qualified ┐ ┌ Hot leads ┐ ┌ Demos ────┐ ┌ Trials ───┐                                     │
│ │ 2,486     │ │ 384       │ │ 96        │ │ 14        │ │ 32        │ │ 21        │   each tile: change vs previous      │
│ │ ▲ 18.5%   │ │ ▲ 24.2%   │ │ ▲ 9%      │ │ ▲ 3       │ │ ▼ 2       │ │ ▲ 5       │   period; click opens drill-down     │
│ └───────────┘ └───────────┘ └───────────┘ └───────────┘ └───────────┘ └───────────┘                                     │
│ ┌ Where visitors are ──────────────────────┐ ┌ Funnel ─────────────────────────────────────────────┐                    │
│ │   [Australia map shaded by state]        │ │ Visitors     ████████████████████████████ 2,486    │                    │
│ │                                          │ │ Chats        █████ 384  (15%)                      │                    │
│ │   Top cities          sessions  chats    │ │ Qualified    ██ 96   (25% of chats)                │                    │
│ │   Sydney              ████ 612    88     │ │ Demos        █ 32                                  │                    │
│ │   Melbourne           ███ 540     71     │ │ Trials       ▌ 21                                  │                    │
│ │   Brisbane            ██ 301      40     │ │ Customers    ▏ 6                                   │                    │
│ └──────────────────────────────────────────┘ └─────────────────────────────────────────────────────┘                    │
│ ┌ Sources ────────────────────────────────┐ ┌ Chats per week ─────────────────┐ ┌ Leads by band ──────────────┐         │
│ │ Channel   Sessions  Chats  Leads  Conv  │ │  ▁▃▅▄▆▇█▆  (columns)            │ │ Hot  ███ 14                 │         │
│ │ Organic   1,120     160    41     3.7%  │ │                                 │ │ Warm ███████ 38             │         │
│ │ Paid        480      90    28     5.8%  │ │                                 │ │ Cold ████████████ 61        │         │
│ │ …                                       │ └─────────────────────────────────┘ └─────────────────────────────┘         │
│ └─────────────────────────────────────────┘                                                                             │
│ ┌ Practice types ───────┐ ┌ Features asked about ─┐ ┌ Competitors mentioned ┐ ┌ Pain points ──────────┐                 │
│ │ Physio      ██████ 41 │ │ AI Scribe    ██████ 52 │ │ Cliniko    ██████ 22  │ │ Price      █████ 19  │                 │
│ │ Psychology  ████ 27   │ │ Online book. ████ 33   │ │ Nookal     ███ 11     │ │ Support    ███ 12    │                 │
│ │ GP (EOI)    ██ 9      │ │ Billing      ███ 24    │ │ Halaxy     ██ 7       │ │ Speed      ██ 8      │                 │
│ └───────────────────────┘ └────────────────────────┘ └───────────────────────┘ └──────────────────────┘                 │
│ ┌ Missed opportunities ───────────────────────────┐ ┌ Recommendations (AI, weekly) ─────────────────────────────┐       │
│ │ Unanswered questions (12) · Chats with no reply │ │ • 9 chats asked about Medicare claiming: add a page …     │       │
│ │ from Sales (3) · Hot leads with no task (1)     │ │ • Paid "physio software" leads convert at 2× organic …    │       │
│ └─────────────────────────────────────────────────┘ └───────────────────────────────────────────────────────────┘       │
└──────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────┘
```

- **Drill-downs.** Every bar, tile and table row opens a list. From the list a user can open the session journey, the
  chat or the lead, depending on their role.
- **Anonymous totals.** Users without lead access see the totals only.
- **Staff chat context card.** It gains a **Journey** section: source and campaign, city, device, pages viewed with
  times, and returning visits. It also gains a **Profile** section with the fields the assistant has learned.

## 8. Privacy, security and compliance

- **Notice (Australian Privacy Principle 5).** The chat panel links to Kavanii's privacy policy and shows a one-line
  collection notice. **Kavanii's privacy policy on the website needs a new section** covering website analytics and
  chat. That is a content and legal task outside this repository.
- **Visitor choices.**
  - Analytics: anonymous for the session (the default), or "remember me" (opt-in).
  - Marketing email and SMS: separate, unticked opt-ins.
  - Declining anything never blocks the chat.
  - Global Privacy Control and Do Not Track are honoured.
- **Direct marketing (Australian Privacy Principle 7 and the Spam Act).**
  - Consent is recorded with its source ("website chat, 10 Dec 2026"), as the existing consent model needs.
  - Public details and chat contact details are not consent.
  - The existing unsubscribe, STOP and suppression handling applies unchanged.
- **Health information.**
  - Patient and clinical content is masked before AI use and kept out of insights, totals and lead fields (3.3).
  - Medicare and IHI numbers stay masked before storage.
  - Insights flag any removal so staff can check.
- **Not tracking in the app.** Collection is limited to the origins of the marketing websites (3.1). The authenticated
  Kavanii app never loads the tracker.
- **Nothing sent to ad platforms.** No server-side conversion API is added in this plan.
- **Retention.** Jobs run nightly with the periods in D3, set in Admin → Settings.
- **Erasure.** "Forget this person" deletes the visitor and their sessions, chat profiles and insights. It anonymises
  the chat transcript (name, email, phone) and the lead, and keeps the suppression entry so they aren't contacted
  again. Every erasure is audited.
- **Access.**
  - Anonymous totals: `web-insights:view`.
  - Person-level journeys: existing lead or support access.
  - Scoring: `scoring:edit`.
  - Changes to scoring and retention settings are audited.
- **Security.** Public collection is rate limited per IP (which needs the phase 0 fix), takes batched and size-capped
  bodies, and is protected by the same origin check as the chat.

## 9. Estimated costs

The volumes assumed are those in the brief's example: about 2,500 visitors, 10,000 page views and 400 chats a month.
The figures are rough and in USD.

| Item | Estimate | Notes |
|---|---|---|
| Database storage | Under 1 GB a year | Raw events about 40 MB a month before the 90-day purge. Negligible. |
| Database compute | $0–30 a month | **The main unknown.** Constant page-view writes stop Neon from scaling to zero when idle. Events are batched (one write per page) to limit this. Check after phase 1. |
| Vercel requests | Negligible to small | About 30–50k small requests a month. Container runtime pricing to be checked on the current plan. |
| AI: chat qualification | About $45 a month on Opus 5.5; about $1 on Haiku 5.5 | About 6 turns × 3k input + 300 output tokens per chat, plus thinking. |
| AI: end-of-chat insights | About $13 a month on Opus 5.5; under $1 on Haiku 5.5 | About 4k input + 800 output tokens per chat. |
| AI: weekly digest | Under $2 a month | |
| GeoLite2 (fallback only) | Free | |
| Build effort | About 5–7 developer-weeks | See section 10. |

- **Pricing basis.** AI prices are the Claude API list prices (Opus 5.5 $4 in / $20 out, Haiku 5.5 $0.10 / $0.50 per
  million tokens). Bedrock bills separately and its Sydney prices should be checked.
- **Model choice.** Recommendation: Haiku 5.5 for qualification, which needs speed and runs on every turn, and Opus 5.5
  for insights and the digest, where quality matters. Each is a per-purpose setting.
- **Budgets.** Token budgets use the existing per-purpose monthly budgets.

## 10. Phased implementation plan

Each phase ships on its own, behind a setting (`Chat:Intelligence:*`), and can stay off in production until it's
approved.

| Phase | Scope | Size |
|---|---|---|
| **0. Groundwork** | Trust Vercel's proxy for forwarded headers, so rate limits see the real IP. Check that the location headers arrive in the container. Confirm Bedrock in Sydney (D7). Add permissions and settings. Add the privacy notice link and the "Privacy" panel to the widget. | 2–3 days |
| **1. Visitor analytics** | Collection in the widget; the collector endpoint, tables, bot filter and user-agent parsing; consent choices and GPC; nightly rollups and retention; the staff **Journey** card; a first dashboard (KPIs, sources, locations, pages). | 7–9 days |
| **2. Chat intelligence** | Link chats to sessions; `ChatProfile` and `ChatQualifier` (no repeated questions, at most three, never on support or patient matters); practice taxonomy; product availability text and GP and specialist interest; `ChatInsights` at the end of each chat; the **Profile** card. | 7–9 days |
| **3. Leads and scoring** | Chat to lead (D4) with save-or-merge and the marketing opt-ins; the scoring rules table with today's weights as defaults (no score changes for existing leads); bands; the scoring settings page; hot-lead task, alert and email; booking-link click tracking; trial and subscription linking through the existing sync. | 6–8 days |
| **4. Dashboard and insights** | The full dashboard (map, funnel, practice types, features, competitors, pains, bands, missed opportunities); filters and drill-downs; the weekly AI digest into the command centre; unanswered questions into knowledge-base gaps. | 6–8 days |
| **5. Privacy completion** | "Forget this person" erasure; retention settings UI; audit review; a privacy impact assessment write-up for Kavanii's records; a draft of the privacy policy section for legal review. | 3–4 days |

**Existing features left unchanged.** Brand colours and fonts (the widget keeps its configurable colour), subscription
and pricing, trial sign-up, the current chatbot rules and routing, and the core Kavanii app are not changed. The only
website change is the loader script that is already published. Linking trials to visits needs no change to the website:
it matches through the lead's email in the existing sign-up flow.

## 11. Testing and acceptance criteria

**Automated tests** use the existing xUnit suite and run on every change:

- **Collector:** CORS refusal for app origins; rate limit; query strings reduced to UTMs; the IP address never stored;
  bots dropped; batch size caps; GPC forcing anonymous mode; no visitor ID without opt-in.
- **Channels and rollups:** channel classification matches `ChannelFor`; rollups give the same totals as the raw data.
- **Qualifier:** no repeated questions; at most three; no questions on support or patient chats; GP enquiries get the
  approved text and the interest tag.
- **Insights:** patient and clinical content never reaches insights or lead fields (a fixture set of realistic
  messages).
- **Leads:** chat to lead follows the D4 rule; customers are recognised; merges fill blanks only; consent is saved with
  its source only when ticked.
- **Scoring:** existing leads score the same after the migration (a snapshot test over current fixtures); band changes;
  the alert cooldown.
- **Retention and erasure:** purges respect the periods; erasure removes or anonymises every linked row and is audited.
- **Permissions:** each new endpoint refuses roles without access.

**End-to-end (staging website plus staging Back Office):**

1. A visitor lands from `?utm_source=google&utm_medium=cpc&utm_campaign=physio-…` and views pricing. The session shows
   the source, campaign, city, device and pricing visit within one minute.
2. The visitor opens the chat, says they run a 6-practitioner physio clinic on Cliniko and asks for a demo. The
   assistant answers, asks at most one relevant question per turn, and offers sales or the booking link.
3. They give a business email and tick the marketing opt-in. A lead is created (or merged): source chat, specialty
   physiotherapy, about 6 practitioners, software Cliniko, campaign attributed, email consent with source. It reaches
   Hot, and the owner gets a task, an alert and one email.
4. The chat ends. An insight appears with the summary, competitor and next action, and with no patient details even
   when a test message included some.
5. The dashboard shows the visit, chat, lead and band in each chart, and each drill-down reaches the record.
6. A visitor with GPC on is counted for that session only, and no `localStorage` ID exists.
7. "Forget this person" removes the journey and insights, anonymises the lead and transcript, and keeps the suppression
   entry.
8. Loading the Kavanii app with the script added by mistake sends nothing (origin refused).

**Acceptance** for each phase:

- All tests pass and the end-to-end steps for that phase pass on staging.
- No change to existing scores, chat behaviour or trial sign-up beyond what the phase adds.
- The dashboard loads in under 2 seconds for 90 days of data.
- The AI cost for that phase is within the section 9 estimate over the first two weeks.
