# Growth module: competitive gap analysis

Drafted 15 December 2026. This compares the Back Office **Growth** module with AutoSEO and the leading marketing
platforms, and recommends what to build, what to connect, and what to leave alone. It complements
[marketing-gap-assessment.md](marketing-gap-assessment.md), which measures the module against the original brief.

Competitor facts come from public pages and reviews (listed under Sources). They change often, and prices are
indicative only.

## 1. Who we compared with

| Platform | What it is best known for |
|---|---|
| **AutoSEO** (getautoseo.com) | "Hands-off" SEO: about 30 AI articles a month, keyword-researched and auto-published to the CMS (WordPress, Shopify), plus backlinks from its network. Roughly US$99–199 a month. |
| **Semrush One** | SEO toolkit (keyword and backlink databases, rank tracking, site audit, content tools) plus an AI Visibility toolkit: share of voice, sentiment and cited sources across ChatGPT, Gemini, Perplexity and Google AI Overviews and AI Mode. |
| **Ahrefs** | Backlink and keyword index, site audit (including an AI-discoverability category and JavaScript rendering), AI Content Helper, Brand Radar for AI mentions, and "Agent B" for technical fixes. |
| **HubSpot Marketing Hub** | All-in-one CRM and marketing: forms, landing pages, branching workflows, multi-touch attribution, social, ads, reporting, and Breeze AI agents (including AEO tracking). |
| **ActiveCampaign / Mailchimp** | Email and SMS automation: visual branching journeys, predictive sending, AI segments and campaign builders. |
| **Hootsuite** | Social scheduling calendar across many networks, a unified inbox, social listening, and LLM Insights (brand in AI assistants). |

## 2. Summary

**Where Growth is ahead.** No single competitor combines these, and most do none of them:

- **Governance:**
  - Two-person approval on campaigns, content, blog posts, llms.txt and Business Profile posts.
  - Advisory, Approval or Autopilot mode for each of seven activities.
  - Three emergency stops, covering publishing, outbound and ads.
  - A campaign gate on every outbound action.
  - Competitors offer approval workflows on top tiers, but none ties every action to an approved campaign.
- **Australian compliance:** Spam Act consent records, one-click unsubscribe, a "never sent twice" key, Do Not Call flags with an ACMA register wash, no review gating, and Australian-hosted AI for customer data.
- **Closed loop to customers:**
  - Leads link to the billing account they became.
  - CAC, ROI and progress to 100 customers come from real revenue, not traffic.
  - A strategy scorecard has go/no-go checks.
  - Trial lifecycle sequences are driven by data from Kavanii itself.
  - Semrush, Ahrefs, AutoSEO and Hootsuite stop at traffic or engagement.
- **Honest data:**
  - Nothing is simulated silently.
  - Volumes, ranks and costs are never estimated without a source.
  - Search Console average position is labelled as an average, not a rank.
- **Fit and cost:** one tool for one business, with no per-seat or per-contact pricing. The only paid data source is DataForSEO, pay-as-you-go under a monthly cap.

**Where Growth is behind.** Five gaps matter most:

1. **AI search visibility is manual.** Staff paste in AI answers by hand. Semrush, Ahrefs, HubSpot (AEO) and Hootsuite all track brand mentions, citations and share of voice across AI engines automatically. This is now the fastest-moving category.
2. **Content is checked for compliance, not for whether it can rank.** There is no on-page score against the pages that already rank, no schema generation, and no automatic internal links. Ahrefs AI Content Helper, Semrush and AutoSEO all do some of this.
3. **SEO data depth is limited:**
   - The crawler reads 50 pages by default (up to 500 by setting) and doesn't render JavaScript.
   - There is no full backlink index or toxic-link review.
   - Competitor tracking is manual notes plus DataForSEO keywords.
4. **Automation is linear.** Sequences are email-only, enrol by tag or stage, and use day delays. HubSpot, ActiveCampaign and Mailchimp offer branching journeys with conditions and SMS steps.
5. **Day-to-day tools are thin:**
   - There is no social calendar view.
   - There is no scheduled or emailed report.
   - Only one website form, and no form builder.
   - Attribution is first-touch or last-touch only.

**Versus AutoSEO specifically.** AutoSEO's pitch, many articles a month published without anyone touching them, is a model the module deliberately doesn't follow:

- Blog drafts come only from accepted topics.
- There is a cap of 12 a month.
- A different person must approve each one.
- A duplicate-topic check runs before drafting.
- There is no link network.

The gap worth closing is quality, not volume: make each approved article stronger with ranking checks, schema and internal links, so fewer posts do more. Don't copy the backlink network. Exchanged or paid links break Google's spam policies, and the module already flags paid or sponsored links.

## 3. Capability comparison

Key: **●** strong · **◐** partial · **○** none or not the product's focus. "Growth" is the module as of commit 9362059.

| Capability | Growth | AutoSEO | Semrush / Ahrefs | HubSpot | ActiveCampaign / Mailchimp | Hootsuite |
|---|---|---|---|---|---|---|
| AI blog drafting and auto-publish | ● scheduled, approved, GitHub | ● high volume, CMS plugins | ◐ content helpers | ● | ○ | ○ |
| Human approval and audit on content | ● two-person, versioned | ◐ optional review | ○ | ◐ top tiers | ○ | ◐ |
| On-page content score (vs ranking pages) | ○ | ◐ | ● | ◐ | ○ | ○ |
| Schema / structured data generation | ○ flags missing JSON-LD only | ◐ | ◐ audit | ◐ | ○ | ○ |
| Internal linking automation | ◐ suggestions for refreshes only | ◐ | ◐ audit suggestions | ○ | ○ | ○ |
| Technical site audit | ◐ about 35 checks, 50 pages by default, no JavaScript | ○ | ● deep, JavaScript rendering | ◐ | ○ | ○ |
| Keyword volume and difficulty | ◐ via DataForSEO | ◐ internal | ● own database | ◐ | ○ | ○ |
| True rank tracking | ◐ DataForSEO, capped checks | ○ | ● daily | ○ | ○ | ○ |
| Backlink data | ◐ manual tracker plus gap | ◐ network links | ● full index | ○ | ○ | ○ |
| Backlink outreach | ● real email, follow-ups, replies | ○ | ◐ | ○ | ○ | ○ |
| Search Console opportunities, decay, refresh | ● | ○ | ● | ◐ | ○ | ○ |
| AI search visibility tracking | ◐ manual answers; AI referrals and crawler rules automatic | ○ | ● automatic, share of voice | ● AEO | ○ | ● LLM Insights |
| llms.txt and AI crawler rules | ● drafted, approved, published | ○ | ◐ audit | ○ | ○ | ○ |
| Social publishing | ◐ LinkedIn, Facebook, Instagram (API or by hand) | ○ | ◐ | ● | ○ | ● many networks |
| Social calendar view | ○ per-item times only | ○ | ◐ | ● | ○ | ● |
| Social inbox / listening | ◐ comments on own API posts / none | ○ | ◐ / ● | ● / ◐ | ○ | ● / ● |
| Email and SMS broadcasts | ● SMTP, Twilio, Mailchimp | ○ | ○ | ● | ● | ○ |
| Branching automation journeys | ○ linear email sequences | ○ | ○ | ● | ● | ○ |
| Forms and landing page builder | ◐ one lead form, Markdown pages | ○ | ○ | ● | ● | ○ |
| A/B testing | ● pages with significance testing | ○ | ○ | ● | ● email | ○ |
| CRM, pipeline, lead scoring | ● rule-weighted, MQL to SQL handover | ○ | ○ | ● predictive | ● predictive | ○ |
| Attribution to revenue | ◐ first or last touch, real revenue | ○ | ○ | ● multi-touch | ◐ | ○ |
| Ads management | ◐ Google negatives, budgets and pauses; others spend-only | ○ | ◐ research | ● create and manage | ○ | ◐ boosts |
| Reviews and local | ◐ Google only; Business Profile when eligible | ○ | ◐ local add-ons | ○ | ○ | ○ |
| Scheduled or exported reports | ○ CSV only | ○ | ● | ● | ● | ● |
| AI agents across the module | ◐ command centre (rule-based), Ask, drafting | ● autopilot | ● | ● Breeze agents | ● 30+ agents | ◐ OwlyWriter |
| Governance (modes, stops, campaign gate) | ● | ○ | ○ | ◐ | ○ | ◐ |
| AU compliance (Spam Act, DNCR, data residency) | ● | ○ | ○ | ◐ | ◐ | ○ |

## 4. Gaps in detail

### 4.1 SEO and content

| Gap | Who has it | Why it matters for Kavanii | Effort |
|---|---|---|---|
| **Ranking check on drafts:** compare a draft with the top 10 results for its keyword (headings, length, topics covered, FAQ, title and H1 contain the keyword, internal links) and show a score with fixes before approval. | Ahrefs Content Helper, Semrush SEO Writing Assistant, AutoSEO | Blog schedule posts are approved on compliance alone. A score makes each of the 12 monthly posts count. | M (DataForSEO SERP data plus our own checks) |
| **Schema generation:** Article, FAQPage, BreadcrumbList, Organization and SoftwareApplication JSON-LD written into published Markdown front matter, and validated. | Semrush and Ahrefs (audit), CMS plugins | The audit already flags missing JSON-LD. Generating it closes the loop and helps AI answers cite us. | S–M |
| **Internal links in new drafts:** insert two or three links to related pages from the keyword register when a draft is written, and suggest links back from older posts. | AutoSEO, Ahrefs suggestions | Today suggestions only appear for refreshes. New posts start as orphans. | S |
| **Deeper crawl:** raise the default page cap, add optional JavaScript rendering, and add an "AI discoverability" check group. | Ahrefs, Semrush | The website is small now, but the blog schedule adds pages every week. | S (cap) to M (rendering) |
| **Backlink index and toxic links:** referring domains over time, new and lost links, and spam signals, through DataForSEO Backlinks. | Ahrefs, Semrush | We have the gap and a manual tracker, but no view of what links already exist. | M (provider cost) |

### 4.2 AI search visibility

| Gap | Who has it | Notes | Effort |
|---|---|---|---|
| **Automatic tracking** of the prompts we care about across Google AI Overviews and AI Mode (and other engines if a provider allows), with mentions, citations, share of voice against named competitors, and trends. | Semrush AI Visibility, Ahrefs Brand Radar, HubSpot AEO, Hootsuite LLM Insights | The brief forbids presenting answers from AI APIs as public search results. Use only a provider that records what real search results show (for example DataForSEO's AI Overview SERP data), and label the source. This is a decision (D1). | M |
| **Cited-source gap:** which pages the engines cite for our prompts, and outreach or content ideas from them. | Semrush, Ahrefs | Builds on the existing backlink outreach. | S after the item above |

### 4.3 Social

| Gap | Who has it | Notes | Effort |
|---|---|---|---|
| **Content calendar** (week and month) across social, blog, email and campaigns, with drag to reschedule. | Hootsuite, HubSpot | Data already exists (scheduled times); it's a view. | S–M |
| **Repurpose:** turn an approved blog post into LinkedIn, Facebook and Instagram drafts in one step. | Hootsuite OwlyWriter, HubSpot | Feeds the blog schedule into social. Still goes through approval. | S |
| **Analytics per post** (impressions, clicks, engagement) from the connected APIs. | Hootsuite, HubSpot | Only for posts made through the API. Hand-made posts stay link-only. | M |
| More networks (X, TikTok, YouTube) and listening | Hootsuite | Low value for physiotherapy and allied-health clinic owners. **Don't build.** Buy a listening tool later if needed. | — |

### 4.4 Email, SMS and automation

| Gap | Who has it | Notes | Effort |
|---|---|---|---|
| **Branching journeys:** if/else on opened, clicked, lead status or trial activity; SMS and task steps; wait-until conditions. | HubSpot, ActiveCampaign, Mailchimp | Trial conversion is where customers are won. Branching on actual product use is the biggest lever. Keep the consent and "never twice" rules. | L |
| **Send-time and subject tests** | ActiveCampaign, Mailchimp | Mailchimp already offers subject tests for broadcasts sent through it. | S (via Mailchimp) |
| Retire or relabel the record-only **Email sends** tab | — | It confuses people: deliver through Engage or Mailchimp. | S |

### 4.5 Leads, attribution and reporting

| Gap | Who has it | Notes | Effort |
|---|---|---|---|
| **Scheduled report:** a weekly email or PDF with progress to 100, the funnel, top actions done, spend and CAC. | All the large platforms | Cheap and keeps the team on the goal without opening the app. | S–M |
| **Form builder:** a few embeddable forms (demo request, guide download, webinar) with UTM capture and consent text. | HubSpot, ActiveCampaign | The single lead form limits offers. | M |
| **Position-based (U-shaped) attribution** alongside first and last touch | HubSpot | Worth it once there are enough customers. Until then first and last touch are honest. **Later.** | M |
| Predictive lead scoring | HubSpot, ActiveCampaign | Needs hundreds of outcomes. Rule weights are right for now. **Don't build yet.** | — |

### 4.6 Ads

Growth already reads spend from Google, Microsoft, Meta and LinkedIn. It can apply negative keywords, budget changes and pauses on Google with approval. HubSpot and the native ad tools create and run campaigns. **Recommendation:** don't build campaign creation; it duplicates the native tools and adds risk. Add Meta and LinkedIn pause and budget suggestions (approve-only) if paid social becomes a real channel.

## 5. Recommendation

| Order | Item | Size | Type |
|---|---|---|---|
| 1 | Ranking check and score on blog and landing page drafts | M | Build (DataForSEO SERP) |
| 2 | Schema generation in published pages | S–M | Build |
| 3 | Internal links written into new drafts | S | Build |
| 4 | Automatic AI visibility tracking (source labelled) | M | Connect (decision D1) |
| 5 | Content calendar plus blog-to-social repurposing | M | Build |
| 6 | Weekly progress report by email | S–M | Build |
| 7 | Branching journeys with SMS steps, for trials first | L | Build |
| 8 | Crawl cap raise, JavaScript rendering option, AI discoverability checks | S–M | Build |
| 9 | Backlink index view (referring domains, new and lost, spam signals) | M | Connect (DataForSEO) |
| 10 | Form builder (three or four form types) | M | Build |

**Not to build:**
- An AutoSEO-style link network or volume auto-publishing without review.
- Social listening and extra networks.
- Ad campaign creation.
- Predictive scoring until there is enough data.
- Multi-tenant or agency features.

Items 1–3 together close most of the gap with AutoSEO on output quality while keeping our approval model. Item 4
closes the biggest gap with Semrush, Ahrefs and HubSpot.

## 6. Decisions needed

| # | Question | Recommendation |
|---|---|---|
| D1 | Which AI visibility source is acceptable under the brief's rule on AI answers? | DataForSEO AI Overview and AI Mode SERP data (what Google really shows), labelled by source. Keep the manual paste for ChatGPT and Perplexity until a provider that observes real answers is approved. |
| D2 | Extra DataForSEO budget for SERP analysis (item 1) and backlinks (item 9)? | Raise the cap from US$20 to about US$60 a month, with per-feature limits. |
| D3 | Should the ranking score block approval or only advise? | Advise only, shown next to the compliance checks. |
| D4 | Should journeys replace sequences, or sit alongside them? | Alongside. Existing sequences keep running; trial journeys first. |
| D5 | Weekly report: who receives it and when? | Owners and the marketing lead, Monday 8 am Sydney, email with a link (no PDF at first). |
| D6 | Keep or drop the record-only Email sends tab? | Drop it, and point to Engage and Mailchimp. |

## Sources

- AutoSEO: [GetAutoSEO WordPress plugin](https://en-za.wordpress.org/plugins/getautoseo-ai-content-publisher/), [AlternativeTo listing](https://alternativeto.net/software/autoseo-ai/about/), [Shopify app](https://apps.shopify.com/autoseo), [BlogSEO comparison](https://www.blogseo.io/blogseo-vs-autoseo), [Babylovegrowth review](https://www.babylovegrowth.ai/en/blog/getautoseo-com-alternatives-4)
- Semrush: [Semrush One](https://www.semrush.com/kb/1608-semrush-one), [AI Visibility toolkit](https://www.semrush.com/kb/1493-ai-visibility-toolkit), [Style Factory review](https://www.stylefactoryproductions.com/blog/semrush-one-review)
- Ahrefs: [Changelog](https://ahrefs.com/blog/new-features/), [May 2026 features](https://ahrefs.com/blog/new-features-may-2026/), [February and March 2026 features](https://ahrefs.com/blog/new-features-february-march-2026/)
- HubSpot: [Spring 2026 spotlight](https://www.hubspot.com/company-news/spring-2026-spotlight), [MarTech on AI agents](https://martech.org/hubspot-rebuilds-its-platform-around-ai-agents/), [Constellation on AEO](https://www.constellationr.com/index%2ephp/insights/news/hubspot-adds-answer-engine-optimization-contextual-updates-platform)
- ActiveCampaign and Mailchimp: [Zapier comparison](https://zapier.com/blog/activecampaign-vs-mailchimp), [ZoomInfo comparison](https://pipeline.zoominfo.com/sales/activecampaign-vs-mailchimp), [TechRadar review](https://www.techradar.com/reviews/activecampaign)
- Hootsuite: [Platform](https://hootsuite.com/en-gb/platform), [March 2026 features](https://blog.hootsuite.com/new-features-mar-2026/), [TechRadar review](https://www.techradar.com/reviews/hootsuite)
