# Marketing and sales platform: gap assessment and backlog

Reviewed 4 December 2026. This compares the Back Office as it stands with the *Kavanii AI-powered digital marketing and
sales automation* brief, and sets out what to build, in what order. Keep it up to date as items ship.

Status key: **Done** (real logic, end to end), **Partial** (some of it, or manual where the brief wants automation),
**Missing**, **Simulated** (the screen works but nothing leaves the Back Office).

## 1. Summary

The Back Office already covers much of the brief's foundations. It is a single-business application for Kavanii (there
is no multi-tenancy to remove). It has editable roles, mandatory MFA, encrypted settings, an audit log, AI token budgets
and Australian-hosted AI for customer data. It also has a strong consent layer: consent records, suppression, signed
unsubscribe, SMS STOP and a gated, consent-checked outbound call path.

It already has these working pieces:
- Google Places prospect research with website contact finding.
- Lead scoring and MQL handover.
- Nurture sequences.
- An SEO crawler with drafted page fixes.
- Search Console keyword snapshots.
- AI content with claim checks.
- Website publishing through GitHub.
- A trial pipeline.
- Stripe billing with MRR, ARR and churn.

The biggest gaps are the ones that tie marketing to the 100-customer goal:
- **No closed loop.** Leads link to the billing account they became, but no report joins that to revenue. So there is
  no revenue, CAC or ROI by channel or campaign.
- **No growth target.** The forecast projects MRR, not customers, and has no lead → demo → trial → paid funnel or pace
  alerts.
- **No central brand and product profile.** Each AI feature uses its own scraps (SEO brand text, Studio forbidden terms,
  campaign briefs), and the marketing AI isn't grounded in Kavanii's real feature list.
- **No command centre.** Recommendations live in separate screens with no shared priority, approval or outcome
  tracking.
- **No paid data or publishing providers.** There's no keyword volume, rank or backlink data provider. Social, Mailchimp
  and ads changes aren't connected. Social posting is simulated.

## 2. Status by section of the brief

| § | Area | Status | What exists | Main gap |
|---|---|---|---|---|
| 3 | Single-business architecture | Done | No tenant code. One encrypted settings store. Editable roles, with built-in Marketing manager, SEO specialist, Content manager, Sales manager, Sales rep and Read-only roles and separate SEO and Content permissions. | — |
| 4 | Brand and business configuration | Missing | Fragments: `SeoSettings.BrandInfo`, `StudioSettings.ForbiddenTerms`/`Disclaimer`, the sender identity in Settings, and the support knowledge catalogue (which has a "not available" list). | One profile for products, features (available or coming soon), ICPs, specialties, regions, approved claims, restricted terms, voice, logos and targets. Marketing AI grounded in it. |
| 5 | Strategy, channel mix, budget | Missing | Campaign briefs (`MarketingProgram`) with objective, audience, budget and an AI plan. | Annual, quarterly and monthly strategy, channel mix, budget allocation and a marketing calendar. |
| 6 | Keyword research | Partial | Ideas from real Search Console queries (positions 4–30) and from the brand text. Approve to track. Never invents volumes. | Volume, CPC, difficulty, intent, clusters and competitor keywords. Needs a data provider. |
| 7 | Competitor intelligence | Partial (manual) | Competitor records. AI brief from pasted text. Mentions found in recorded AI answers. | Automatic discovery and monitoring of keywords, ranks, backlinks and ads. Needs a provider. |
| 8 | Keyword-to-page mapping | Done | Keyword register with target and ranking page from Search Console, how many pages show, cannibalisation, and an "update the existing page" warning before drafting. | Ownership by person. |
| 9 | Technical SEO | Partial (real) | Crawler with about 35 checks, including crawl depth, orphans, redirect loops, canonicals, sitemap validation, HTTPS and certificate expiry, and PageSpeed and Core Web Vitals. Impact and fix on every finding. Scheduled, with alerts. | Structured-data validation. Applying fixes (today it's a CSV export). |
| 10 | Existing page optimisation | Partial (real) | AI drafts title, meta and H1 for flagged pages, shown before and after, with an approval workflow. Search Console movers. | H2/H3, CTA changes. Publishing approved changes. (Low-CTR, positions 4–20, declining pages and before/after measurement are built.) |
| 11 | Internal linking | Partial | Broken internal links, inlinks per page, orphan pages, and anchor suggestions for pages being refreshed. | Full link graph view, pillar and cluster pages. |
| 12 | AI content and publishing | Done (website), Simulated (social, email and ads in Studio) | Studio: 8 channels, claim and length checks, two-person approval, scheduling, version history. Blog and landing pages publish to GitHub. | Content calendar and strategy, FAQ and comparison types, references and structured data. The Content tab skips the Studio checks. |
| 13 | Content refresh and decay | Done | Decay from Search Console page trends, a refresh queue, before and after from the first full period after the refresh, link suggestions. | — |
| 14 | Backlinks and outreach | Partial | Manual or imported backlink list. Live, lost and rel checks with re-checking and alerts. Generic idea types. Outreach draft (never sent). | Discovery, competitor gap, quality scoring. Sending outreach with follow-ups and response tracking. |
| 15 | Rank tracking | Built (needs DataForSEO) | Search Console snapshots, plus DataForSEO: true Google AU rank by device for tracked keywords (ranking URL, SERP features), keyword volume, CPC, difficulty and intent, competitor keywords and the backlink gap, within a monthly budget and check limit. | A DataForSEO account. Local (map pack) ranks only if GBP goes ahead. |
| 16 | Local SEO and Google Business Profile | Built, off until eligible | GBP updates (drafted, approved, posted), review sync and replies, profile performance, behind an eligibility switch. | Confirm eligibility; citations. |
| 17 | Reviews and reputation | Partial | Google reviews through Places, kept as a daily history (400 days) with trends, new-review alerts and AI sentiment. AI reply drafts. Compliant review-request campaigns. GBP replies when GBP is on. | Other platforms (Capterra, G2: limited APIs). |
| 18 | AI search visibility | Partial (manual answers) | Questions, one-click asks and pasted answers as before; plus AI referral traffic from GA4, a robots.txt check for AI crawlers and an llms.txt draft that someone else approves before it's published. | Automated answer checks only through an approved provider. |
| 19 | Paid advertising | Built (needs API access) | Google Ads waste detection, negative keywords, budget and pause suggestions applied only after approval (autopilot: negatives only), a monthly budget cap, the ads stop and before/after audit. Microsoft, Meta and LinkedIn spend by API. | Google Ads standard access and the platform apps. |
| 20 | Social media | Built (needs app review) | Approved Studio posts publish to LinkedIn, Facebook and Instagram once each is connected (simulated until then), with a comments inbox and replies sent only by a person. | LinkedIn and Meta app review; listening. |
| 21 | Lead generation | Done | Google Places search by specialty and area. Website contact finder. Source and date kept. Review before a lead is created. Duplicates and existing customers excluded. Public details aren't treated as consent. | Services, locations and "recommended approach" as fields. Other data sources. |
| 22 | CRM and pipeline | Partial | Lead statuses, scoring and MQL handover, owner and next action, event history, won-lead to account linking. | The brief's stages (interested, demo completed, trial active/expired, proposal). Opportunity value, close date, lost reason, demo scheduling, a daily task list, pipeline forecast. |
| 23 | AI sales calling | Built, locked | Campaigns, qualification, demo booking, call summaries, retries and Do Not Call Register washing, on top of the existing gate. Nothing dials until an admin completes the compliance sign-off. | The sign-off itself; a DNCR wash subscription. |
| 24 | Email marketing | Built (needs Mailchimp) | SMTP sends and sequences as before; Mailchimp audience sync of consented subscribers, tag broadcasts as Mailchimp campaigns with reports, and unsubscribe, cleaned and profile webhooks. | A Mailchimp account; A/B subject tests. |
| 25 | SMS | Done (Twilio), Simulated without it | Sender prefix, STOP handling, AU-mobile only, segment counts. | Delivery callbacks, reply tracking, cost in dollars. |
| 26 | Landing pages and A/B testing | Missing | Landing pages publish to the website. GA4 sessions and key events. | Variants, traffic split, significance, funnel and form-abandonment tracking. |
| 27 | Trials and conversion | Done | Billing sync from Kavanii (business data only). Onboarding steps and last-active synced from Kavanii. Trial lanes and likelihood. Welcome, education, expiry and conversion sequences by trial state. Conversion, churn, MRR and ARR. | — |
| 28 | Revenue attribution | Partial | First-touch UTMs on leads, channel derived. Leads, MQLs and cost per lead by source and campaign. | A public UTM and form capture endpoint for the website, revenue, CAC, ROI and LTV by channel and campaign, first-, last- and multi-touch. |
| 29 | Growth target and forecast | Missing | MRR forecast from churn, conversion and new trials. | 100 customers by 31 Dec 2027: required leads, demos and trials per month, actuals against target, forecast date, pace alerts. |
| 30 | AI command centre | Done (v1) | One prioritised recommendation list with reason, evidence, impact, cost, approval, status and outcome, fed by SEO, content, follow-ups, trials, pace, jobs, search opportunities, decay and usage. Marketing tools in Ask. | AI-written recommendations beyond these rules. |
| 31 | Automation and autopilot | Partial | Advisory, approval and autopilot per activity; emergency stops for publishing, outbound and ads; job list with run history, retries and failure alerts; usage caps. | Weekly and monthly reviews. Autopilot for ads (no ad write actions yet). |
| 32–33 | Integrations and costs | Partial | Settings for OpenAI, GitHub, Twilio, SMTP, Microsoft 365, Google and Google Ads, encrypted and Admin-only. Tests for some. AI token budgets per feature. | Tests for Google and Ads. Dollar costs. SMS, email and image usage. Monthly caps and alerts. |
| 34 | Dashboards | Partial | Home: MRR, ARR, paying accounts, churn, trial conversion, needs attention. | Marketing KPIs, funnel, CAC and ROI, progress to 100 customers. Charts with date ranges (no chart library yet). |
| 35 | Navigation | Partial | Growth group with 5 areas. Admin → Settings. | Strategy, Automation, Command centre and Growth target homes. Kept within the existing groups where possible. |
| 36 | Security and compliance | Done (core) | RBAC, MFA, encrypted secrets, HSTS, consent and suppression, AI data residency. | Retention rules, data export and deletion, compliance sign-off before outbound automation. |
| 37 | Errors and audit | Partial | Audit log (secrets never stored). Friendly API errors. | Notification centre (cause, fix, retry, acknowledge). Audit search and export. (Job failures now show in the command centre with retry.) |
| 39 | Excluded (tenancy, agency, e-commerce) | Not present | — | Nothing to remove. |

### Defects and inconsistencies found

1. **Content checks:** drafts made on the Content tab skip the Studio claim and length checks. Route them through
   `StudioRules`. *Fixed with item 1: Content drafts now run the claim and brand-profile checks, and errors block approval.*
2. **Outbound AI calls:** the gate reads the `CallConsent` table but not the lead's own consent and do-not-call flags.
   Check both. *Fixed: the gate reads the lead's call consent, and any lead with the number marked Do Not Call or do not
   contact, or a suppressed number, blocks the call.*
3. **Trial engagement:** onboarding % and last-active are entered by hand. They should come from the Kavanii service API.
   *Fixed with item 11: synced hourly from Kavanii, and on demand from the trial.*
4. **Website leads:** lead capture needs a staff login, so website forms can't record UTMs. Add a public, rate-limited,
   spam-protected capture endpoint. *Fixed with item 3: `POST /api/public/leads`.*
5. **Rank wording:** Search Console's average position is labelled like a rank. Label it "average position (Search
   Console)" until true rank tracking exists. *Fixed: "Avg. position" everywhere, explained as an average, not a rank.*
6. **Connection tests:** Google and Google Ads have no connection test in Settings. *Fixed with item 12: each makes one
   read-only call (Places, Search Console, Analytics; Ads campaigns for yesterday) and reports what answered.*
7. **Job failures:** failed nightly jobs only go to the server log. Nobody sees them in the app. *Fixed with item 7:
   every run is recorded, retried, audited, emailed to the alert address and listed in the command centre.*

## 3. Prioritised backlog

Sizes: S (days), M (1–2 weeks), L (2–4 weeks). "Provider" marks items that need a paid service or a platform approval
before they can be built for real.

### Phase 1: measure the goal and act on it (no new paid providers)

| # | Item | Size | Why first | Acceptance |
|---|---|---|---|---|
| 1 | **Kavanii brand and product profile** (Settings): products and features marked available or coming soon, ICPs, specialties, regions, approved claims, restricted terms, voice, logos, targets. Seeded from the knowledge catalogue. Every marketing AI prompt is grounded in it. | M | Every generated word depends on it. Stops unbuilt features being promoted. | One profile; Studio, SEO, content, visibility and email drafts use it; a draft that names a "coming soon" feature as available is flagged. |
| 2 | **Growth target and funnel forecast**: target 100 active customers by 31 Dec 2027; editable conversion rates and churn; required leads, MQLs, demos and trials per month; actuals from leads and billing; forecast date; pace alerts. Extends the MRR forecast. | M | The single number the brief is built around. | Target page shows actual vs required by month; an alert raises when below pace; estimates are labelled as estimates. |
| 3 | **Closed-loop attribution**: public lead capture for website forms (UTMs, dedupe); join won leads to billing MRR; revenue, new customers, CAC and ROI by channel and campaign; first- and last-touch; an "unattributed" bucket shown plainly. | L | Without it, budget decisions are based on traffic, not customers. | A trial from a tagged link shows its revenue under that campaign; unattributed revenue is visible. |
| 4 | **Pipeline stages and opportunities**: add interested, demo booked/completed, trial active/expired, proposal, not interested, follow-up; opportunity value, expected close, lost reason; demo scheduling; a daily follow-up list. | M–L | The funnel in item 2 needs these stages to count. | Each stage counts in the forecast; the daily list shows due follow-ups per owner. |
| 5 | **Executive marketing dashboard**: progress to 100, funnel, leads by source, cost per lead, CAC, marketing-sourced MRR, with date ranges. Adds a small chart library. | M | Makes items 2–4 visible. | Home or Results shows the funnel and progress with drill-down to records. |
| 6 | **Command centre v1**: one Recommendation record (action, reason, evidence, area, impact, cost, priority, automation eligibility, approval, status, outcome) fed by SEO findings and drafts, due follow-ups, at-risk trials, pace alerts and failed jobs. Approve, reject, schedule or do it from one list. Marketing tools added to Ask. | L | Turns the separate screens into one daily plan. | Today's list is ordered by priority; each item links to evidence; outcomes are recorded. |
| 7 | **Automation controls**: advisory, approval and autopilot mode per activity; a global emergency stop for publishing, outbound messages and ads; a job list with run history, retries and failure alerts. | M | Needed before anything runs on autopilot. | One switch stops all outbound and publishing within a minute; failed runs show in the app. |
| 8 | **Search Console opportunities and keyword-to-page register**: query and page data; high-impression/low-CTR pages; positions 4–20; declining pages; ranking URL per keyword; cannibalisation (two pages for one query); "update the existing page" suggestion before new drafts. | M | Biggest free SEO win; Search Console is already connected. | Each view lists pages with numbers and a suggested action; drafting a topic that has a page suggests updating it. |
| 9 | **Technical SEO additions**: PageSpeed Insights and Core Web Vitals (free API), orphan pages, crawl depth, redirect loops, self-canonical, sitemap validation, SSL expiry; impact and fix fields on findings. | M | Cheap, measurable. | New checks appear with impact and fix text; PageSpeed scores stored per page over time. |
| 10 | **Content refresh and internal links**: decay detection from Search Console page trends; refresh queue; before/after measurement; internal link suggestions from the crawl graph and keyword register. | M | Existing pages are the fastest ranking gains. | A declining page enters the queue with the evidence; link suggestions name source, target and anchor. |
| 11 | **Trial lifecycle**: sync onboarding progress and last-active from Kavanii; welcome, education, expiry and conversion sequences enrolled by trial state. | M | Trial-to-paid is the last step to a customer. | A new trial gets the welcome sequence; an expiring trial gets the reminder; activity comes from Kavanii. |
| 12 | **Usage and cost**: estimated dollars for AI tokens, images, SMS and email; monthly caps and alerts; tests for Google and Ads connections. | S–M | Keeps running costs predictable. | Settings shows month-to-date spend per service; a cap stops further use with a clear message. |
| 13 | **Roles**: add Marketing manager, SEO specialist, Content manager, Sales manager, Sales rep and Read-only as built-in roles; split marketing permissions (SEO, content, campaigns, sales). | M | Safe delegation as the team grows. | Each role sees only its areas; tests cover the matrix. |
| 14 | **Fix the defects** in section 2. | S | — | Each has a test. |

### Phase 2: execution channels (mostly needs a provider or approval)

| # | Item | Provider / approval | Notes |
|---|---|---|---|
| 15 | Keyword volume, CPC, difficulty; true rank tracking (device and location, SERP features, competitor ranks); competitor keywords; backlink gap | DataForSEO (pay as you go) and/or Google Ads Keyword Planner | One provider covers keywords, SERP and backlinks; avoids paying for Semrush or Ahrefs as well. |
| 16 | Mailchimp for bulk email (audience sync, campaigns, unsubscribe and bounce webhooks) | Mailchimp plan | Or keep SMTP and add bounce handling. Decide before building. |
| 17 | Social publishing (LinkedIn page, Facebook page, Instagram) and inbox | LinkedIn and Meta developer app review | Replaces today's simulated posting. |
| 18 | Paid ads: waste detection, negatives, budget suggestions; approved changes within budget caps; Microsoft, Meta and LinkedIn spend by API | Google Ads API standard access; platform apps | Read-only recommendations first, then approved changes. |
| 19 | Backlink outreach: send from Microsoft 365 with approval, follow-ups, reply tracking | Microsoft Graph Mail.Send (already used for support) | Individual emails only, never bulk. |
| 20 | Conversational AI sales calls: campaigns, qualification, demo booking, summaries, retries | Twilio; **compliance sign-off** (Spam Act, Do Not Call Register Act and telemarketing standard, state call-recording rules); Do Not Call Register washing | Stays off until signed off. The existing gate is the base. |
| 21 | Landing page A/B tests: variants, traffic split, significance, winner deployment | Depends on the website stack (GitHub-published site) | Needs a split mechanism at the site or edge. |
| 22 | Google Business Profile and local rankings | GBP eligibility (Kavanii must qualify) | Otherwise focus on geographic pages and directories. |
| 23 | Reviews beyond Google, sentiment and trends | Platform access (Capterra, G2 and others have limited APIs) | Keep a snapshot history of Google reviews first (no provider needed). |
| 24 | AI visibility automation, cited sources | Only through an approved provider; otherwise stays manual | The brief forbids presenting AI API answers as public search results. |
| 25 | Strategy and channel-mix planner with budget reallocation | Uses items 3 and 5 data | Recommendations based on customers and revenue, not traffic. |

### Not to build

Multi-tenancy, agency, white-label and e-commerce features (brief §39). None exist today.

## 4. Decisions

Decided 4 December 2026:
- Build Phase 1 items 1–3 first (brand and product profile, growth target, closed-loop attribution).
- Phase 2 plans for **DataForSEO** as the keyword, rank and backlink data provider.

Built (Phase 1 items 1–3):
- **Brand and product profile:** Admin → Settings → Brand & product. Seeded from the Ask Kavanii catalogue. Studio,
  Content, competitor briefs, AI visibility suggestions, review replies and SEO text are written from it. Drafts that
  present a coming-soon or unoffered feature as available, or use a restricted word, can't be approved. Logos and brand
  colours aren't in the profile yet; the Studio's default image still covers the logo.
- **Growth target:** Results & analytics → Growth target. 100 customers by 31 Dec 2027 by default; rates are observed,
  set by hand or labelled as estimates; required leads, MQLs, demos, trials and customers a month; actuals by month;
  the date the target is reached at today's pace; pace alerts on the page. New customers are counted from when a trial
  first becomes paying (`FirstPaidUtc`, recorded from this release); demos from lead status changes.
- **Closed-loop attribution:** the public website form endpoint (rate limited, honeypot and fill-time checks, dedupe,
  campaign matched from the Studio `utm_campaign`), and Results → Revenue and return: new customers, MRR won, ad spend,
  CAC and first-year ROI by channel and campaign, first- or last-touch, with unattributed customers shown. The website
  must send `X-Requested-With: backoffice`, and its origin must be in `Web:ChatOrigins` for browser calls.
- **Pipeline stages and opportunities (item 4):** new lead statuses Interested, Follow-up, Demo completed, Proposal,
  Trial expired and Not interested ("Trial" is shown as Trial active). The lead page has an Opportunity card: book or
  move a demo, record it as happened or a no-show, monthly value and expected close. Lost needs a reason (not
  interested can have one). Leads follow the practice's Kavanii account each night (trial, trial expired, won), and
  "Link won leads" does the same on demand. Leads & prospects → Today lists demos today, overdue and due follow-ups,
  trials ending within three days, trials ended unpaid and opportunities past their close date, for me, everyone or one
  owner. Every stage from a booked demo counts as a demo in the growth target and as qualified in Results.
- **Executive marketing dashboard (item 5):** Results & analytics → Dashboard, plus a Growth target card on Home for
  anyone with marketing access. Progress to the customer target (pace, forecast), the funnel for a period (leads, MQLs,
  demos, trials, new customers) against the previous period of the same length, cost per lead, blended cost per
  customer, marketing-sourced MRR, ad spend and leads by channel. Periods: this or last month, 30 or 90 days, quarter,
  year to date or custom. Every stage and channel count opens the leads or Kavanii accounts behind it.
- **Command centre (item 6):** a new Command centre area. One list of recommendations (action, reason, evidence, area,
  impact, cost, priority, automation eligibility, approval, status and outcome), refreshed daily and every 10 minutes
  when opened, from open SEO findings, SEO fixes and content waiting for review, overdue follow-ups, at-risk trials,
  growth-target pace alerts, failed jobs, Search Console opportunities, decaying pages and usage caps. Approve, reject,
  schedule, mark done or (for failed jobs) do it now; items resolve themselves when the cause goes away. Ask has
  marketing tools: the dashboard, the recommendations and due follow-ups (money hidden without revenue access).
- **Automation controls (item 7):** emergency stops for publishing, outbound messages (email, SMS and AI calls) and ads,
  each with a reason; advisory, approval or autopilot for website publishing, email sequences and the SEO agent; a job
  list (Marketing upkeep, SEO agent, customer health, Engage) with run history, retries, failure counts, "Run now" and
  failure emails to an alert address. Ads have no write actions yet, so the ads stop is recorded for when they do.
- **Search Console opportunities (item 8):** SEO → Opportunities. The last 28 days of final data against the 28 before,
  by page and by query: high-impression, low-CTR pages against a typical CTR for their position, positions 4–20,
  declining pages and searches where several of our pages compete. A keyword-to-page register (target page, ranking
  page, average position, how many pages show) refreshed daily; drafting content for a keyword that already has a page
  warns to update that page instead.
- **Technical SEO (item 9):** crawl depth, internal links in, orphan pages (only when the crawl reached every page),
  redirect loops, canonicals pointing elsewhere, sitemap validity and sitemap entries that redirect, fail, are noindex or
  aren't canonical, HTTPS and certificate expiry, and Google PageSpeed (mobile, home plus the most linked pages, field
  data when Google has it, otherwise lab). Every finding shows its impact and fix. Optional `Seo:PageSpeedApiKey` and
  `Seo:PageSpeedPages` (default 3).
- **Content refresh (item 10):** SEO → Refresh. Decaying pages from Search Console, a refresh queue (queued, in progress,
  refreshed, dismissed) with the before figures, the after figures from the first full 28-day period after the refresh,
  and internal link suggestions from crawled pages that mention the searches the page is found for.
- **Trial lifecycle (item 11):** onboarding steps and percentage (owner signed in, practitioner, location, another team
  member, SMS reminders sending) and last-active (latest owner sign-in) synced hourly from Kavanii, and "Sync from
  Kavanii" on the trial. Sequences can enrol practices by trial state: started (welcome), under half set up after three
  days (education), ending within 5 days (expiry) and ended unpaid in the last 30 days (conversion). Contacts are the
  leads linked to the account with email consent; they leave when the practice pays or the state passes.
- **Usage and cost (item 12):** Command centre → Usage and cost. Month-to-date AI tokens, images, SMS segments and
  emails, counted from our own records; dollar estimates only once a unit price is entered; monthly caps with an alert
  share. Marketing SMS and email stop at their cap; AI and images alert (AI also keeps `Ai:MonthlyTokenBudget`).
- **Roles (item 13):** new permissions "SEO" and "Content" (Marketing edit still covers everything), and built-in roles
  Marketing manager, SEO specialist, Content manager, Sales manager, Sales rep and Read-only. Existing roles are
  unchanged.

Built (Phase 2, 4 December 2026). Every external API below was written from the providers' documentation and is
tested only against fakes; each needs checking against the live service when its account is connected.
- **Keyword and rank data (item 15):** SEO → Keywords. DataForSEO keyword volume, CPC, difficulty and intent; daily
  true rank in Google Australia by device with the ranking URL and SERP features; competitor keywords; the backlink gap
  (as backlink ideas). A monthly US$ budget and a rank-check limit stop calls; spend shows in Usage and cost. Rank
  drops and competitor gaps feed the command centre. No figures are shown that DataForSEO didn't return.
- **Mailchimp (item 16):** Email, SMS & reviews → Mailchimp. Only subscribers with recorded email consent are synced;
  Mailchimp unsubscribes and cleaned addresses come back by webhook and are never resubscribed. Tag broadcasts can go
  out as Mailchimp campaigns (static segments) with their reports; sequences and one-to-one email stay on SMTP.
- **Social publishing (item 17):** Campaigns & content → Social posts & inbox. Approved, queued Studio posts go out to
  LinkedIn, Facebook and Instagram on schedule, simulated (and labelled) for a network that isn't connected. A comments
  inbox; replies are sent only when a person presses Send. Controlled by the "Social publishing" automation mode.
- **Paid ads (item 18):** Results & analytics → Ad changes. Daily Google Ads search-term waste, negative keyword,
  budget and pause suggestions. Nothing changes in Google Ads until a person approves; advisory refuses approval;
  autopilot adds only negatives, up to a daily limit. Budget increases need a monthly cap and must stay inside it; the
  live budget is re-read first and shared budgets are refused. The ads stop blocks every change. Microsoft, Meta and
  LinkedIn spend sync daily for the last 7 days (replacing that platform's imported rows for those days).
- **Backlink outreach (item 19):** SEO & visibility → Backlink outreach. One email at a time from the Microsoft 365
  mailbox after approval; up to two follow-ups 7 days apart (sent on their own only on autopilot); replies picked up
  from the mailbox; the stops and unsubscribe list apply.
- **AI sales calls (item 20):** Leads & prospects → AI sales calls. Campaigns, a script that says it's an AI, a
  qualification flow, demo booking, call summaries, retries within calling hours and public holidays, and Do Not Call
  Register washing (results kept 30 days). Locked until an admin completes the compliance sign-off, and then still
  subject to the AI outbound switch, consent, the outbound stop and the "AI sales calls" mode (advisory by default).
  The wash API format is a placeholder: ACMA's wash interface needs confirming before it's switched on.
- **Landing page A/B tests (item 21):** Campaigns & content → A/B tests. Each version is published as its own page; a
  small split script assigns visitors by cookie and records views and conversions; a winner is called only with 200
  visitors a version, 20 conversions and p < 0.05 (split across challengers). Deploying the winner is a person's
  action, refused without a significant winner or while publishing is stopped. The website must allow raw HTML in
  pages, and conversions are best recorded on a thank-you page.
- **Google Business Profile (item 22):** SEO & visibility → Google Business Profile. Off until "Kavanii has a real
  address or service area" is ticked. Updates drafted and approved before posting, review replies and performance.
- **Review history (item 23):** Email, SMS & reviews → Review history. Daily Google review history kept 400 days,
  rating and count trends, new-review alerts and sentiment. Other platforms aren't connected.
- **AI visibility signals (item 24):** SEO & visibility → AI referrals & crawlers. Visits from AI assistants in GA4,
  which AI crawlers robots.txt lets in, and an llms.txt drafted from the brand profile, approved by someone other
  than its author, then published to the website. Answers are still checked by hand.
- **Strategy planner (item 25):** Results & analytics → Strategy. Channel mix by leads, customers, MRR and cost per
  customer from attribution; rule-based suggestions labelled as suggestions, dollar figures as estimates; a monthly
  marketing calendar. Nothing moves money on its own.
- **Automation:** new modes for social publishing, backlink outreach, ad changes and AI sales calls.

Still open:

1. **Accounts and app reviews:** DataForSEO, Mailchimp, LinkedIn and Meta apps, Google Ads standard access, Microsoft,
   Meta and LinkedIn ads access. Until each is connected, that feature is off or simulated and says so.
2. **AI sales calling:** who signs off Australian telemarketing compliance, a Do Not Call Register wash subscription,
   and confirming the wash API format.
3. **Google Business Profile:** whether Kavanii qualifies (it needs a real address or service area).
4. **Review sentiment:** reviews are public, so sentiment is scored by the default AI provider, not only the
   Australian-hosted one. Confirm that's acceptable.
