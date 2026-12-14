# Back Office smart help: plan

Staff have no help on using the Back Office itself. The **Help** button in the top bar opens the customer knowledge
base (`#/knowledge`). Those articles are about the Kavanii practice app, not about how to approve a refund, read the
strategy scorecard or take a website chat. New staff learn by asking someone.

This plan adds **Back Office Help**: a panel that knows which screen you are on and what you are allowed to open. It
answers "how do I…" questions from a written, checked guide to the Back Office. It follows the pattern of Ask Kavanii
in the practice app, which uses a catalogue of guides, screens and tasks.

## Decisions needed before work starts

| # | Question | Recommendation |
|---|----------|----------------|
| D1 | What help covers. | **How to use the Back Office only.** Questions about live figures ("what's our MRR?") get a link to Ask & insights. Questions about the practice app get matching customer knowledge base articles. Help never reads customer records. |
| D2 | Where the help content lives. | **Catalogue files in this repo** (`Help/Catalogue/*.json`, one per area), versioned with the code. A test fails when a page or tab in the menu has no help entry, so new features ship with their help. Admins can't edit it in the app. Gaps go to them as a list (D6). |
| D3 | Which AI answers questions. | **Australian-hosted only (Bedrock), new purpose `backoffice-help`.** The guide itself isn't sensitive, but staff questions often name a practice or a person. The usual redaction runs first. Without Bedrock, the AI answers are off and instant search still works. |
| D4 | Pages the person can't open. | **Help still answers, and says who can give access.** For example: "Refunds are approved in Billing → Money. You need *Approve money* access. Ask a Platform owner." It never links to a page that person can't open. |
| D5 | What the Help button does. | **It opens the help panel on the current screen.** The panel also opens with `?`. The customer knowledge base is one click away from the panel. |
| D6 | Keeping questions. | **Questions are kept redacted for 90 days, with the answer, a 👍/👎 and whether the answer came from the guide.** Admins with *AI admin* access (`admin.ai:view`) see a "Help gaps" list of unanswered and 👎 questions, grouped. There is no new permission, so no staff migration is needed. |
| D7 | Guided tours that highlight buttons on screen. | **Not now.** Each how-to has numbered steps and an "Open this screen" link. Tours can be added later if people still get lost. |

## 1. What staff see

**Help panel** (a drawer on the right that leaves the page usable):

1. **On this screen.** What the page is for, its tabs, the three or four most common tasks, and terms explained
   (MRR, churn, gate, NPS, junk ticket…). It follows the route, so on Billing → Money it shows money help.
2. **Search box.** Instant matching against guide titles, questions people ask, keywords and terms. It runs in the
   browser with no AI, so it works offline and costs nothing.
3. **Ask.** When search doesn't settle it, *Ask help* sends the question. The answer comes from the guide only, with
   numbered steps. It cites the guides it used and gives "Open this screen" links for pages the person can open. If
   the guide has no answer, Help says so and doesn't guess, and the question is recorded as a gap.
4. **For your role.** Starter tasks for the person's permissions, such as "Take your first chat" for support or
   "Approve a refund" for finance. This helps new staff on their first day.
5. Links to **Ask & insights** for figures and to the **customer knowledge base** for practice-app questions (D1).

## 2. The help catalogue

`src/Kavanii.BackOffice.Api/Help/Catalogue/*.json` (one file per area, merged at start; see the README there) has this
shape, similar to the Ask Kavanii catalogue:

- **screens**: route (`billing/money`), label, area, purpose, tabs, key terms, permission needed, related guides.
- **guides**: key, title, screens, permissions, summary, steps, tips, FAQs, sample questions, keywords, related.
- **tasks**: starter tasks by permission.
- **terms**: a Back Office glossary.
- **notAvailable**: replies for things the Back Office doesn't do, such as "delete a customer".

The first version is written from the code and checked against each screen. It covers every menu page and Growth
area: Home, Ask & insights, Customers, Trials, Subscriptions & billing, Revenue, Retention, Support desk, Chats,
Website chat, Contact centre, Tech workspace, Knowledge base, the Marketing areas including Strategy scorecard,
Referrals, Staff and roles, Audit log, Settings and Change password.

Tests keep the catalogue honest. Every `pages` entry in `Shell.tsx` and every Growth area must have a screen. Every
guide's `screens` and `related` must exist. Every permission it names must exist in `Permissions.cs`.

## 3. API

| Endpoint | Who | What |
|---|---|---|
| `GET /api/help/catalogue` | any signed-in staff | The catalogue with each screen and guide marked `canOpen` for this person. It is cached, and the browser searches it. |
| `POST /api/help/ask` | any signed-in staff | `{ question, route }` returns `{ answer, steps, sources[], links[], answered }`. It is rate limited per person. |
| `POST /api/help/answers/{id}/feedback` | the asker | 👍 or 👎 with an optional note. |
| `GET /api/help/gaps` | `admin.ai:view` | Unanswered and 👎 questions, grouped by screen, for writing new guides. |

The `ask` endpoint sends the model the guides for the current screen, plus the best search matches (about 6 guides).
There are no tools and no customer data. The system prompt says to answer only from those guides, use Australian
English, and reply `answered:false` when they don't cover the question. Answers are returned as JSON (`JsonSchema`),
so links are built by the server from guide keys and are never free text from the model.

**Storage:** one table, `HelpQuestions` (id, staff id, route, screen, redacted question, answer, outcome, sources, rating,
feedback note, created). The nightly marketing upkeep job deletes rows older than 90 days (D6). Ask is limited to 40
questions per person per hour.

## 4. Costs and risk

- **AI:** about 3–4k input tokens per question. At a few hundred questions a month that is a few dollars on Bedrock.
  Search, the screen panel and starter tasks use no AI.
- **Risk: the guide goes stale.** The tests in section 2 catch missing screens but not wrong steps. Each feature
  change should update its guide in the same commit, and the gaps list shows where answers fall short.

## 5. Phases

1. **Catalogue and panel.** Write the catalogue, add the coverage tests, build the panel (on this screen, search,
   for your role, terms) and make the Help button and `?` open it. This is useful with AI off.
2. **Ask.** Add the `backoffice-help` AI purpose (AI status screen, purpose catalogue, router tests), the `ask`
   endpoint, cited answers and links, and the hand-off to Ask & insights and the knowledge base.
3. **Gaps.** Add question logging, feedback, the "Help gaps" list (in the Help panel, for people with AI admin
   access), and the 90-day purge.

## 6. Acceptance

- On every menu page the panel shows that page's help. Hiding a page from a role hides its links but not its answer (D4).
- "How do I approve a refund?" asked as a support agent answers from the guide, names the access needed and has no link.
- A question the guide doesn't cover returns "not in the guide", appears in Help gaps and invents no steps.
- With Bedrock missing, search and the screen panel work, and Ask explains that it is off.
- Adding a page to `Shell.tsx` without a help entry fails the build tests.

## 7. Status (14 Dec 2026)

All three phases are built: 101 screens, 284 guides and 79 terms across six area files, with coverage tests
(`HelpTests.cs`).
