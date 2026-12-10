# Practice signals: design

Drafted 9 December 2026. Status: **proposed**, nothing built yet. Adds to section 21 (lead generation) and 22 (CRM and
pipeline) of [marketing-gap-assessment.md](marketing-gap-assessment.md).

## 1. What and why

When the contact finder reads a practice's website, it keeps only emails and phone numbers. The same pages also say a
lot about whether the practice is worth Sales' time:

- **Which practice software it uses**, given away by its "Book now" link or widget (Cliniko, Nookal, Halaxy and others).
  This is the strongest switching signal we can get, and today `Lead.CurrentSoftware` is only ever typed by hand.
- **Whether it takes bookings online**, and through what (its own software, HotDoc, HealthEngine).
- **How big it is**: practitioners listed on the team page, and how many locations it has.
- **Who runs it**: the principal or director named on the team or about page.
- **Whether it's growing**: a careers page or "we're hiring" notice for practitioners.

A **practice signal** is one of these facts, read from the practice's own website, stored with the page it came from
and when. Signals feed lead scoring, the prospect review list, the Sales handover briefing and the command centre.

The idea comes from the open-source Sellbird project (it calls them "buying signals"). No Sellbird code is used: it's
AGPL-3.0 and Python. This is our own implementation on top of `ContactFinder`.

### What this doesn't change

- **No new outreach.** Signals don't grant consent and don't send anything. Every existing gate (consent records,
  suppression, `ICampaignGate`, the outbound stop) works as before. Public details are still not consent.
- **No guessed email addresses.** We keep only what a practice publishes, as now.
- **No new provider, no AI calls, no cost.** Parsing is deterministic, like the contact finder.

## 2. Where it plugs in

```
ResearchProspects (Google Places)
        │
        ▼
Prospect ──find-contacts / approve──► SiteReader (new: robots.txt + up to 6 same-site pages, SafeWebPageFetcher)
                                         ├─► ContactExtractor   (today's ContactFinder email/phone logic, unchanged)
                                         └─► SignalExtractor    (new: one detector per signal)
                                                   │
                                                   ▼
                                         PracticeSignal rows (prospect now, lead after push)
                                                   │
               ┌───────────────────────┬───────────┴───────────┬─────────────────────────┐
               ▼                       ▼                       ▼                         ▼
   fill blank Lead fields     LeadQualification.Score    Prospect list filters    Handover briefing, command
   (CurrentSoftware,          (new SignalReasons)        and lead page card       centre (signal changes)
    SizeEstimate, ContactName)
```

### 2.1 Split `ContactFinder` into reading and extracting

[ProspectContactFinder.cs](../src/Kavanii.BackOffice.Api/Marketing/ProspectContactFinder.cs) already does the hard
part safely: robots.txt (RFC 9309), the SSRF-checked `SafeWebPageFetcher`, same-site links only, size and time limits.
Split it so the pages are read once:

- `SiteReader.ReadAsync(website)` returns the outcome, note and the pages read (URL and body). It holds today's robots,
  home page and link-following code.
- `ContactFinder.FindAsync` keeps its signature: it calls `SiteReader`, then today's `ExtractEmails` and
  `ExtractPhones`. Existing tests keep passing unchanged.
- `ContactLinks` becomes purpose-aware. Today it ranks contact > about > team/location and takes 4. It should pick up to
  **6** pages (Sellbird's limit too), at most one per purpose, in this order: contact, team (team, our-team,
  practitioners, meet-the-team, our-people), about, booking (book, book-online, appointments), careers (careers, jobs,
  join-our-team, work-with-us), locations. `MaxExtraPages` goes from 4 to 6.

The extra two pages are the whole cost of the feature: at most two more requests per practice.

### 2.2 Detectors

Each detector is a pure function `(IReadOnlyList<WebPage> pages) → SignalObservation?`, unit-tested against fixture HTML.
A detector that finds nothing returns null; it never records "no".

| Code | Value | How it's detected | Fills (blank fields only) |
|---|---|---|---|
| `practice-software` | Product name | Booking links, iframes and script sources whose host matches a known product (table in 2.3). Several found: the one in the booking link wins; the rest are kept as evidence. | `Lead.CurrentSoftware` |
| `online-booking` | `own-software`, `hotdoc`, `healthengine`, `other` | Any recognised booking host, or a "book online" link that leaves the site. | — |
| `practitioner-count` | Integer | Repeated card blocks on the team page that each carry a practitioner title (physiotherapist, chiropractor, podiatrist, osteopath, OT, dietitian, exercise physiologist, psychologist…). Only when the team page was read. | `Lead.SizeEstimate` (1 solo, 2–5 small, 6–15 medium, 16+ large) |
| `locations` | Integer | Distinct Australian addresses or a locations page listing several clinics. | — |
| `principal` | Name and role as published | A name next to "principal", "director", "owner", "founder", "clinic director" on the team or about page, or schema.org `founder`. At most two. | `Lead.ContactName` |
| `hiring` | Roles found | A careers page, or "we're hiring / join our team" near a practitioner title; also a link to a Seek job ad for this practice. | — |
| `specialties` | List | Service names on the home and about pages mapped to `MarketingRules.Specialties`. Two or more means multidisciplinary. | `Lead.Specialty` only when blank |

### 2.3 Known booking hosts

Start with the competitors `LeadQualification.Competitors` already lists, plus the booking marketplaces. These host
patterns are **to be confirmed** against a handful of real practice sites before release (record the check as counts
only, see section 6):

| Product | Host pattern (to confirm) |
|---|---|
| Cliniko | `*.cliniko.com` |
| Nookal | `*.nookal.com` |
| Halaxy | `*.halaxy.com` |
| Zanda (Power Diary) | `*.zandahealth.com`, `*.powerdiary.com` |
| Coreplus | `*.coreplus.com.au` |
| Splose | `*.splose.com` |
| Jane | `*.janeapp.com` |
| Gensolve | `*.gensolve.com` |
| HotDoc (booking marketplace) | `*.hotdoc.com.au` |
| HealthEngine (booking marketplace) | `*.healthengine.com.au` |

Keep the table in one place (`PracticeSoftwareCatalogue`) so Marketing can add a product without touching detectors,
and so it stays in step with the `Competitors` list used for scoring.

### 2.4 What a missing signal means

This was Sellbird's main lesson: a page read once, without running its JavaScript, misses widgets that load late or
sit on a page we didn't read. So:

- **Absence is never a fact.** We store only what we found. The UI says "not found on the 5 pages read", never "no
  online booking".
- **No signal is used as a claim to the practice** (in an email, call script or Studio draft) without a person opening
  the evidence link. The handover briefing labels signals as "from their website on <date>".
- No headless browser for now. If too many booking widgets are missed, that's a separate decision (cost and hosting).

## 3. Data

New table `MarketingPracticeSignal`, one row per observation, never a column per signal. A new signal then needs no
migration, re-reading the site later gives a history, and every value carries its evidence:

```csharp
public sealed class PracticeSignal
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ProspectId { get; set; }      // set when read during research
    public Guid? LeadId { get; set; }          // set on push, or when a lead's site is read directly
    public string Code { get; set; } = "";     // one of PracticeSignalCodes
    public string Value { get; set; } = "";    // "Cliniko", "4", "hotdoc"...
    public string EvidenceUrl { get; set; } = "";   // the page it was found on (required, like Prospect.SourceUrl)
    public string? EvidenceText { get; set; }  // up to 300 chars around the match, for the reviewer
    public string Confidence { get; set; } = "";    // "high" (booking host, schema.org) or "medium" (text pattern)
    public DateTime ObservedUtc { get; set; }
    public DateTime? SupersededUtc { get; set; }    // set when a later read finds a different value
}
```

Indexes: `(LeadId, Code, SupersededUtc)` and `(ProspectId, Code)`.

- **Push:** `PushAsync` sets `LeadId` on the prospect's signals. On merge into an existing lead, keep both sets; the
  newest unsuperseded value per code is current.
- **Filling lead fields:** blank fields only, same rule as the contact finder's `FilledFromWebsite`. Add
  `Lead.FilledFromSignals` (comma-separated field names) so the UI can mark "from their website" and staff edits win.
- **Lead history:** a value that changes is written as a `LeadEvent` of a new kind `website` (not `signal`, which counts
  intent), for example "Booking moved from Nookal to Cliniko".

## 4. Using the signals

### 4.1 Scoring

Add `LeadQualification.SignalReasons(lead, currentSignals)` beside `SoftwareReasons` and `IntentReasons`. Proposed
weights, for Marketing to review:

| Reason | Points |
|---|---|
| Uses a competitor (already in `SoftwareReasons` once `CurrentSoftware` is filled) | 5 |
| No practice software found and takes bookings by phone only | not scored (absence isn't a fact) |
| Books through HotDoc or HealthEngine but no practice software found | 5 |
| Hiring practitioners | 5 |
| More than one location | 5 |

Size already scores through `SizeEstimate`, so `practitioner-count` adds no points of its own. Every reason shows in
`ScoreReasons`, as today.

### 4.2 Screens

- **Prospect review** (`marketingProspects.tsx`): chips per prospect ("Cliniko", "Hiring", "3 locations"), and filters
  for software, hiring and size, so a reviewer can approve, say, "Nookal users with 6+ practitioners in Brisbane".
- **Lead page:** a "From their website" card listing current signals, each with its evidence link, date and a "Read
  the site again" button.
- **Results → Dashboard:** leads and won customers by `CurrentSoftware`, which shows which competitor we win from.

### 4.3 Sales handover and command centre

- The handover briefing (`LeadQualificationEndpoints`, the "Software in use" lines) adds current signals with their
  dates.
- A monthly re-read (section 5) that finds a change on an open lead raises a recommendation from a new
  `RecommendationSources.PracticeSignal`, for example "Started hiring: follow up". It resolves itself like the other
  sources.

## 5. Jobs and limits

- **When sites are read:** as now (Find contacts, approve, bulk), plus a step in `MarketingJobs.RunDailyAsync` that
  re-reads up to 50 open leads a day whose newest signal is older than 30 days. Won, lost and do-not-contact leads are
  skipped.
- **Politeness:** the same `SafeWebPageFetcher` and `KavaniiBot` user agent, robots.txt honoured, at most 6 pages per
  site, one site at a time in the job.
- **Switch:** a "Practice signals" setting under Admin → Settings → Marketing, on by default, plus a per-signal on/off so
  any one can be turned off (for example `principal`, if privacy review prefers it).
- **Audit:** one `AuditLog` line per read, as `FindContactsAsync` does now, with counts only.

## 6. Privacy and compliance

- **Personal information.** `principal` is a person's name and role. It's published for business purposes, but it's
  still personal information under the Privacy Act 1988. Collect only name and role, always with the evidence URL,
  include signals in lead export and erasure, and delete a lead's signals with the lead.
- **Spam Act 2003.** Unchanged: signals don't create consent, and no address is harvested or guessed.
- **Google Places terms.** Signals come from the practice's own website, not from Places, so the Places 30-day cache rule
  (`MarketingJobs.RefreshStalePlacesAsync`) doesn't apply to them. Prospects keep only the Place ID link.
- **Test data.** Fixtures and docs use invented practices on `example.com.au`. Checks against live sites are reported
  as counts ("software found on 14 of 20 sites"), never names.

## 7. Plan

| Phase | Scope | Size | Done when |
|---|---|---|---|
| A | `SiteReader` split; `practice-software` and `online-booking`; `PracticeSignal` table and migration; fill `CurrentSoftware`; prospect chips and filters; lead card | M | A prospect whose site books through a known host shows it, with evidence; the lead's score includes it; existing contact-finder tests still pass |
| B | `practitioner-count`, `locations`, `principal`, `hiring`, `specialties`; `SignalReasons`; briefing lines; per-signal settings | M | Each detector has fixture tests for found, not found and ambiguous; filled fields are marked and staff edits win |
| C | Monthly re-read job, change history, command centre source, dashboard by software | S–M | A changed signal on an open lead creates one recommendation and a history line |

## 8. Open questions

1. **Weights** in 4.1: Marketing to confirm.
2. **Principal names:** keep, or leave `principal` off until a privacy review?
3. **Booking host list** in 2.3: confirm against real sites, and add any competitor missing.
4. **JavaScript-loaded widgets:** if phase A shows too many misses, do we want a rendering service (cost, hosting in
   Australia)?
