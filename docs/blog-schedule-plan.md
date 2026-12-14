# Blog schedule: plan

The Back Office can already put a blog post on the website. An approved post becomes a Markdown file in the website's
GitHub repository, and the site redeploys itself (Admin → Settings → *Website and blog (GitHub)*). With *Publish
automatically when approved* on, nobody has to press Publish. A scheduled SEO article goes live at its time through
the 15-minute marketing loop.

What's missing is **regularity**. Someone has to think of a topic, start a draft, chase the approval and pick a date,
every time. Posts come in bursts and then stop.

This plan adds a **blog schedule**. You set how often posts should go out and keep a list of topics. The Back Office
drafts each post ahead of its slot, reminds the approver, and publishes it at its slot once approved. A post is never
published without a person approving it.

## Decisions needed before work starts

| # | Question | Recommendation |
|---|----------|----------------|
| D1 | What a scheduled post is. | **An SEO article in a standing "Blog" campaign.** SEO articles already have a target keyword, page title, meta description, headings, internal links, an image, a schedule time, SEO checks, brand and claim checks, and scheduled publishing. The Blog campaign goes through campaign approval once, and pausing it pauses the schedule. There is no new kind of content. |
| D2 | How often. | **Choose days of the week and a time (Sydney time): weekly, fortnightly or monthly, up to 3 posts a week.** Default: every Tuesday at 9:00 am. Public holidays aren't skipped automatically; you can skip any single slot. |
| D3 | Where topics come from. | **A topic list that a person approves.** Staff add topics (a working title, a target keyword, optional notes). When the list runs low, *Suggest topics* asks AI for ideas from approved SEO keyword ideas, tracked keywords, Search Console queries, AI-visibility prompts and website chat questions. Ideas wait as *Suggested* until someone accepts them. AI never writes about a topic nobody accepted. |
| D4 | When drafts are written and what happens if nobody approves. | **Drafted 5 days before the slot, a reminder at 2 days, and a missed slot if it isn't approved in time.** A missed post isn't published and isn't lost: it stays in review and goes to the next free slot once approved. The schedule never publishes anything unapproved, and Autopilot doesn't change that (D6). |
| D5 | Images. | **AI makes an image for each post, with the campaign's default image as the fallback.** You can upload or choose from the media library instead. Sample or demo images never go on the real site (already enforced). |
| D6 | Approval. | **Every post needs a person to approve it, in all automation modes.** The usual rule applies: someone with *Marketing oversight* can approve their own post; anyone else needs a second person. Automation → *Website publishing* in Advisory mode holds approved posts back (they wait; nothing is lost). |
| D7 | Avoiding repeats. | **Check new topics and drafts against what's already published.** That means posts published from the Back Office, plus the files already in the website's blog folder (read through the same GitHub token). A topic too close to an existing post's title or keyword is flagged before it's accepted. |
| D8 | Cost limit. | **At most one AI draft per slot, plus up to 3 "Write again" retries per post, and a monthly cap (default 12 drafts).** It shows on Command centre → Usage and cost like other AI work. |

## 1. What staff see

A new tab, **Growth → Campaigns & content → Blog schedule**.

1. **Setup checklist** (until it's all green): website connected and tested, auto-publish on, Blog campaign approved,
   Website publishing not in Advisory, AI connected. Each line links to where it's fixed.
2. **Upcoming slots**, the next 8 weeks as a list. Each slot shows its date, its topic, and its state:
   *Needs a topic*, *Drafting*, *To review*, *Approved*, *Published* (with the live link) or *Missed*. There's *Skip
   this slot* on any future slot.
3. **Topics**, with *Suggested*, *Accepted*, *Used* and *Rejected* views. Accepted topics are used in order; you can
   drag to reorder or pin a topic to a date. Each one shows a warning if it's close to an existing post (D7).
4. **Settings**: days, time, how often, lead time (default 5 days), reminder (default 2 days), who gets reminders
   (default: the campaign owner), image choice, monthly cap.

Posts are reviewed where SEO articles are reviewed today: the campaign's content board, with the usual checks,
*Write again*, edit, approve and reject. The slot list links straight to each post.

**Command centre → What to do next** gets three new items: *Blog post waiting for approval (publishes Tue 9:00 am)*,
*Blog slot missed*, and *Blog topics running low (2 left)*.

## 2. How it runs

This work is added to the existing 15-minute marketing loop:

- **Draft:** for each slot within the lead time that has no post, take the next accepted topic. Ask AI for the
  article through the existing SEO article prompt (purpose `marketing-studio`, brand rules, untrusted page text
  fenced off), make or pick the image, and create the SEO article with `ScheduledUtc` = the slot and status *To
  review*. If there's no topic, the slot shows *Needs a topic* and the "running low" item is raised. If AI fails,
  the slot shows why, and it retries on the next run, at most 3 times.
- **Remind:** at the reminder time, an in-app notification and an email to the people chosen in settings.
- **Publish:** unchanged. Approval queues the item. `PublishDueAsync` publishes it at its time if the campaign is
  approved and not paused, publishing isn't stopped, and Website publishing isn't in Advisory.
- **Missed:** at slot time, a post not yet approved is marked *Missed* for that slot. Once someone approves it later,
  it moves to the next free slot.

## 3. Data

| Table | What |
|---|---|
| `BlogSchedules` | One row (a single blog for now): campaign id, days of week, time, cadence, lead days, reminder days, image mode, monthly cap, recipients, paused. |
| `BlogTopics` | Working title, target keyword, notes, source (staff, keyword idea, Search Console, visibility, chat), status, order, pinned date, similar-post warning, who decided. |
| `BlogSlots` | Slot time, topic id, studio item id, state, missed or skipped by whom, attempts and last error. |

Studio items are unchanged: a scheduled post is an ordinary SEO article linked from its slot.

## 4. API (`/api/marketing/blog`)

| Endpoint | Who | What |
|---|---|---|
| `GET /schedule` | Marketing view | Settings, checklist, the next 8 weeks of slots. |
| `PUT /schedule` | Content edit | Save settings. |
| `POST /slots/{id}/skip` · `/unskip` | Content edit | Skip one slot. |
| `GET /topics?status=` | Marketing view | The topic list. |
| `POST /topics` · `PUT /topics/{id}` · `POST /topics/reorder` | Content edit | Add, edit or reorder topics. |
| `POST /topics/{id}/accept` · `/reject` | Content edit | Decide a suggested topic. |
| `POST /topics/suggest` | Content edit | Ask AI for topic ideas (needs AI). |
| `POST /slots/{id}/draft-now` | Content edit | Draft a slot's post early. |

These use the existing permissions (`marketing.marketing:view`, `marketing.content:edit`, `marketing.oversight:edit`),
so no new permission and no staff migration are needed.

## 5. Tests

- Slot dates across daylight saving changes in Sydney, fortnightly and monthly cadences, skips.
- Drafting only within the lead time, only from accepted topics, at most one post per slot, retries capped, and the
  monthly cap respected.
- Nothing publishes unapproved in Approval or Autopilot. Advisory holds approved posts back. A paused campaign
  holds them back too.
- A missed slot rolls the post to the next free slot after approval.
- Similar-topic warning against Back Office posts and the website's blog folder (fake GitHub).
- Command centre items appear and clear. Permissions: view vs edit vs oversight.
- Help catalogue: a screen and guides for the new tab (the catalogue tests require it).

## 6. Order of work

1. Tables, settings, slot calculation and the tab with the checklist and slots. Topics are added by hand.
2. Drafting in the marketing loop, reminders, missed slots and Command centre items.
3. Topic suggestions, similar-post checks against the website, and the monthly cap on Usage and cost.
4. Help entries, tests and docs.

## 7. Not in this plan

- Several blogs or several websites (one schedule for now).
- Publishing anywhere other than the GitHub website (no WordPress, Webflow or Medium).
- Updating or unpublishing old posts from the Back Office.
- Sharing each new post to LinkedIn or Facebook automatically. This would be a sensible next step using the existing
  social publishing.

## Before it can run

Your website has to build its blog from Markdown files in a GitHub repository, with the folder set in Admin →
Settings (default `content/blog`), and redeploy on a push. Check with whoever maintains kavanii.com.au that it reads
the front matter this tool writes: title, description, date, keyword and image.

## Status (built 15 December 2026)

Built as planned, with these differences:

- **Publishing at the slot doesn't need "Publish automatically when approved".** The blog loop queues and publishes an
  approved post itself when its slot comes. It still waits while the website isn't connected, Website publishing is
  in Advisory, publishing is stopped, or the Blog campaign is paused or unapproved.
- **Topic suggestions come from approved SEO keyword ideas, tracked keywords and AI-visibility questions.** Website
  chat questions aren't used. They can contain visitors' own words and details, and topic ideas go to the
  Growth AI, which may be hosted outside Australia.
- **Reminders are an email plus the Command centre item.** The Back Office has no separate in-app notification list.
- **Pause drafting** stops new drafts only. Approved posts still publish at their slot.
- **A missed post with no free slot ahead** (all later slots taken or skipped) loses its time and waits for someone to
  schedule it by hand.
- **The first slot drafted each month counts** towards the monthly cap. A post moved after a missed slot isn't
  counted twice.

Code: `Marketing/BlogSchedule.cs` (tables, rules, the loop, endpoints), `web/src/pages/marketingBlog.tsx`, tests in
`BlogScheduleTests.cs`, help in `Help/Catalogue/growth-reach.json` (screen `marketing/blog`).
