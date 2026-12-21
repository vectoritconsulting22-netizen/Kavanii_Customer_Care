# Kavanii ↔ Back Office API contract (v13)


The Kavanii Back Office runs Kavanii's own subscription billing (on Stripe) and support desk. It is a separate app with its
own database. Kavanii (the practice management app) and the Back Office talk to each other only through the APIs below.
Neither app reads the other's database.

- v1: authentication, health and a read-only practice summary (sections 1 to 4).
- v2: billing (section 5).
- v3: the support desk and live chat (section 6).
- v4: the subscription lifecycle, settings and trial credits (section 7; Platform Owner decisions D1, D2, D9, D13, 6 Dec 2026).
- v5: money operations (5.3 mirror events, 7.6 credit adjustments).
- v6: pricing and features: plan features and scheduled price changes (section 8; decisions D3, D7, D16).
- v7: plan change preview, cancel and undo from Kavanii (5.5 to 5.7), invoice source (5.2), and billing notices
  (section 9; decisions D8, D14, D17). The location charge from v6 is withdrawn: the price depends only on practitioners.
- v8: usage and credits (section 10; decisions D4, D5, D17, Phase 5). Credit notices go out as billing notices (9.1).
- v9: website trial sign-ups (section 11; decisions of 8 Dec 2026: no card at trial start, the website plan is only
  pre-selected, reminders after 2 and 5 days, a pipeline lead and a "New sign-ups" list).
- v10: subscription review fixes (8 Dec 2026). 7.2: `trialEndsAt` is the exact moment the trial ends and `paymentSetUp`
  says a plan is paid for, so Kavanii never pauses a trial that chose a plan; `past_due` is a warning only, the Back
  Office decides grace and suspension. 5.9: promotion codes on Kavanii's Plan page.
- v11: the practice referral program (section 12; approved 13 Dec 2026, decisions D1 to D8). 11.1 takes an optional
  `referralCode`; two new notice triggers (9.2).
- v12: the in-app satisfaction rating (section 13; strategy tracking approved 13 Dec 2026). Optional for Kavanii: the
  Back Office's NPS, promoter referral asks and detractor calls start when ratings arrive. The onboarding steps in 7.5
  now also mark a trial "activated" the first time all of them are done.
- v13: a verified mobile on website trial sign-ups (11.3, 21 Dec 2026). The owner's Australian mobile is verified by an
  SMS code (sent from Kavanii's own Burst SMS account) before the trial starts, and becomes the practice's mobile.

## 1. Authentication (both directions, same rules)

Each app issues tokens for calls **to itself** (OAuth 2.0 client credentials, RFC 6749 §4.4).

```
POST {app}/service/token            (Kavanii)
POST {app}/connect/token            (Back Office)
Content-Type: application/x-www-form-urlencoded

grant_type=client_credentials&client_id=<id>&client_secret=<secret>&scope=<space separated, optional>
```

200:

```json
{ "access_token": "<jwt>", "token_type": "Bearer", "expires_in": 900, "scope": "practices.read" }
```

400 `{ "error": "invalid_request" | "unsupported_grant_type" | "invalid_scope" }`, 401 `{ "error": "invalid_client" }`.

- Token: JWT, HS256, lifetime 15 minutes. Claims: `sub` = client id, `scope` (space separated), `iss`, `aud`.
  - Kavanii issues `iss` = `aud` = `kavanii-service`.
  - The Back Office issues `iss` = `aud` = `kavanii-backoffice-service`.
- Each app's signing key is its own (Kavanii: `ServiceApi:SigningKey`; Back Office: `ServiceApi:SigningKey`), at least 32
  bytes, never shared.
- Clients are configured on the receiving app as `ServiceApi:Clients:<clientId>:SecretSha256` (lower-case hex SHA-256 of
  the secret) and `ServiceApi:Clients:<clientId>:Scopes` (space separated). The plain secret is held only by the caller.
  Comparison is constant-time. No client configured = the token endpoint refuses everything.
- A requested scope the client doesn't hold → `invalid_scope`. No `scope` asked for → all the client's scopes.
- Calls: `Authorization: Bearer <access_token>`. Missing or bad token → 401; valid token without the scope → 403.
- The caller caches the token until 60 seconds before it expires.
- Every call is written to the receiving app's audit log: client id, method, path, status. Never bodies or secrets.
  (Back Office: calls without a valid token aren't written to the audit log, only to the server log, so a flood can't
  bury real entries.)
- HTTPS only outside a developer's machine.

## 2. Health

`GET {app}/health` — anonymous. 200 `{ "status": "ok" }` (Back Office adds `"database": "ok"`); 503 when not healthy.

## 3. Ping

`GET {kavanii}/service/v1/ping` and `GET {backoffice}/api/v1/ping` — any valid token.

```json
{ "service": "kavanii" | "backoffice", "clientId": "backoffice", "scopes": ["practices.read"], "time": "2026-11-30T10:00:00Z" }
```

## 4. Kavanii: practices (scope `practices.read`)

`GET {kavanii}/service/v1/practices?page=1&pageSize=100&search=` — every practice, for matching billing customers.

```json
{ "page": 1, "pageSize": 100, "total": 34,
  "items": [ { "practiceId": "guid", "name": "City Physio", "subscriptionId": "zoho id or null", "subscriptionStatus": "trial",
               "createdUtc": "2026-01-01T00:00:00Z" or null } ] }
```

`GET {kavanii}/service/v1/practices/{practiceId}/summary`

```json
{ "practiceId": "guid", "name": "City Physio", "abn": "12 345 678 901",
  "owners": [ { "name": "Ada Lovelace", "email": "ada@example.com" } ],
  "activePractitioners": 4, "activeStaff": 9, "locations": 2, "smsSentLast30Days": 812,
  "subscription": { "id": "zoho id or null", "status": "trial", "planCode": "KAV102", "places": 5,
                    "trialEndsAt": "2026-12-14T00:00:00Z" } }
```

404 `{ "error": "not_found" }` for an unknown practice. Patient data is never part of any response.

## 5. Billing (v2)

Decisions behind it: the five practitioner tiers are kept (1, 5, 8, 12, 15 practitioners; $40, $85, $130, $175, $265 a
month **excluding GST**); annual = 10 × monthly (2 months free); GST 10% is added on every invoice; card or BECS direct
debit; 14-day trial, no card. Practices still sign up through Kavanii's own sign-up page (a 14-day trial with one place);
the Back Office picks new practices up from `GET /service/v1/practices` every 15 minutes, so it never has to be public.

### 5.1 Kavanii: set a practice's subscription (scope `subscriptions.write`)

`PUT {kavanii}/service/v1/practices/{practiceId}/subscription`

```json
{ "status": "trial" | "active" | "past_due" | "cancelled" | "trial_expired",
  "planCode": "KAV102", "interval": "month" | "year", "places": 5,
  "trialEndsAt": "2026-12-14T00:00:00Z", "currentPeriodEnd": "2027-01-14T00:00:00Z", "cancelAtPeriodEnd": false }
```

200 `{ "practiceId": "guid", "status": "active", "places": 5, "provider": "backoffice" }`; 400 `{ "error": "invalid_request",
"message": "…" }` (unknown status, places under 1); 404 `not_found`.

- The first call marks the practice as billed by the Back Office (`Business.BillingProvider = "backoffice"`). From then on
  Kavanii ignores Zoho's subscription callback for that practice.
- Kavanii's existing access rules act on `status`: trial (until the trial end), active, past_due (7 days' grace, then
  paused), cancelled and trial_expired (paused). `places` becomes the practitioner limit.
- Idempotent: the same body twice changes nothing the second time.

### 5.2 Back Office: for Kavanii's Settings, Subscription (scopes `subscriptions.read` / `subscriptions.write`)

All amounts are in cents, AUD. 404 `{ "error": "not_found" }` when the Back Office doesn't know the practice.

`GET {backoffice}/api/v1/practices/{practiceId}/subscription` (read)

```json
{ "status": "trial", "planCode": "KAV102", "planName": "Up to 5 practitioners", "interval": "month", "places": 5,
  "trialEndsAt": "2026-12-14T00:00:00Z", "currentPeriodEnd": null, "cancelAtPeriodEnd": false,
  "nextPayment": { "dueAt": "2026-12-14T00:00:00Z", "amountExGst": 8500, "gst": 850, "amountIncGst": 9350 },
  "paymentMethod": { "type": "card" | "au_becs_debit" | null, "label": "Visa ending 4242" },
  "legacyPriceUntil": "2027-12-01T00:00:00Z",
  "plans": [ { "code": "KAV101", "name": "1 practitioner", "practitioners": 1, "monthlyExGst": 4000, "annualExGst": 40000,
               "features": [ "Appointments and calendar", "Online booking", "…" ] } ] }
```

`POST {backoffice}/api/v1/practices/{practiceId}/checkout` (write) `{ "planCode": "KAV105", "interval": "year", "returnUrl": "https://…" }`

- No Stripe subscription yet → 200 `{ "url": "<Stripe Checkout page>" }` (subscription mode, card or BECS direct debit).
- An existing subscription → the plan is changed in place, charged or credited pro rata → 200 `{ "url": null, "changed": true }`.
- `returnUrl` must start with one of `Kavanii:ReturnUrls` (comma separated); otherwise 400 `invalid_return_url`.

`POST {backoffice}/api/v1/practices/{practiceId}/portal` (write) `{ "returnUrl": "https://…" }` → 200 `{ "url": "<Stripe Customer
Portal>" }` to update the card or direct debit, see invoices, or cancel at the end of the period. 409 `{ "error": "no_customer" }`
before the practice has a Stripe customer.

`GET {backoffice}/api/v1/practices/{practiceId}/invoices` (read) → `{ "items": [ { "id": "in_…", "number": "KAV-0012",
"date": "…", "totalIncGst": 9350, "status": "paid" | "open" | "void" | "uncollectible", "pdfUrl": "<Stripe hosted PDF>",
"source": "stripe" | "zoho" } ] }` — only that practice's invoices, newest first, up to 24. `source` is "zoho" for history
imported from Zoho Billing (no PDF, never charged again).

### 5.3 Stripe → Back Office

`POST {backoffice}/webhooks/stripe` (anonymous; `Stripe-Signature` checked with `Stripe:WebhookSecret`; each event id handled
once). Events: `checkout.session.completed`, `customer.subscription.created|updated|deleted`, `invoice.paid`,
`invoice.payment_failed`. After each, the Back Office sends the practice's status to Kavanii (5.1); if Kavanii can't be
reached, it retries from an outbox until it can.

Since v5 (money operations) the Back Office also keeps its own copy of invoices, refunds, credit notes and disputes from
these events: `invoice.finalized`, `invoice.paid`, `invoice.payment_failed`, `invoice.voided`,
`invoice.marked_uncollectible`, `charge.refunded`, `credit_note.created`, `charge.dispute.created`,
`charge.dispute.updated`, `charge.dispute.closed`. Each copy keeps the time of the last Stripe event applied to it, so an
older event arriving late never undoes a newer one. Only invoices on a subscription change the practice's status; refund,
credit note and dispute events never do, so nothing new is sent to Kavanii for them.

## 6. Support desk and live chat (v3)

Decisions behind it: the desk's first release takes email in and gives Kavanii staff an agent console (phone comes later).
In Kavanii, help guides are suggested first
(Kavanii's own help, no Back Office call); "Talk to a person" starts a chat; with no agent available the message becomes a
ticket ("leave a message"). Every chat is saved as a ticket. Every signed-in Kavanii staff member can chat and raise
tickets and sees their own; the practice owner sees all the practice's tickets and chats. Live delivery to the person in
Kavanii uses Kavanii's SignalR, fed by the ticket-events call (6.4); polling `GET …/chats/{chatId}?after=` is the fallback.

The Back Office is Kavanii's only support desk: the Support Centre and "Talk to a person" always come here.

**No patient or clinical data goes to the Back Office.** Kavanii refuses text that looks like a Medicare or IHI number
before calling, and shows a warning not to attach patient information. Page context is a pattern (`/patients/edit/:id`),
never ids or query strings.

### 6.1 Common rules (Kavanii → Back Office)

Scopes: `tickets.write` for 6.2, `chat.write` for 6.3. A token without the scope → 403.

**The practice is always in the path** and comes from the signed-in person's Kavanii token, never from the browser. A
ticket or chat of another practice is `404 not_found`, exactly as if it didn't exist.

**The person** is sent on every call in two headers, set by Kavanii from the signed-in token:

```
X-Kavanii-User: <Kavanii user id, guid>
X-Kavanii-Owner: true | false        (true when the person holds the Owner role)
```

Missing or not a guid → `400 { "error": "invalid_request", "message": "X-Kavanii-User must be the Kavanii user id." }`.
Visibility: a ticket or chat is visible when its `raisedBy.userId` is that user, or when `X-Kavanii-Owner` is `true`.
A ticket that isn't visible is `404 not_found`. The Back Office trusts these headers only because the caller holds a
`tickets.write` / `chat.write` token, which only Kavanii's server has.

**Idempotency.** Calls that create something (`POST …/tickets`, `POST …/replies`, `POST …/chats`,
`POST …/chats/{chatId}/messages`) take an `Idempotency-Key` header (any string up to 100 characters; Kavanii uses a new
guid per user action and reuses it on a retry). The key is remembered per practice. The same key again from the **same
person** (`X-Kavanii-User`) returns the **same** resource with `200` (the first answer is `201`) and creates nothing. The
same key from another person of the practice → `409 idempotency_key_in_use`, and nothing of the first resource is shown.
Without the header the call still works but isn't protected against a retry.

**Errors** are JSON `{ "error": "<code>", "message": "<plain English, safe to show staff>" }`:

| Status | error | When |
| --- | --- | --- |
| 400 | `invalid_request` | a missing or bad field (the message says which) |
| 400 | `invalid_attachment` | not a PNG, JPG or PDF by its file signature, over 10 MB, or more than 3 files in one call |
| 404 | `not_found` | unknown item, another practice's item, or not visible to the person |
| 409 | `ticket_closed` | reply to a closed ticket (raise a new one) |
| 409 | `ticket_not_solved` | confirming or rating a ticket that isn't solved or closed (6.2) |
| 409 | `chat_ended` | message on an ended chat |
| 409 | `idempotency_key_in_use` | an `Idempotency-Key` another person of the practice already used |
| 429 | | more than `RateLimiting:ServicePermitsPerMinute` calls a minute from one IP |
| 413 | | body over 45 MB |

**Shapes.** Times are UTC ISO 8601 with `Z`. Ids are guids, except message ids, which are numbers that only go up
(`after=` uses them).

Ticket (a list item):

```json
{ "id": "guid", "number": "KAV-123", "subject": "Can't print invoices",
  "status": "open | pending | solved | closed",
  "source": "kavanii | chat | email | import",
  "category": "technical", "impact": "medium or null",
  "priority": "low | medium | high | urgent | null",
  "replyByUtc": "… or null",
  "raisedBy": { "userId": "guid or null", "name": "Ada Lovelace" },
  "mine": true,
  "chatId": "guid or null",
  "createdUtc": "…", "updatedUtc": "…" }
```

`priority` is set by the desk, not by the person raising the ticket: the AI reads a new ticket once, when it arrives, and
sets it (with the AI switched off, the keyword rules do); after that only an agent changes it. It's `null` until set.
`replyByUtc` is when support's first reply is due (the response target for the ticket's severity and the practice's
plan); it's `null` once support has replied, while the ticket is waiting on the customer, and when it isn't active.

`mine` is true when `raisedBy.userId` is the `X-Kavanii-User`. Ticket detail is a Ticket plus
`"description"` (the first message's text), `"messages": [ Message ]` (oldest first; public messages only, never
internal notes) and `"canReply"` (false when closed).

Message:

```json
{ "id": 4182, "from": "customer | support | system", "author": "Ada Lovelace",
  "text": "…", "createdUtc": "…",
  "attachments": [ { "id": "guid", "fileName": "screen.png", "contentType": "image/png", "size": 48211 } ] }
```

Statuses: `open` (support has it), `pending` (support is waiting on the customer), `solved`, `closed` (final; replies are
refused). A customer reply to a `pending` or `solved` ticket reopens it (`open`).

The desk works with finer statuses of its own and only ever sends these four. Its mapping: New, Assigned, Acknowledged,
In progress, Pending technical team, Pending third party, Escalated and Reopened are `open`; Pending customer is
`pending`; Resolved and Customer confirmation are `solved`; Closed and Duplicate are `closed`. A `ticket.status` event
(6.4) is sent only when one of these four changes. A `solved` ticket the person doesn't answer or confirm within 7 days
becomes `closed` on its own (with a `ticket.status` event).

`number` is the ticket's reference as text: `KAV-{year}-{000000}` for tickets raised from December 2026 (a sequence per
year, for example `KAV-2026-000123`); tickets raised earlier keep `KAV-1001` and so on. Kavanii shows it as given and
shouldn't parse it.

Attachments in a request: `"attachments": [ { "fileName": "screen.png", "contentBase64": "…" } ]`, up to 3 per call, each
a PNG, JPG or PDF of up to 10 MB, checked by file signature (the name and stated type are not trusted). The Back Office
stores the file name made safe.

### 6.2 Tickets (scope `tickets.write`)

`POST {backoffice}/api/v1/practices/{practiceId}/tickets`

```json
{ "subject": "Can't print invoices",
  "description": "When I press Print…",
  "category": "technical", "impact": "medium",
  "name": "Ada Lovelace", "email": "ada@example.com",
  "practiceName": "City Physio",
  "route": "/invoices/:id", "module": "Billing", "appVersion": "2026.11", "browser": "…",
  "attachments": [] }
```

`subject` is required (up to 150 characters), `description` 10 to 8000. `category` and `impact` use Kavanii's lists
(SupportCategories, SupportImpacts) and are optional: from December 2026 Kavanii no longer asks staff how urgent a ticket
is, and sends `impact` only for a security ticket (`critical`). A blank `impact` is stored as none; an unknown one is
refused. The AI sets the priority when the ticket arrives; when it isn't sure, the ticket goes straight to the least busy
available agent, who sets it. `name` and `email` are the person's, for the agent and email replies.
→ `201` Ticket detail (`source` = `kavanii`). The same `Idempotency-Key` → `200` with the same ticket.

`GET {backoffice}/api/v1/practices/{practiceId}/tickets?status=active&page=1&pageSize=50`
→ `200 { "page": 1, "pageSize": 50, "total": 3, "items": [ Ticket ] }`, latest activity first. `status` is optional
(`open`, `pending`, `solved`, `closed`, or `active` = open or pending). Staff get their own; the owner gets every ticket of
the practice. `pageSize` is 1 to 200.

`GET {backoffice}/api/v1/practices/{practiceId}/tickets/{ticketId}` → `200` Ticket detail, or `404 not_found`.

`POST {backoffice}/api/v1/practices/{practiceId}/tickets/{ticketId}/replies`
`{ "text": "Here's a screenshot.", "name": "Ada Lovelace", "attachments": [] }` (text 1 to 8000)
→ `201` Ticket detail. Reopens a `pending` or `solved` ticket; a `closed` one → `409 ticket_closed`. The person who
raised it or the owner may reply (anyone else gets `404`).

`GET {backoffice}/api/v1/practices/{practiceId}/tickets/{ticketId}/attachments/{attachmentId}` → `200` the file, with its
`Content-Type` and `Content-Disposition: attachment`. Only attachments on public messages of a visible ticket; anything
else is `404`.

`POST {backoffice}/api/v1/practices/{practiceId}/tickets/{ticketId}/confirm` (no body; added in v3.1, optional for
Kavanii) → `200` Ticket detail with `status` = `closed`: the person says a `solved` ticket is fixed. Already `closed` →
`200`, nothing changes. `open` or `pending` → `409 ticket_not_solved`. The person who raised it or the owner may confirm.

`POST {backoffice}/api/v1/practices/{practiceId}/tickets/{ticketId}/rating` `{ "score": 4, "comment": "Quick and clear." }`
(added in v3.1, optional for Kavanii) → `200` Ticket detail. Customer satisfaction for a `solved` or `closed` ticket:
`score` is a whole number 1 to 5 (else `400 invalid_request`), `comment` is optional, up to 1000 characters. A later
rating replaces the earlier one. `open` or `pending` → `409 ticket_not_solved`.

### 6.3 Chat (scope `chat.write`)

`GET {backoffice}/api/v1/chat/availability`

```json
{ "available": true,
  "agentsOnline": 2,
  "withinHours": true,
  "hours": { "timeZone": "Australia/Sydney", "days": "Mon-Fri", "opens": "08:00", "closes": "18:00",
             "text": "Monday to Friday, 8 am to 6 pm (Sydney time)" },
  "nextOpenUtc": null }
```

`available` = within support hours (`Support:Hours`, default Mon to Fri 08:00 to 18:00 Australia/Sydney) and at least one
agent online. An agent is online when a Support or Admin staff member has set themselves Available and their console has
checked in within the last 2 minutes. `nextOpenUtc` is the next opening time when outside hours, else null. No person
headers are needed for this call.

`POST {backoffice}/api/v1/practices/{practiceId}/chats`

```json
{ "text": "How do I add a second location?",
  "name": "Ada Lovelace", "email": "ada@example.com", "practiceName": "City Physio",
  "route": "/settings/locations", "module": "Settings",
  "leaveMessage": false }
```

`text` (1 to 2000) is the first message. `leaveMessage: true` means the person chose "leave a message".
→ `201 { "mode": "chat | ticket", "chat": Chat or null, "ticket": Ticket detail }`:

- An agent is available and `leaveMessage` isn't true → `mode` = `chat`: a chat in `waiting` plus its ticket
  (`source` = `chat`). Agents see it in their queue.
- Otherwise → `mode` = `ticket`, `chat` = null: the message is saved as a ticket (`source` = `chat`) and support replies
  later, by email and in Kavanii.

Chat:

```json
{ "chatId": "guid", "ticketId": "guid", "number": "KAV-124",
  "state": "waiting | active | ended",
  "agentName": "Sam or null",
  "startedUtc": "…", "endedUtc": null,
  "raisedBy": { "userId": "guid", "name": "Ada Lovelace" },
  "messages": [ Message ] }
```

`GET {backoffice}/api/v1/practices/{practiceId}/chats/{chatId}?after=4182` → `200` Chat whose `messages` are only those
with an id greater than `after` (all of them without it). This is the polling fallback: Kavanii polls every few seconds
while it has no live connection.

`POST {backoffice}/api/v1/practices/{practiceId}/chats/{chatId}/messages` `{ "text": "…", "name": "Ada Lovelace" }`
(text 1 to 2000) → `201` Message. An ended chat → `409 chat_ended` (the person can reply on the ticket instead).

`POST {backoffice}/api/v1/practices/{practiceId}/chats/{chatId}/end` → `200` Chat with `state` = `ended`. Ending an
ended chat changes nothing (still `200`). The ticket stays for support to finish.

### 6.4 Back Office → Kavanii: ticket events (scope `tickets.notify`)

`POST {kavanii}/service/v1/practices/{practiceId}/ticket-events`

```json
{ "eventId": "guid",
  "type": "ticket.replied | ticket.status | chat.accepted | chat.message | chat.ended",
  "userId": "guid",
  "ticketId": "guid", "number": "KAV-123", "status": "pending",
  "chatId": "guid or null",
  "agentName": "Sam or null",
  "message": "Message or null",
  "occurredUtc": "…" }
```

`eventId` is unique per event. `userId` is the Kavanii person to tell (who raised the ticket). `message` is set for
`chat.message` and `ticket.replied`.

→ `200 { "received": true, "duplicate": false }`. `400 invalid_request` for a bad body or unknown type; `404 not_found`
for an unknown practice, or a `userId` that isn't an active member of that practice. A 4xx is final: the Back Office
doesn't send that event again.

What Kavanii does:

- Sends a SignalR message `SupportEvent` (the body above) to that person's own browser sessions only.
- `ticket.replied` and `ticket.status` also add a bell item for that person ("Kavanii support replied to your ticket",
  "Ticket KAV-123 is now: Awaiting your reply"), linking to `/support/tickets/{ticketId}`. The bell text never carries the
  subject or message text. Chat messages don't ring the bell; the person is in the chat.
- Idempotent on `eventId`: the same event again → `200` with `duplicate: true`, and no second bell item.

The Back Office sends events from an outbox: a failure (Kavanii down, 5xx, timeout) waits 5 seconds, then 10, 20 and so
on up to 10 minutes between tries, and gives up after 2 days.

### 6.5 Email in (provider → Back Office)

`POST {backoffice}/webhooks/email`, header `X-Email-Key: <Email:InboundKey>` (compared in constant time), JSON from the
email provider's inbound parse (any provider that can post JSON, or a small adapter):

```json
{ "from": "ada@example.com", "fromName": "Ada Lovelace", "to": "support@kavanii.com.au",
  "subject": "Re: [KAV-123] Can't print invoices", "text": "…", "html": "…",
  "messageId": "<abc@mail.example>", "inReplyTo": "<kav-123-…@kavanii.com.au>",
  "attachments": [ { "fileName": "a.png", "contentType": "image/png", "contentBase64": "…" } ],
  "authenticated": true }
```

`html`, `inReplyTo`, `attachments` and `authenticated` are optional. `authenticated` is the email provider's verdict that
the `from` address passed SPF, DKIM or DMARC (true only when it did; missing = `false`). → `200 { "ticketId": "guid",
"number": "KAV-123", "threaded": true, "duplicate": false }`. A wrong or missing key → `401`. A body over 45 MB → `413`.
Calls to `/webhooks/*` share the per-IP limit of the service API (`RateLimiting:ServicePermitsPerMinute`, default 300 a
minute) → `429`.

- Threading: the ticket's reference in square brackets in the subject (`[KAV-2026-000123]`, or `[KAV-1001]` for older
  tickets), else `inReplyTo` matching a message the desk sent or received, **and** the sender
  (`from`) is the ticket's requester or has already emailed onto that ticket. Anyone else gets a new ticket. A reply to a
  closed ticket starts a new ticket that mentions the old number.
- An unknown sender still gets a ticket, not linked to a practice; an agent links it. A new ticket is linked to a practice
  on its own only when `authenticated` is `true` and the sender's earlier tickets are all linked to that same practice.
- Only the HTML's first 200 KB is read when there's no `text`.
- The same `messageId` twice → `duplicate: true`, nothing added. Only PNG, JPG and PDF attachments up to 10 MB are kept;
  the ticket notes how many were left out.

Agent replies go out by email to the requester's address with the subject `[<reference>] <subject>`, through the outbox.

## 7. Subscription lifecycle, settings and trial credits (v4)

Decisions: D1 (11 statuses, kept apart from app access), D2 (14-day trial, about $20 of AI credits, set in the Back Office),
D9 (one Stripe customer per practice, owned by the Back Office), D13 (unused trials kept 30 days, never erased automatically).

### 7.1 Statuses

The Back Office decides the status; Kavanii decides what the practice can do with it. Kavanii still accepts the v2 words.

| Status | Meaning | Kavanii access |
| --- | --- | --- |
| `pending_activation` | Signed up, owner hasn't confirmed their email | Trial |
| `trial` | Trial active | Trial (until `trialEndsAt`, then Suspended) |
| `trial_extended` | Trial lengthened by staff | Trial (until `trialEndsAt`, then Suspended) |
| `trial_expired` | Trial ended without a plan | Suspended |
| `active` | Paid up | Active |
| `past_due` | Payment overdue (Stripe is retrying) | Grace |
| `grace_period` | Retries done; last days to pay | Grace (until `graceEndsAt`, then Suspended) |
| `suspended` | Unpaid after grace | Suspended |
| `cancellation_scheduled` | Ends at `currentPeriodEnd` | Active |
| `cancelled` | Ended | Suspended |
| `reactivated` | Paying again after suspension or cancellation (for 30 days) | Active |

Kavanii access states: **Active**, **Trial** (no Medicare/DVA claims), **Grace** (everything works, banner), **Suspended**
(the owner can sign in, see billing, pay and export records; other staff can read patient records but change nothing),
**Blocked** (only for a practice closed by the Platform Owner or blocked for a security reason; nobody works).

### 7.2 Set a practice's subscription (5.1, extended)

`PUT {kavanii}/service/v1/practices/{practiceId}/subscription` adds:

```json
{ "status": "grace_period", "graceEndsAt": "2026-12-20T00:00:00Z", "stripeCustomerId": "cus_123" }
```

- Kavanii now stores `interval`, `currentPeriodEnd`, `cancelAtPeriodEnd`, `graceEndsAt` and `stripeCustomerId` (the owner's
  Subscription page shows the renewal date; Kavanii's credit purchases use the same Stripe customer).
- `graceEndsAt` missing: for `grace_period`, Kavanii counts its own grace days from when it first saw it. `past_due` (Stripe
  is still retrying) is a warning only in Kavanii: the Back Office moves it to `grace_period` with `graceEndsAt`, then to
  `suspended`, and Kavanii follows.
- `trialEndsAt` (v10) is the exact moment the trial ends (Stripe's first charge, when a plan is chosen, is at the same
  moment). Kavanii ends the trial then, not at midnight on that date.
- `paymentSetUp` (v10): `true` while the practice has a Stripe subscription that isn't cancelled. A trial with payment set
  up carries on into its plan when it ends (no pause while Stripe takes the first payment); Kavanii's screens stop asking
  the owner to choose a plan. Missing: Kavanii keeps what it had.

### 7.3 Kavanii: subscription settings (scope `subscriptions.write`)

`PUT {kavanii}/service/v1/settings/subscription`

```json
{ "trialDays": 14, "graceDays": 7, "trialAiCredits": 1000, "unusedTrialRetentionDays": 30 }
```

200 with the stored values. Ranges: trialDays 1–90, graceDays 0–60, trialAiCredits 0–100000, unusedTrialRetentionDays 7–365.
`GET` the same address returns them. The Back Office sends them whenever staff change a policy, and once a day.

- `trialDays`: the trial a self-signed-up practice gets.
- `graceDays`: used when `graceEndsAt` isn't sent.
- `trialAiCredits`: AI credits added to a new practice's AI wallet once, at sign-up (1,000 credits ≈ $20 at the $10 for 500 pack price).
- `unusedTrialRetentionDays`: how long a closed, unused trial is kept before the Platform Owner may approve its erasure.

### 7.4 Kavanii: add trial credits (scope `subscriptions.write`)

`POST {kavanii}/service/v1/practices/{practiceId}/credits/grant`

```json
{ "credits": 500, "reason": "Trial extension for onboarding", "reference": "bo-grant-7f3c…" }
```

200 `{ "practiceId": "guid", "credits": 500, "balance": 1500, "duplicate": false }`. Only while the practice is on a trial
status (`pending_activation`, `trial`, `trial_extended`); otherwise 409 `not_on_trial`. 1–10000 credits. The same `reference`
twice adds them once (`duplicate: true`). Recorded in the credit ledger as a promotional grant.

### 7.5 Practice summary (4, extended)

`GET {kavanii}/service/v1/practices/{id}/summary` adds `"ownerActivated": true` (the owner has confirmed their email) and
`"everPaid": true` (the practice has ever been on a paid status).


### 7.6 Kavanii: adjust credits (scope `subscriptions.write`, v5)

`POST {kavanii}/service/v1/practices/{practiceId}/credits/adjust`

```json
{
  "creditType": "ai",
  "credits": -200,
  "reason": "Gift given twice by mistake",
  "reference": "bo-adj-42",
  "requestedBy": "jo@kavanii.com.au",
  "approvedBy": "sam@kavanii.com.au"
}
```

- `creditType`: `ai` or `sms`. `credits`: a whole number, not 0; positive adds, negative takes away (any status, not only
  trials).
- `reference`: `bo-adj-<money request id>`. The same reference twice changes the balance once (`duplicate: true` and the
  balance as it is).
- `requestedBy`: the staff email who asked. `approvedBy`: the staff email who approved, or `null` when the amount was at or
  under the Back Office approval limit and no second person was needed. 400 `invalid_request` when `approvedBy` equals
  `requestedBy` (nobody approves their own).

200 `{ "practiceId": "guid", "creditType": "ai", "credits": -200, "balance": 1300, "duplicate": false }`.
409 `{ "error": "insufficient_balance", "balance": 150 }` when taking away more than the practice has (nothing changes).
400 for a bad type, 0 credits or a missing reason or reference. Recorded in the credit ledger as a staff adjustment with the
reason and both people.

## 8. Pricing and features (v6, changed in v7)

Decisions: D3 (keep the five practitioner tiers; annual = 10 × monthly), D7 (every existing feature stays in every plan;
AI is paid with credits; practitioners are what the plans differ by; customers never lose a feature they have), D16 (a
price rise needs a second person to approve it).

**v7: there is no location charge.** The Platform Owner confirmed on 7 Dec 2026 that Kavanii's price depends only on the
number of practitioners. The v6 location terms are withdrawn: the Back Office no longer sends `locationsIncluded` or
`extraLocationPriceCents` in `PUT …/subscription`, no longer adds an "Extra location" item to Stripe subscriptions, and
plan cards no longer carry `locationsIncluded` or `extraLocationMonthlyExGst`. Kavanii should ignore those fields if it
stored them and must not show a per-location charge.

### 8.3 Plan cards (5.2, extended)

Each plan in `GET {backoffice}/api/v1/practices/{practiceId}/subscription` has `features`: the plain names of what the plan
includes, in display order (for example "Online booking", "Medicare, DVA and health fund claiming", "AI features (paid
with credits)"). Today every plan has the same list.

### 8.4 Scheduled price changes

A plan price can be changed from a future date (at least 30 days ahead by default). New sign-ups get the new price from
that date: `plans[].monthlyExGst` / `annualExGst` change on the day. Practices already paying move at their first renewal
on or after it, with no part-period charge; the next `PUT …/subscription` is unchanged (the plan code stays the same).
Kavanii needs no change for this. Practices are told through a `price_change` notice (section 9) as soon as the change
is scheduled, and always before its "tell customers by" date.

## 5.5 to 5.7 Plan change preview, cancel and undo (v7)

Same service auth as checkout and the portal (scope `subscriptions.write`). Errors the practice can see come back as
`{ "message": "…" }` in plain words. 404 `{ "error": "not_found" }` for an unknown practice; 503 `billing_not_connected`
when Stripe isn't set up; 502 `stripe_error` when Stripe fails.

### 5.5 `POST {backoffice}/api/v1/practices/{practiceId}/preview`

`{ "planCode": "KAV103", "interval": "month" | "year" }` → 200

```json
{ "dueNowExGst": 1000, "dueNowGst": 100, "dueNowIncGst": 1100, "renewalIncGst": 16500,
  "renewalDate": "2027-01-14T00:00:00Z", "effective": "now" }
```

Cents. `dueNow*` is the part-period difference, from Stripe's upcoming invoice; below zero is a credit. It is added to
the next invoice, the same as checkout's plan change. `renewalIncGst` is what the next full period costs on the new plan.
`effective` is "now" today (plan changes apply straight away); "period_end" is reserved. 400 `{ message }` for an unknown or
inactive plan or a bad interval; 409 `{ message }` when there is no subscription yet (use checkout).

### 5.6 `POST {backoffice}/api/v1/practices/{practiceId}/cancel`

`{ "reason": "too_expensive" | "missing_features" | "switching" | "closing" | "not_using" | "other", "feedback": "…" }`
(`feedback` optional, up to 1000 characters) → 200 `{ "status": "cancellation_scheduled", "endsAt": "…" }`.

The plan ends at the end of the paid period (Stripe `cancel_at_period_end`); there is no refund. The reason and feedback
are kept. The new status is pushed to Kavanii (5.1) and a `cancellation_scheduled` notice is sent (section 9). Calling
it again while already cancelling changes nothing and returns the same body. 400 `{ message }` for a missing or unknown
reason; 409 `{ message }` when there's no paid plan or it has already ended.

### 5.7 `POST {backoffice}/api/v1/practices/{practiceId}/reactivate`

`{}` → 200 `{ "status": "active" | "reactivated", "renewsAt": "…" }`. Undoes a cancellation before the plan ends; the
status is pushed to Kavanii and a `reactivated` notice is sent. When nothing is cancelling it returns the current status.
409 `{ message }` when the plan has already ended (choose a plan through checkout instead).

### 5.9 Promotion codes: `POST {backoffice}/api/v1/practices/{practiceId}/promotion` (scope `subscriptions.write`)

```json
{ "code": "WELCOME20", "planCode": "KAV102", "interval": "month" }
```

200 `{ "code": "WELCOME20", "description": "20% off for 3 months" }` when the practice can use the code on that plan.
Nothing is applied. 400 `{ "error": "invalid_promotion_code", "message": "That code has expired." }` otherwise; the
message is written for the owner and Kavanii shows it as it is. A code must be live (approved and in Stripe), started,
not ended, not used up, for a plan (not an add-on or credits), for this plan and interval, for this kind of customer
(`new`: never subscribed; `existing`: has subscribed; partner and specialty codes: anyone), and not already used by this
practice when it is one per customer. Codes are matched ignoring case.

Checkout (5.2) takes the same code as an optional `promotionCode`. It is checked again with the same rules. A new
subscription: Stripe Checkout gets the code (and the session's metadata `promotion_id`); the use is counted when
`checkout.session.completed` arrives, once per practice. A plan change: Stripe applies the code to the subscription
straight away and the use is counted then. A code can't be added to a discount already waiting for the practice's first
Checkout (400 `invalid_promotion_code`).

D14: these calls change billing, so Kavanii asks the owner for a step-up (MFA) check before calling them. The Back Office
trusts the service token and does not check it again. Checking a code (5.9) changes nothing, so it needs no step-up.

## 9. Billing notices (v7)

Decision D17: the Back Office owns the notice rules, timing, wording and triggers. Kavanii delivers each notice by bell
and email to the practice's owners, and by SMS only when the notice is critical (payment, suspension or access).

### 9.1 Kavanii: deliver a notice (scope `subscriptions.write`)

`POST {kavanii}/service/v1/practices/{practiceId}/notices`

```json
{ "noticeId": "bo-payment_failed-6f1c…-20270114", "kind": "payment_failed", "severity": "info" | "warning" | "critical",
  "title": "We couldn't take your payment", "message": "Your payment of $93.50 didn't go through. …",
  "link": "/settings/subscription", "channels": [ "bell", "email", "sms" ] }
```

- `noticeId` up to 80 characters, `kind` up to 60, `title` up to 120, `message` up to 1000. `link` is a Kavanii path
  starting with `/`.
- 400 when `sms` is asked for and `severity` isn't `critical`.
- Kavanii sends to the practice's owners and answers 200 with every delivery:

```json
{ "noticeId": "…", "deliveries": [ { "channel": "bell", "userId": "…", "status": "sent" | "failed" | "skipped",
  "detail": null, "attempts": 1, "updatedUtc": "…" } ] }
```

- Posting the same `noticeId` again never sends twice: only deliveries that `failed` are tried again, and the full list
  comes back. `skipped` with a detail mentioning "test" means a test or QA practice (the Back Office records it as held back).
- 404 when Kavanii doesn't know the practice (the Back Office then emails the billing email directly).

`GET {kavanii}/service/v1/practices/{practiceId}/notices/{noticeId}` → the same body, or 404.

### 9.2 What the Back Office sends

Notice ids are `bo-<trigger>-<accountId>-<period>`, so each notice is made once. Triggers: `trial_ending_7`,
`trial_ending_3`, `trial_ending_1`, `trial_ending_0`, `trial_ended`, `payment_failed`, `payment_overdue`, `grace_ending`,
`suspended`, `renewal_reminder`, `card_expiring`, `card_update_request`, `cancellation_scheduled`, `cancellation_confirmed`,
`reactivated`, `price_change`, `referral_joined`, `referral_rewarded` (v11). Only `grace_ending` and `suspended` are critical (with SMS) by default. Staff can change
the wording, timing and channels.

The Back Office only uses Kavanii when the practice summary (section 4) lists at least one owner. With no owner to reach
it emails the practice's billing email itself. Money notices also go as a copy to the billing email when it isn't one of
the owners' addresses. Failures are tried again (1 minute, doubling to 1 hour, for up to two days).

The Back Office is the only sender of trial, payment and suspension notices (Platform Owner, 7 Dec 2026), and its trial
reminders start switched on. When a server is connected to the Back Office (`BackOffice:BaseUrl` set), Kavanii's
SubscriptionNoticeRunner still keeps statuses up to date (trial_expired, when a failed payment was first seen) but sends no
owner notices, so practices aren't told twice.

## 10. Usage and credits (v8)

Kavanii reports usage; the Back Office stores it, works out costs and margin, and decides credit notices (D17). Dates are
Sydney calendar dates (`yyyy-MM-dd`). No patient data. Phone and video minutes are paid with AI credits (D4) but reported
on their own.

A usage day (`UsageDay`):

```json
{
  "date": "2026-12-07", "smsSent": 42, "phoneMinutes": 18.5, "videoMinutes": 60,
  "sms": { "used": 45, "purchased": 0, "autoTopUp": 0, "promotion": 0, "adjustment": 0, "refunded": 0, "closingBalance": 955 },
  "ai":  { "used": 310, "purchased": 1000, "autoTopUp": 0, "promotion": 0, "adjustment": 0, "refunded": 0, "closingBalance": 2690 },
  "aiByFeature": { "notes": 120, "dictation": 40, "receptionist": 30, "telehealthVideo": 120, "copilot": 0, "other": 0 },
  "money": { "purchases": 1, "subtotalCents": 5000, "gstCents": 500, "totalCents": 5500, "refundedCents": 0 }
}
```

`money` is credit purchases paid that day (both credit types); `refundedCents` includes GST. `refunded` is credits taken
back by refunds and disputes (net). Totals have the same shape without `date`; their `closingBalance` is the balance at the
end of the range.

### 10.1 Kavanii: one practice's usage (scope `practices.read`)

`GET {kavanii}/service/v1/practices/{practiceId}/usage?from=2026-11-01&to=2026-12-07` (at most 400 days; 404 `not_found`)

200 `{ "practiceId", "from", "to", "timeZone": "Australia/Sydney", "days": [UsageDay, ...every day], "totals": Totals,
"balances": { "sms": 955, "ai": 2690, "asOfUtc": "..." } }`

### 10.2 Kavanii: every practice's usage (scope `practices.read`)

`GET {kavanii}/service/v1/usage?from=&to=&page=1&pageSize=100` (at most 31 days; `pageSize` 1–500)

200 `{ "from", "to", "timeZone", "page", "pageSize", "total", "platform": { "days": [UsageDay], "totals": Totals },
"practices": [ { "practiceId", "name", "days": [UsageDay, ...every day] } ] }`. Only practices with activity in the range
are listed (and counted in `total`). The Back Office pulls the last few days daily and replaces what it held for those
days, so a repeat pull is harmless.

### 10.3 Kavanii: credit balances and cycles (scope `practices.read`)

`GET {kavanii}/service/v1/credits/balances?page=1&pageSize=500`

200 `{ "page", "pageSize", "total", "asOfUtc", "items": [ { "practiceId", "creditType": "sms" | "ai", "balance": 120,
"cycleStartUtc": "...", "cycleStartBalance": 1000, "cycleReference": "purchase:7f3c..." } ] }`

A cycle starts at the practice's last credit addition (purchase, automatic top-up, promotion or grant, positive adjustment,
opening balance). `cycleStartBalance` is the balance right after it; `cycleReference` (up to 40 characters) names it. Only
wallets that have had an addition are listed.

### 10.4 Back Office: credit notices (uses 9.1)

Every hour the Back Office reads 10.3 and, per practice, credit type and cycle, works out the share used:
`(cycleStartBalance - balance) / cycleStartBalance`. At 50%, 75% and 90% it sends a notice by bell and email (90% is a
warning); at 100% (the balance is 0 or less) a critical notice by bell, email and SMS. Only the highest threshold newly
passed is sent; lower ones passed at the same time are not sent that cycle. The `noticeId` is fixed for practice, credit
type, cycle and threshold, so a retry never sends twice. A new purchase or top-up starts a new cycle.

## 11. Website trial sign-ups (v9)

A practice starts a free trial on the public website: it picks a plan (not binding) and gives a first name, last name,
practice or company name and email. No card. The website's server calls the Back Office with its own client (scope
`trials.create`); the Back Office makes the account and asks Kavanii to make the practice with an id the Back Office chose.
Kavanii emails the owner a "confirm your email and set your password" link. Kavanii's own `/register` page sends people to
the website.

### 11.1 Back Office: what the website calls

`GET {backoffice}/api/v1/public/plans` (no sign-in; rate limited)

200 `{ "plans": [Plan, ...], "trialDays": 14 }` (Plan as in 5.2: `code`, `name`, `practitioners`, `monthlyExGst`,
`annualExGst` in cents, `features`).

`POST {backoffice}/api/v1/trials/email-check` (scope `trials.create`) `{ "email" }`

200 `{ "registered": true|false, "startedHere": true|false, "verified": true|false }`. `registered` is true when a Kavanii
account uses the email or a trial was already started with it here (`startedHere`). `verified` is false when Kavanii
couldn't be asked; the sign-up checks again. 400 `invalid_email`.

`POST {backoffice}/api/v1/trials` (scope `trials.create`), header `Idempotency-Key` (8 to 100 letters, digits, `-`, `_`)

```json
{ "firstName": "Sam", "lastName": "Lee", "practiceName": "Lee Physio", "email": "sam@example.com",
  "planCode": "KAV102", "emailConsent": true, "referralCode": "HARBOURS-7K2",
  "attribution": { "landingPage", "referrer", "utmSource", "utmMedium", "utmCampaign", "utmTerm", "utmContent" } }
```

`referralCode` (optional, v11): the `?ref=` code the visitor arrived with. Keep it from the landing page through to the
sign-up. A code that can't be used is ignored and the trial still starts (see 12.1).

202 `{ "signupId", "status": "queued" | "created", "email", "trialDays" }`. The same key again answers the same (409
`idempotency_key_reused` if the email differs). 400 `invalid_request`, `invalid_email`, `email_too_long` (over 50
characters, the most Kavanii keeps), `idempotency_key_required`. 409 `email_registered` (a Kavanii account uses it: sign
in instead) or `already_started` (a trial was already started with it).

The Back Office then, in one go: makes the account (`pending_activation`, trial end = now + the trial length,
`interestedPlanCode` = the plan chosen if it's an active plan), adds the owner as the primary contact, adds or updates a
website lead at the Trial stage linked to the account (with the visit), and asks Kavanii (11.2) straight away. If Kavanii
can't be reached, the request is retried after 1, 5, 15, 60, 180 and then every 360 minutes, up to 12 tries; staff can try
again from Trials, New sign-ups. `interestedPlanCode` is also in 5.2's subscription answer so Kavanii's plan page can
pre-select it.

Reminders: while the account is still `pending_activation`, the Back Office asks Kavanii to send the confirmation email
again 2 days and 5 days after the practice was made (11.2 owner-invite). Once the owner confirms, Kavanii's summary says
`ownerActivated: true`, the hourly trial sync moves the account to `trial`, and no more reminders go.

### 11.2 Kavanii: making the practice (scopes `practices.write`, `practices.read`)

`POST {kavanii}/service/v1/practices` (scope `practices.write`)
`{ "practiceId", "firstName", "lastName", "practiceName", "email", "trialEndsAt" }`

201 `{ "practiceId", "ownerUserId", "created": true }`: the practice (status `trial`, no practitioner limit, the trial's AI
credits) and its owner, who is emailed the confirmation link. 200 `{ ..., "created": false }` when the practice already
exists (a retry). 409 `email_registered`. 400 `invalid_request` or `email_too_long`.

`POST {kavanii}/service/v1/owners/email-check` (scope `practices.read`) `{ "email" }` → 200 `{ "registered" }`.

`POST {kavanii}/service/v1/practices/{practiceId}/owner-invite` (scope `practices.write`) → 200 `{ "sent", "alreadyActive" }`;
nothing is sent when the owner has already confirmed. 404 when the practice isn't found.

### 11.3 Verified mobile (v13)

The sign-up form asks for the owner's Australian mobile (Australia only; the website shows no country choice) and texts
it a 6-digit code before the trial can start. Kavanii sends the text from its own Burst SMS account (`Mfa:Sms:ApiKey`,
`Mfa:Sms:ApiSecret`, the same as sign-in codes), keeps only a keyed hash of the code, and owns the verification record.
Numbers are in `+61` form (`+61412345678`); `0412 345 678`, `412345678` and `+61 412 345 678` are all accepted.

Website → Back Office (scope `trials.create`), passed on to Kavanii (scope `practices.write`) with Kavanii's answer as it
came:

- `POST {backoffice}/api/v1/trials/mobile/send-otp` `{ "mobileNumber", "clientIp" }` → Kavanii
  `POST /service/v1/registration/send-otp`. 200 `{ "verificationId", "mobileNumber", "maskedMobile", "expiresInSeconds",
  "resendAfterSeconds" }`. 400 `invalid_mobile`; 429 `otp_cooldown` or `otp_rate_limited` (with `retryAfterSeconds` and a
  Retry-After header); 503 `otp_unavailable` or `otp_delivery_failed`. A new code cancels the earlier ones for the number.
- `POST {backoffice}/api/v1/trials/mobile/verify-otp` `{ "verificationId", "mobileNumber", "otp" }` → Kavanii
  `POST /service/v1/registration/verify-otp`. 200 `{ "verified": true, "verificationId", "mobileNumber" }`. 400
  `otp_invalid` (with `attemptsLeft`); 410 `otp_expired`; 429 `otp_attempts_exceeded`.

Rules (Kavanii's `RegistrationOtp` settings): a code lasts 5 minutes; a new one can be sent after 60 seconds (kept within 30
to 60); 5 tries per code; at most 5 codes per number and 20 per visitor address an hour, and 1000 a day in all; a verified
number can be used for 30 minutes. Codes are single use and never appear in an answer or a log.

`POST {backoffice}/api/v1/trials` (11.1) now requires `mobileNumber` and `mobileVerificationId`. Before saving anything,
the Back Office uses the verification for the practice id it chose: Kavanii
`POST /service/v1/registration/consume` `{ "verificationId", "mobileNumber", "practiceId" }` → 200
`{ "consumed": true, "mobileNumber" }`, atomically and once (the same practice again answers the same). 400
`mobile_not_verified` or `invalid_mobile`; 409 `verification_used`; 410 `verification_expired`. The Back Office answers the
website 400 `mobile_not_verified`, `invalid_mobile` or `verification_expired`, 409 `verification_used`, or 503
`mobile_verification_unavailable` when Kavanii can't be asked. A "verified" flag from the website is never trusted.

The Back Office keeps the number on the sign-up and as the owner contact's phone, and sends it with 11.2:
`POST /service/v1/practices` takes optional `mobileNumber` and `mobileVerificationId`. When sent, Kavanii checks that this
practice used that verification for that number (400 `mobile_not_verified` otherwise) and saves the number as the
practice's mobile (Settings, Business information). `RegistrationOtp:RequiredForPractices` (default false, for sign-ups
queued before v13) makes them required. Later edits to the practice's mobile are ordinary edits, never marked verified.

## 12. Referral program (v11)

A paying practice shares its referral code or link. A new practice that joins with it gets a one-off discount on its first
invoice (the welcome discount). Once that practice has paid its first invoice and stayed the set days (30 to start), the
referrer gets the same off its next invoice. Both are one-off Stripe discounts taken off before GST. The amounts, days and
a yearly cap are Back Office settings (A$100 each side, 30 days, 10 a year to start). Only practices on a paid plan
(`active`, `past_due`, `grace_period`, `cancellation_scheduled`, `reactivated`) can refer; a code stops working when the
practice stops paying. Practices see only the names of practices that joined with their link, never contact details.

### 12.1 Website

`GET {backoffice}/api/v1/referrals/{code}` (scope `trials.create`, from the website's server)

200 `{ "valid": true|false, "practiceName": "Harbourside Dental" | null, "welcomeRewardCents": 10000 }`. Codes aren't
case sensitive. Use it to show "You were referred by Harbourside Dental: $100 off your first invoice". `valid` is false
for an unknown code, a practice that no longer pays, or when the program is off.

Then send the code as `referralCode` on `POST /api/v1/trials` (11.1).

### 12.2 Kavanii: the "Refer a practice" card (Settings, Subscription)

`GET {backoffice}/api/v1/practices/{practiceId}/referral` (scope `subscriptions.read`)

```json
{ "enabled": true, "canRefer": true, "code": "HARBOURS-7K2", "link": "https://kavanii.com.au/?ref=HARBOURS-7K2",
  "referrerRewardCents": 10000, "welcomeRewardCents": 10000, "daysToWait": 30,
  "referred": [ { "practiceName": "Bayview Physio", "status": "joined" | "paying" | "rewarded" | "not_rewarded",
                  "joinedUtc": "2026-12-13T09:00:00Z" } ],
  "counts": { "joined": 3, "paying": 2, "rewarded": 1 },
  "earnedCents": 10000 }
```

`code` and `link` are null when `canRefer` is false (not on a paid plan, or the program is off): show why instead of a
link. Amounts are cents before GST. 404 `not_found` for an unknown practice.

`POST {backoffice}/api/v1/practices/{practiceId}/referral` (scope `subscriptions.write`) `{ "code" }`

For a practice that signed up on Kavanii's own page with a code. 200 `{ "linked": true, "referredBy": "Harbourside Dental" }`.
404 `invalid_code` (unknown or no longer active), 409 `not_allowed` (already referred, a practice referring itself, the
program is off, or it first paid too long ago), 400 `invalid_request` (no code).

The welcome discount goes on the practice's first subscription automatically (5.2 checkout, or subscribing inside
Kavanii); nothing else is needed. Because Stripe takes one discount per checkout, a promotion code can't be added on top
of it (the existing "a discount is already waiting" answer).

### 12.3 Notices

Two notices arrive through 9.1 like any other: `referral_joined` ("Bayview Physio joined with your link") when a practice
joins with the code, and `referral_rewarded` ("You've earned $100.00 off") when the referrer's discount is on its next
invoice. Both link to `/settings/subscription`.

## 13. Satisfaction rating (v12)

Kavanii asks practice users "How likely are you to recommend Kavanii to another practice?" (0 to 10) in the app, at
moments it chooses (for example 30 days after the first paid invoice, then every 6 months), and sends each answer here.
The Back Office works out NPS from each practice's latest rating, asks promoters (9 to 10) for a referral and a review,
and asks staff to call detractors (0 to 6). Practices never see the score from the Back Office.

### 13.1 Kavanii: send a rating

`POST {backoffice}/api/v1/practices/{practiceId}/satisfaction` (scope `subscriptions.write`)

```json
{ "score": 9, "comment": "Claims are so much faster", "ratedUtc": "2026-12-14T03:00:00Z",
  "ratingId": "rt_8f2c…", "role": "owner" }
```

Only `score` (whole number 0 to 10) is required. `comment` is cut to 1,000 characters. `ratedUtc` defaults to now and
is ignored if it's in the future or more than a year ago. `ratingId` (up to 100 characters) makes retries safe: the same
id for the same practice is recorded once. `role` is the rater's role in the practice (`owner`, `practice-manager`,
`practitioner`, `reception`; up to 40 characters).

200 `{ "recorded": true, "duplicate": false, "band": "promoter" | "passive" | "detractor" }`. 400 `invalid_request`
(no score, out of range, or `ratingId` too long). 404 `not_found` for an unknown practice.

### 13.2 Activation (7.5)

No new call. When the onboarding steps Kavanii reports in the practice summary (7.5) are all done for the first time,
the Back Office records the trial as activated. The strategy's target is 60% of trials activated within 7 days of
starting, so report a step as done as soon as it happens. Trials that started before 14 Dec 2026 count as unknown.
