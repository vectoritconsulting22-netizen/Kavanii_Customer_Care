# Website chat intelligence: privacy impact assessment and privacy policy text

For Kavanii's privacy officer and anyone reviewing the website chat before it goes live. This covers what the website
chat and its visitor analytics collect, why, where it's kept, for how long, and how it meets the Privacy Act 1988 (the
Australian Privacy Principles, APPs) and the Spam Act 2003. The last section is draft wording for the public privacy
policy. It needs review by the privacy officer (and legal, if available) before it's published.

## 1. What this covers

- The chat button on Kavanii's public website (kavanii.com.au), served from the Back Office.
- Website visit analytics collected by that same script.
- What the Back Office learns from chats (practice type, size, software in use, features asked about) and the leads it
  creates for Sales.

It does **not** cover the Kavanii app. The script never runs there, and the Back Office refuses visits from the app's
addresses even if someone adds them to the allowed websites.

## 2. What is collected

| Data | From | Kept as | Why |
|---|---|---|---|
| Pages viewed (path only), page title, time on page | Visitor's browser | Page views: 90 days. Visit summary: 13 months. Daily totals: indefinitely, with no personal data | Website improvement, marketing reporting |
| Where the visit came from (referring site's host, UTM tags) | Page address and referrer | As above | Marketing attribution |
| Approximate location (country, state, city) | Vercel's network edge in Sydney, worked out from the IP address | As above. **The IP address itself is not stored** | Regional reporting |
| Device type, operating system, browser family | User-agent header | As above | Reporting, bot filtering |
| A random visit key | Created in the browser tab (sessionStorage) | As above | Joins one visit's pages together |
| A random visitor key | Created only if the visitor ticks "Remember me" (localStorage) | 13 months after their last visit | Recognises a returning visitor |
| Name, email, chat messages | Typed by the visitor | Support ticket. Chats that never become a lead have their personal details and messages removed after 24 months | Answering the question |
| Business phone, practice name, practice type, size, software in use, features asked about | Read from the visitor's own messages | Chat profile. Copied to a lead only for sales enquiries | Sales follow-up |
| Marketing permission (email, SMS), with time and mobile number | Ticked by the visitor; unticked by default | On the lead | Spam Act consent records |

Not collected: cookies, device fingerprints, GPS or precise location, IP addresses, query strings other than UTM tags
(anything with "@" in the path is dropped), and nothing from the Kavanii app.

## 3. Sensitive and health information (APP 3, 6, 11)

The chat isn't meant for patient information, and every chat shows: "Please don't share patient details (names,
Medicare numbers or health information) in this chat."

- **Before anything is stored**, Medicare numbers and IHIs are replaced with "[Medicare number removed]". This already
  applied before this work.
- **Before any marketing use** (the facts read from a chat, the end-of-chat summary, the lead, the dashboard), stronger
  rules also remove any sentence that talks about a patient and their health, patient names and dates of birth.
  (Decision D2.)
- **A message that mentions a patient is never used to qualify a lead.** It's skipped entirely, and only a count of such
  messages is kept.
- The transcript stays on the support ticket as written (minus Medicare and IHI numbers), so support can see what was
  said. Access to tickets follows the existing support permissions.

## 4. Where data is kept and processed (APP 8)

- Database: Neon Postgres, Sydney region. Application: Vercel, Sydney region (syd1).
- AI: **changed 11 Dec 2026 (replaces decision D7).** The website chat's AI (the assistant's answers, the wording of
  qualifying questions and end-of-chat summaries) runs on OpenAI, in the United States. This is an overseas disclosure
  under APP 8: the privacy policy must say so, and the privacy officer should sign it off. What's sent is the visitor's
  chat text after patient and clinical text is removed and the Back Office's AI redaction has run (emails, phone
  numbers, Medicare numbers and similar are masked). Chats themselves are still stored only in Australia. Setting
  `Ai:WebsiteChat:Offshore` to false puts the website chat back on Australian AI only (Bedrock in Sydney), or rules
  when that isn't set up. Customers' in-app chats and all other customer data still use Australian AI only.
- Nothing is sent to advertising platforms (Google Ads, Meta and so on).
- Booking a sales call: when a visitor clicks "Book a time" in the chat, Calendly's booking window opens on the page.
  Calendly (a US service) loads only at that click, and what the visitor types there goes to Calendly under its own
  privacy policy. The Back Office records only that the link was clicked (decision D6) and sends Calendly nothing.

## 5. Consent and choice (APP 1, 5, 7; Spam Act)

- **Remember me** (D1): returning visitors are only recognised after they tick "Remember me" in the chat's privacy
  panel. Unticking it deletes the visitor record. Browsers that send Global Privacy Control or Do Not Track are never
  remembered.
- **Marketing email and SMS**: a separate, unticked option on the chat form ("Email me Kavanii news and offers"), and an
  optional "Stay in touch" card in sales chats with separate email and SMS boxes. SMS needs a mobile number. The time,
  channel and source ("website chat") are recorded on the lead. Every marketing message keeps its existing working
  unsubscribe.
- **Collection notice**: the chat's privacy panel says what's collected and links to the privacy policy
  (Support → Website chat → Privacy and tracking → Privacy policy address).

## 6. Use for sales (APP 6, 7)

A chat becomes a lead only when it is a sales enquiry (pricing, demo, trial, moving from other software), names a
practice, or shows interest in a practice type that's coming soon. It never does for an existing customer's chat, or a
support question. (Decision D4.) Hot-lead alerts go to the lead's owner (or the Sales team) in the Back Office and by
email. There are no SMS alerts. (Decision D5.)

## 7. Access, correction and deletion (APP 12, 13)

Marketing → Results & analytics → Website & chat → "Privacy request: forget a person". This needs marketing oversight.
For an email address, it:

- removes the person's name, email and messages from their website chats;
- clears what was learned from those chats;
- deletes the visits linked to them, and any remembered visitor record.

Leads are left for staff to delete or correct in Leads, because a lead may hold information from other sources. The
action is recorded in the audit log.

## 8. Retention (APP 11.2)

All of these can be changed in Support → Website chat → Privacy and tracking. (Decision D3.)

| What | Kept for | Then |
|---|---|---|
| Page views and other events | 90 days | Deleted nightly |
| Visit summaries and remembered visitors | 13 months after last seen | Deleted nightly |
| Daily totals | Indefinitely | Hold no personal information |
| Website chats that never became a lead | 24 months | Visitor's details and messages removed; counts kept |

## 9. Security (APP 11.1)

- Public endpoints accept calls only from the allowed websites, are rate-limited per IP address, and cap the request
  size.
- Visitors get no access to staff, customer or other visitors' data.
- Bots are ignored.
- Staff screens need the Website insights or Marketing permission. Changing scoring needs marketing oversight.
- Settings are stored encrypted.

## 10. Risks and how they're handled

| Risk | Handling |
|---|---|
| A visitor types patient details | Warning shown. Medicare numbers and IHIs removed on arrival. Clinical sentences removed before marketing use. Those messages are never used to qualify |
| Tracking inside the app | Script not used there, and app addresses refused by the server |
| Re-identifying visitors | No cookies, fingerprints or stored IPs. Long-term key only after opt-in, and never with GPC/DNT |
| AI processing offshore | Website chat text goes to OpenAI (US) after clinical text is removed and redaction; disclosed in the chat's privacy panel and the policy; one setting turns it off. Everything else stays in Australia |
| Marketing without consent | Separate unticked consent, recorded with source and time. Leads aren't emailed without it |
| Keeping data too long | Nightly retention job with configurable periods |

**Open items:**

- The privacy officer should approve the wording below.
- Confirm Vercel's geolocation headers are acceptable as "approximate location".
- Add the privacy policy address in the Back Office before switching tracking on.

## 11. Draft privacy policy section (for kavanii.com.au/privacy)

> **Our website and chat**
>
> When you visit kavanii.com.au, we count the pages you look at, how long you spend on them, which website or campaign
> brought you here, the type of device and browser you use, and your approximate location (state and city), which our
> hosting provider works out from your internet address. We don't store your internet address, we don't use cookies or
> advertising trackers for this, and we don't share it with advertising platforms. We use it to improve our website and
> understand which of our marketing works.
>
> If you choose "Remember me" in the chat's privacy panel, we keep a random code in your browser so we can recognise
> you when you come back. You can turn it off at any time in the same panel. If your browser sends a "do not track" or
> Global Privacy Control signal, we never remember you between visits.
>
> When you use our chat, we keep your name, email address and the conversation so we can answer you and follow up. If
> you ask about using Kavanii for your practice, we may record details about your practice that you give us (such as
> its type, size and the software you use) so our sales team can help. Please don't share patient or health
> information in the chat. If you do, we remove it before using the chat for anything other than answering you.
>
> We'll only send you marketing emails or text messages if you tick the box to agree. Every message includes a way to
> unsubscribe.
>
> Our website chat assistant uses an AI service provided by OpenAI, which processes chat messages in the United States
> to answer them and summarise the conversation. We remove anything that looks like patient or health information
> first. All of this information is stored in Australia. We delete page-by-page visit details after 90 days and visit summaries after 13 months. If a chat doesn't
> lead to an enquiry, we remove your details from it after 24 months.
>
> To ask what we hold about you, correct it or have it deleted, contact [privacy contact email].
